"""离线测试：iCalendar 拆分、同步计划，以及对本地假 CalDAV 服务器的端到端同步。"""
import base64
import json
import os
import re
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

os.environ["NO_PROXY"] = "*"  # 本地假服务器不走系统代理
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import calsync  # noqa: E402

LONG_DESC = "任课教师：杨海涛教授，" + "长描述测试" * 30


def google_ics(summary="高等数学A（上）", dtstamp="20261025T120000Z", extra=True):
    events = [
        "BEGIN:VEVENT", "DTSTART;TZID=Asia/Shanghai:20260921T082000",
        "DTEND;TZID=Asia/Shanghai:20260921T100000", "RRULE:FREQ=WEEKLY;COUNT=15",
        "EXDATE;TZID=Asia/Shanghai:20261005T082000", f"DTSTAMP:{dtstamp}",
        "UID:math@google.com", f"SUMMARY:{summary}", f"DESCRIPTION:{LONG_DESC}",
        "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-P0DT0H15M0S", "END:VALARM", "END:VEVENT",
        # 同 UID 的例外实例
        "BEGIN:VEVENT", "DTSTART;TZID=Asia/Shanghai:20261012T140000",
        "DTEND;TZID=Asia/Shanghai:20261012T154000",
        "RECURRENCE-ID;TZID=Asia/Shanghai:20261012T082000", f"DTSTAMP:{dtstamp}",
        "UID:math@google.com", "SUMMARY:高等数学A（调课）", "END:VEVENT",
    ]
    if extra:
        events += ["BEGIN:VEVENT", "DTSTART:20261026T104500Z", "DTEND:20261026T121000Z",
                   f"DTSTAMP:{dtstamp}", "UID:study@google.com", "SUMMARY:晚自习", "END:VEVENT"]
    lines = ["BEGIN:VCALENDAR", "PRODID:-//Google Inc//Google Calendar 70.9054//EN", "VERSION:2.0",
             "X-WR-CALNAME:课程",
             "BEGIN:VTIMEZONE", "TZID:Asia/Shanghai", "BEGIN:STANDARD", "TZOFFSETFROM:+0800",
             "TZOFFSETTO:+0800", "TZNAME:CST", "DTSTART:19700101T000000", "END:STANDARD", "END:VTIMEZONE",
             "BEGIN:VTIMEZONE", "TZID:Asia/Tokyo", "BEGIN:STANDARD", "TZOFFSETFROM:+0900",
             "TZOFFSETTO:+0900", "DTSTART:19700101T000000", "END:STANDARD", "END:VTIMEZONE",
             *events, "END:VCALENDAR"]
    return "\r\n".join(calsync.fold(l) for l in lines) + "\r\n"


def local_event(uid, summary):
    return calsync.build_calendar([], [["BEGIN:VEVENT", "DTSTART:20261101T010000Z",
                                        f"UID:{uid}", f"SUMMARY:{summary}", "END:VEVENT"]])


class FakeDav(BaseHTTPRequestHandler):
    """够用的 CalDAV：两个日历、REPORT、带条件头的 PUT/DELETE、Basic 认证。"""
    store = {}          # path -> (etag, data)
    google = ""
    log = []
    counter = [0]
    AUTH = "Basic " + base64.b64encode(b"user@example.com:code").decode()
    HOME = "/dav/calendars/u/"
    CALS = {"/dav/calendars/u/default/": "默认日历", "/dav/calendars/u/course/": "课程"}

    def log_message(self, *a):
        pass

    def _send(self, code, body=b"", headers=None):
        self.send_response(code)
        for k, v in (headers or {}).items():
            self.send_header(k, v)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def _ms(self, responses):
        parts = []
        for href, props in responses:
            parts.append(f"<d:response><d:href>{href}</d:href><d:propstat><d:prop>{props}</d:prop>"
                         "<d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>")
        body = ('<?xml version="1.0"?><d:multistatus xmlns:d="DAV:" '
                'xmlns:c="urn:ietf:params:xml:ns:caldav">' + "".join(parts) + "</d:multistatus>")
        self._send(207, body.encode(), {"Content-Type": "application/xml"})

    def _authed(self):
        if self.headers.get("Authorization") != self.AUTH:
            self._send(401)
            return False
        return True

    def _body(self):
        n = int(self.headers.get("Content-Length") or 0)
        return self.rfile.read(n).decode("utf-8")

    def do_GET(self):
        if self.path == "/google.ics":
            return self._send(200, self.google.encode(), {"Content-Type": "text/calendar"})
        if not self._authed():
            return
        item = self.store.get(self.path)
        self._send(200, item[1].encode()) if item else self._send(404)

    def do_PROPFIND(self):
        self._body()
        if not self._authed():
            return
        p = self.path
        if p == "/.well-known/caldav":
            return self._send(301, headers={"Location": "/dav/"})
        if p == "/dav/":
            return self._ms([(p, "<d:current-user-principal><d:href>/dav/principals/u/</d:href>"
                                 "</d:current-user-principal>")])
        if p == "/dav/principals/u/":
            return self._ms([(p, f"<c:calendar-home-set><d:href>{self.HOME}</d:href></c:calendar-home-set>")])
        if p == self.HOME:
            rows = [(p, "<d:resourcetype><d:collection/></d:resourcetype>")]
            rows += [(h, f"<d:displayname>{n}</d:displayname><d:resourcetype><d:collection/>"
                         "<c:calendar/></d:resourcetype>") for h, n in self.CALS.items()]
            return self._ms(rows)
        self._send(404)

    def do_REPORT(self):
        self._body()
        if not self._authed():
            return
        rows = []
        for path, (etag, data) in self.store.items():
            if path.startswith(self.path):
                esc = data.replace("&", "&amp;").replace("<", "&lt;")
                rows.append((path, f"<d:getetag>{etag}</d:getetag><c:calendar-data>{esc}</c:calendar-data>"))
        self._ms(rows)

    def do_PUT(self):
        body = self._body()
        if not self._authed():
            return
        cur = self.store.get(self.path)
        if self.headers.get("If-None-Match") == "*" and cur:
            return self._send(412)
        if self.headers.get("If-Match") and (not cur or cur[0] != self.headers["If-Match"]):
            return self._send(412)
        if self.rewrite_uid:
            # 和 QQ 一样，把 UID 改写成资源文件名
            name = self.path.rsplit("/", 1)[-1].removesuffix(".ics")
            body = re.sub(r"(?m)^UID:.*$", "UID:" + name, body.replace("\r\n", "\n")).replace("\n", "\r\n")
        self.counter[0] += 1
        self.store[self.path] = (f'"e{self.counter[0]}"', body)
        self.log.append(("PUT", self.path, self.headers.get("If-Match")))
        self._send(204 if cur else 201)

    mkcalendar_ok = True
    rewrite_uid = False

    def _make(self, method):
        body = self._body()
        if not self._authed():
            return
        if method == "MKCALENDAR" and not self.mkcalendar_ok:
            return self._send(405)
        if not self.path.startswith(self.HOME) or self.path in self.CALS:
            return self._send(405)
        name = body.split("<d:displayname>", 1)[1].split("</d:displayname>", 1)[0]
        self.CALS[self.path] = name
        self.log.append((method, self.path))
        self._send(201)

    def do_MKCALENDAR(self):
        self._make("MKCALENDAR")

    def do_MKCOL(self):
        self._make("MKCOL")

    def do_DELETE(self):
        if not self._authed():
            return
        self.log.append(("DELETE", self.path))
        self._send(204) if self.store.pop(self.path, None) else self._send(404)


class IcsTests(unittest.TestCase):
    def test_expand_all_leaves_no_rrule(self):
        ics = "\r\n".join([
            "BEGIN:VCALENDAR", "VERSION:2.0",
            "BEGIN:VEVENT", "UID:sat@google.com", "DTSTART;TZID=Asia/Shanghai:20261031T082000",
            "DTEND;TZID=Asia/Shanghai:20261031T100000", "RRULE:FREQ=WEEKLY;COUNT=9", "SUMMARY:心理", "END:VEVENT",
            "BEGIN:VEVENT", "UID:eve@google.com", "DTSTART;TZID=Asia/Shanghai:20261026T184500",
            "DTEND;TZID=Asia/Shanghai:20261026T201000", "RRULE:FREQ=WEEKLY;COUNT=18;BYDAY=MO,TU",
            "SUMMARY:晚自习", "END:VEVENT",
            "BEGIN:VEVENT", "UID:pol@google.com", "DTSTART;TZID=Asia/Shanghai:20261119T140000",
            "DTEND;TZID=Asia/Shanghai:20261119T154000", "RRULE:FREQ=WEEKLY;COUNT=4;INTERVAL=2",
            "SUMMARY:形策", "END:VEVENT",
            "END:VCALENDAR", ""])
        plain = calsync.split_events(ics)
        full = calsync.split_events(ics, expand_all=True)
        self.assertEqual(len(plain), 3)
        self.assertEqual(len(full), 9 + 18 + 4)
        self.assertFalse(any("RRULE" in v for v in full.values()))
        self.assertIn("sat-20261226T082000@google.com", full)
        self.assertIn("eve-20261222T184500@google.com", full)   # 第 18 次是 12/22 周二
        self.assertIn("pol-20261231T140000@google.com", full)   # 隔周，第 4 次是 12/31

    def test_fold_keeps_multibyte_and_unfolds_back(self):
        line = "DESCRIPTION:" + "中文" * 60
        folded = calsync.fold(line)
        self.assertTrue(all(len(p.encode()) <= 75 for p in folded.split("\r\n")))
        self.assertEqual(calsync.unfold(folded), [line])

    def test_series_with_exceptions_is_expanded_into_instances(self):
        parts = calsync.split_events(google_ics())
        math = sorted(k for k in parts if k.startswith("math-"))
        self.assertEqual(len(math), 14)  # COUNT=15，去掉 10/05 停课
        self.assertEqual(set(parts) - set(math), {"study@google.com"})
        self.assertNotIn("math-20261005T082000@google.com", parts)
        self.assertEqual(calsync.unexpanded, [])

        first = calsync.unfold(parts["math-20260921T082000@google.com"])
        self.assertIn("DTSTART;TZID=Asia/Shanghai:20260921T082000", first)
        self.assertIn("DTEND;TZID=Asia/Shanghai:20260921T100000", first)
        self.assertIn("UID:math-20260921T082000@google.com", first)
        self.assertFalse(any(l.startswith(("RRULE", "EXDATE", "RECURRENCE-ID")) for l in first))
        self.assertIn("BEGIN:VALARM", first)
        self.assertIn(f"DESCRIPTION:{LONG_DESC}", first)
        self.assertIn("TZID:Asia/Shanghai", first)
        self.assertNotIn("TZID:Asia/Tokyo", first)

        moved = calsync.unfold(parts["math-20261012T082000@google.com"])
        self.assertIn("SUMMARY:高等数学A（调课）", moved)
        self.assertIn("DTSTART;TZID=Asia/Shanghai:20261012T140000", moved)
        last = calsync.unfold(parts[math[-1]])
        self.assertIn("DTSTART;TZID=Asia/Shanghai:20261228T082000", last)
        self.assertNotIn("VTIMEZONE", parts["study@google.com"])

    def test_series_without_exceptions_stays_recurring(self):
        ics = google_ics().replace("EXDATE;TZID=Asia/Shanghai:20261005T082000\r\n", "")
        ics = ics.split("BEGIN:VEVENT\r\nDTSTART;TZID=Asia/Shanghai:20261012T140000")[0] + "END:VCALENDAR\r\n"
        parts = calsync.split_events(ics)
        self.assertEqual(set(parts), {"math@google.com"})
        self.assertIn("RRULE:FREQ=WEEKLY;COUNT=15", parts["math@google.com"])

    def test_occurrences(self):
        mon = calsync.datetime(2026, 10, 26, 18, 45)
        occ = calsync.occurrences(mon, "local", "FREQ=WEEKLY;COUNT=18;BYDAY=MO,TU")
        self.assertEqual((len(occ), occ[1].day, occ[-1].strftime("%m%d")), (18, 27, "1222"))
        tue = calsync.datetime(2026, 10, 27, 18, 45)  # DTSTART 落在周二时不往回补周一
        self.assertEqual(calsync.occurrences(tue, "local", "FREQ=WEEKLY;COUNT=3;BYDAY=MO,TU")[0], tue)
        until = calsync.occurrences(mon, "local", "FREQ=WEEKLY;INTERVAL=2;UNTIL=20261124T000000Z")
        self.assertEqual([d.strftime("%m%d") for d in until], ["1026", "1109", "1123"])
        self.assertIsNone(calsync.occurrences(mon, "local", "FREQ=MONTHLY;COUNT=3"))
        self.assertIsNone(calsync.occurrences(mon, "local", "FREQ=WEEKLY"))  # 无限重复不展开

    def test_fingerprint_ignores_dtstamp(self):
        key = "math-20260921T082000@google.com"
        a = calsync.split_events(google_ics(dtstamp="20261025T120000Z"))[key]
        b = calsync.split_events(google_ics(dtstamp="20261026T080000Z"))[key]
        c = calsync.split_events(google_ics(summary="高数改名"))[key]
        self.assertEqual(calsync.fingerprint(a), calsync.fingerprint(b))
        self.assertNotEqual(calsync.fingerprint(a), calsync.fingerprint(c))

    def test_rejects_non_calendar(self):
        with self.assertRaises(ValueError):
            calsync.split_events("<html>login</html>")


class PlanTests(unittest.TestCase):
    def test_plan_leaves_unmanaged_events_alone(self):
        desired = {"a@google.com": local_event("a@google.com", "A")}
        server = {"a@google.com": ("/a", '"1"'), "old@google.com": ("/o", '"2"'), "mine@vivo": ("/m", '"3"')}
        kinds = {(k, u) for k, u, *_ in calsync.plan(desired, server, {})}
        self.assertEqual(kinds, {("update", "a@google.com"), ("delete", "old@google.com")})

    def test_guard_blocks_mass_delete_and_empty_feed(self):
        server = {f"e{i}@google.com": (f"/{i}", None) for i in range(20)}
        desired = {"e0@google.com": local_event("e0@google.com", "x")}
        actions = calsync.plan(desired, server, {})
        self.assertIsNotNone(calsync.guard(actions, desired, server, {}))
        self.assertIsNotNone(calsync.guard([], {}, {}, {}))


class EndToEndTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.server = ThreadingHTTPServer(("127.0.0.1", 0), FakeDav)
        threading.Thread(target=cls.server.serve_forever, daemon=True).start()
        cls.base = f"http://127.0.0.1:{cls.server.server_port}/"

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()

    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        d = Path(self.tmp.name)
        for name, path in {"CONFIG": "config.json", "SECRETS": "secrets.dpapi",
                           "STATE": "state.json", "LOG": "logs/sync.log"}.items():
            setattr(calsync, name, d / path)
        calsync.CONFIG.write_text(json.dumps({"qq_base_url": self.base + "dav/", "qq_calendar": "课程"}),
                                  encoding="utf-8")
        calsync.save_secrets({"qq_user": "user@example.com", "qq_code": "code", "google_url": self.base + "google.ics"})
        FakeDav.store.clear()
        FakeDav.log.clear()
        FakeDav.CALS = {"/dav/calendars/u/default/": "默认日历", "/dav/calendars/u/course/": "课程"}
        FakeDav.mkcalendar_ok = True
        FakeDav.rewrite_uid = False
        FakeDav.store["/dav/calendars/u/course/mine.ics"] = ('"m"', local_event("mine@vivo", "我自己加的"))
        FakeDav.store["/dav/calendars/u/course/old.ics"] = ('"o"', local_event("gone@google.com", "旧课"))
        FakeDav.store["/dav/calendars/u/default/x.ics"] = ('"x"', local_event("other@google.com", "别的日历"))

    def tearDown(self):
        self.tmp.cleanup()

    def sync(self, *extra):
        return calsync.main(["sync", *extra])

    def test_full_cycle(self):
        FakeDav.google = google_ics()
        self.assertEqual(self.sync(), 0)
        course = {p: d for p, (_, d) in FakeDav.store.items() if p.startswith("/dav/calendars/u/course/")}
        uids = {calsync.uid_of(d) for d in course.values()}
        self.assertEqual(len(uids), 16)  # mine + 高数 14 节 + 晚自习
        self.assertTrue({"mine@vivo", "study@google.com", "math-20261012T082000@google.com"} <= uids)
        self.assertNotIn("gone@google.com", uids)
        self.assertIn("/dav/calendars/u/default/x.ics", FakeDav.store)  # 其他日历不碰
        self.check_edits()

    def test_server_rewriting_uid_is_not_duplicated(self):
        FakeDav.rewrite_uid = True
        FakeDav.google = google_ics()
        self.assertEqual(self.sync(), 0)
        course = [p for p in FakeDav.store if p.startswith("/dav/calendars/u/course/")]
        self.assertEqual(len(course), 16)
        self.check_edits()

    def check_edits(self):
        FakeDav.log.clear()
        FakeDav.google = google_ics(dtstamp="20261027T000000Z")
        self.assertEqual(self.sync(), 0)
        self.assertEqual(FakeDav.log, [])  # 只有 DTSTAMP 变了，不写，也不重复新增

        FakeDav.google = google_ics(summary="高数（换教室）")
        self.assertEqual(self.sync(), 0)
        self.assertEqual(len(FakeDav.log), 13)  # 调课那节有自己的标题，不受影响
        self.assertTrue(all(m == "PUT" and if_match for m, _, if_match in FakeDav.log))
        self.assertIn("高数（换教室）", FakeDav.store[FakeDav.log[0][1]][1])

        FakeDav.log.clear()
        FakeDav.google = google_ics(extra=False)
        self.assertEqual(self.sync(), 0)
        self.assertEqual([e[0] for e in FakeDav.log], ["PUT"] * 13 + ["DELETE"])
        self.assertIn("/dav/calendars/u/course/mine.ics", FakeDav.store)

    def test_previously_unexpanded_series_is_replaced(self):
        # 第一版把整个系列推成一个资源，QQ 又把 UID 改成了文件名
        FakeDav.rewrite_uid = True
        old = calsync.resource_href("/dav/calendars/u/course/", "math@google.com")
        FakeDav.store[old] = ('"s"', local_event(old.rsplit("/", 1)[-1][:-4], "高数整个系列"))
        calsync.STATE.write_text(json.dumps({"math@google.com": "old-fp"}), encoding="utf-8")
        FakeDav.google = google_ics()
        self.assertEqual(self.sync(), 0)
        self.assertNotIn(old, FakeDav.store)
        self.assertEqual(sum(1 for p in FakeDav.store if p.startswith("/dav/calendars/u/course/")), 16)
        self.assertNotIn("math@google.com", json.loads(calsync.STATE.read_text(encoding="utf-8")))

    def test_multiple_targets_are_independent(self):
        old_here = calsync.HERE
        calsync.HERE = Path(self.tmp.name)
        self.addCleanup(setattr, calsync, "HERE", old_here)
        dav = self.base + "dav/"
        calsync.CONFIG.write_text(json.dumps({"targets": [
            {"name": "QQ", "base_url": dav, "calendar": "课程",
             "user_key": "qq_user", "pass_key": "qq_code", "state": "state.json"},
            {"name": "自建", "base_url": dav, "calendar": "默认日历",
             "user_key": "home_user", "pass_key": "home_pass", "state": "state-home.json"},
        ]}), encoding="utf-8")
        FakeDav.google = google_ics()
        # 自建还没有凭据：它失败，QQ 照常同步
        self.assertEqual(self.sync(), 1)
        self.assertEqual(sum(1 for p in FakeDav.store if p.startswith("/dav/calendars/u/course/")), 16)
        self.assertFalse((calsync.HERE / "state-home.json").exists())
        # 补上凭据后两个都成功，各自一份状态
        calsync.save_secrets({**calsync.load_secrets(), "home_user": "user@example.com", "home_pass": "code"})
        self.assertEqual(self.sync(), 0)
        default = [p for p in FakeDav.store if p.startswith("/dav/calendars/u/default/")]
        self.assertEqual(len(default), 15)
        self.assertEqual(len(json.loads((calsync.HERE / "state-home.json").read_text(encoding="utf-8"))), 15)
        self.assertEqual(calsync.main(["check"]), 0)

    def test_create_calendar_then_sync_into_it(self):
        self.assertEqual(calsync.main(["create-calendar", "新课表"]), 0)
        self.assertEqual(json.loads(calsync.CONFIG.read_text(encoding="utf-8"))["qq_calendar"], "新课表")
        new = next(p for p, n in FakeDav.CALS.items() if n == "新课表")
        FakeDav.google = google_ics()
        self.assertEqual(self.sync(), 0)
        self.assertEqual(sum(1 for p in FakeDav.store if p.startswith(new)), 15)
        with self.assertRaises(SystemExit):
            calsync.main(["create-calendar", "新课表"])

    def test_create_calendar_falls_back_to_mkcol(self):
        FakeDav.mkcalendar_ok = False
        self.assertEqual(calsync.main(["create-calendar", "备用"]), 0)
        self.assertEqual(FakeDav.log[-1][0], "MKCOL")

    def test_bad_password_fails_cleanly(self):
        calsync.save_secrets({"qq_user": "user@example.com", "qq_code": "wrong", "google_url": self.base + "google.ics"})
        FakeDav.google = google_ics()
        self.assertEqual(self.sync(), 1)
        self.assertIn("认证失败", calsync.LOG.read_text(encoding="utf-8"))
        self.assertNotIn("google.ics", calsync.LOG.read_text(encoding="utf-8"))

    def test_empty_feed_is_blocked(self):
        FakeDav.google = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nEND:VCALENDAR\r\n"
        self.assertEqual(self.sync(), 1)
        self.assertIn("/dav/calendars/u/course/old.ics", FakeDav.store)


if __name__ == "__main__":
    unittest.main()
