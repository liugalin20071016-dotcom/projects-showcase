"""Google 日历（私密 iCal 地址）→ 一个或多个 CalDAV 日历（QQ 邮箱、自建 Radicale）单向同步。

Google 是唯一数据源：每个目标日历里来自 Google 的日程会被新增、更新、删除，
其他日程不动。只用标准库；凭据用 Windows DPAPI 加密保存在本目录。
目标列在 config.json 的 targets 里；没有 targets 时只同步 QQ（旧配置）。

用法：
  calsync.py setup     录入 QQ 邮箱、授权码和 Google 私密地址（输入不回显）
  calsync.py setup-home  从国内服务器取自建 CalDAV 的密码，加密存进本目录（经隧道 SSH，不显示）
  calsync.py check     只读检查：拉取 Google、列出各目标的日历、显示计划改动
  calsync.py create-calendar 名字 [--target 目标名]   在目标上新建日历并设为同步目标
  calsync.py sync      执行同步（各目标互不影响，一个失败不耽误另一个）
"""
from __future__ import annotations

import argparse
import base64
import ctypes
import getpass
import hashlib
import json
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from ctypes import wintypes
from datetime import datetime, timedelta
from pathlib import Path

HERE = Path(__file__).resolve().parent
CONFIG = HERE / "config.json"
SECRETS = HERE / "secrets.dpapi"
STATE = HERE / "state.json"
LOG = HERE / "logs" / "sync.log"

DEFAULT_CONFIG = {
    "qq_base_url": "https://dav.qq.com/",
    "qq_calendar": "",          # QQ 端目标日历的显示名；空则用找到的第一个日历
    "google_proxy": "",         # 例如 http://127.0.0.1:7890；空则用系统代理
    "timeout": 30,
}
UA = "calsync/1.0"
NS = {"d": "DAV:", "c": "urn:ietf:params:xml:ns:caldav"}


# ---------- DPAPI ----------

class _Blob(ctypes.Structure):
    _fields_ = [("cbData", wintypes.DWORD), ("pbData", ctypes.POINTER(ctypes.c_char))]


def _dpapi(data: bytes, protect: bool) -> bytes:
    crypt32, kernel32 = ctypes.windll.crypt32, ctypes.windll.kernel32
    buf = ctypes.create_string_buffer(data, len(data))
    src = _Blob(len(data), ctypes.cast(buf, ctypes.POINTER(ctypes.c_char)))
    dst = _Blob()
    fn = crypt32.CryptProtectData if protect else crypt32.CryptUnprotectData
    if protect:
        ok = fn(ctypes.byref(src), "calsync", None, None, None, 0, ctypes.byref(dst))
    else:
        ok = fn(ctypes.byref(src), None, None, None, None, 0, ctypes.byref(dst))
    if not ok:
        raise OSError("DPAPI 调用失败（换了 Windows 用户或机器？请重新 setup）")
    try:
        return ctypes.string_at(dst.pbData, dst.cbData)
    finally:
        kernel32.LocalFree(dst.pbData)


def save_secrets(secrets: dict) -> None:
    SECRETS.write_bytes(_dpapi(json.dumps(secrets).encode(), protect=True))


def load_secrets() -> dict:
    if not SECRETS.exists():
        raise SystemExit("还没有凭据，请先运行：Sync.cmd setup")
    return json.loads(_dpapi(SECRETS.read_bytes(), protect=False))


def load_config() -> dict:
    if not CONFIG.exists():
        CONFIG.write_text(json.dumps(DEFAULT_CONFIG, ensure_ascii=False, indent=2), encoding="utf-8")
    return {**DEFAULT_CONFIG, **json.loads(CONFIG.read_text(encoding="utf-8"))}


# ---------- iCalendar ----------

def unfold(text: str) -> list[str]:
    lines: list[str] = []
    for raw in text.replace("\r\n", "\n").replace("\r", "\n").split("\n"):
        if raw[:1] in (" ", "\t") and lines:
            lines[-1] += raw[1:]
        elif raw:
            lines.append(raw)
    return lines


def fold(line: str, limit: int = 75) -> str:
    """按 UTF-8 字节数折行，不拆开多字节字符。"""
    parts, cur, size = [], "", 0
    for ch in line:
        n = len(ch.encode("utf-8"))
        if size + n > limit:
            parts.append(cur)
            cur, size = " ", 1
        cur += ch
        size += n
    parts.append(cur)
    return "\r\n".join(parts)


def prop(lines: list[str], name: str) -> str | None:
    for line in lines:
        key = line.split(":", 1)[0].split(";", 1)[0].upper()
        if key == name and ":" in line:
            return line.split(":", 1)[1].strip()
    return None


def components(lines: list[str]) -> list[tuple[str, list[str]]]:
    """VCALENDAR 的直接子组件；嵌套组件（如 VALARM）原样留在父组件里。"""
    out, depth, cur = [], 0, None
    for line in lines:
        up = line.upper()
        if up.startswith("BEGIN:"):
            depth += 1
            if depth == 2:
                cur = (line[6:].strip().upper(), [])
        if cur is not None and depth >= 2:
            cur[1].append(line)
        if up.startswith("END:"):
            if depth == 2 and cur is not None:
                out.append(cur)
                cur = None
            depth -= 1
    return out


def build_calendar(timezones: list[list[str]], events: list[list[str]]) -> str:
    lines = ["BEGIN:VCALENDAR", "VERSION:2.0", "PRODID:-//calsync//Google to QQ//ZH", "CALSCALE:GREGORIAN"]
    for comp in timezones + events:
        lines.extend(comp)
    lines.append("END:VCALENDAR")
    return "\r\n".join(fold(l) for l in lines) + "\r\n"


def split_events(ics: str, expand_all: bool = False) -> dict[str, str]:
    """把整份日历拆成按 UID 分组的独立 .ics（重复日程的例外实例和主日程同 UID，放在一起）。

    expand_all：所有重复日程都展开成单次日程（vivo 自带的 CalDAV 不会展开 Google 写法的 RRULE）。"""
    lines = unfold(ics)
    if not lines or lines[0].upper() != "BEGIN:VCALENDAR":
        raise ValueError("拉到的内容不是 iCalendar 数据")
    comps = components(lines)
    tzs = {prop(c, "TZID"): c for n, c in comps if n == "VTIMEZONE"}
    groups: dict[str, list[list[str]]] = {}
    for name, comp in comps:
        if name == "VEVENT" and (uid := prop(comp, "UID")):
            groups.setdefault(uid, []).append(comp)
    result = {}
    unexpanded.clear()

    def add(key: str, events: list[list[str]]) -> None:
        used = set(re.findall(r"TZID=\"?([^;:\"]+)", "\n".join(l for e in events for l in e)))
        result[key] = build_calendar([tzs[t] for t in sorted(used) if t in tzs], events)

    for uid, events in groups.items():
        # QQ 会丢掉 EXDATE 和例外实例，带例外的系列展开成单次日程再推
        if len(events) > 1 or any(key_of(l) == "EXDATE" for e in events for l in e) or \
                (expand_all and any(key_of(l) == "RRULE" for e in events for l in e)):
            instances = expand_series(uid, events)
            if instances is not None:
                for sid, ev in instances:
                    add(sid, [ev])
                continue
            unexpanded.append(prop(events[0], "SUMMARY") or uid)
        add(uid, events)
    return result


# 上一次 split_events 里没能展开、只能原样推送（例外会被 QQ 丢掉）的系列
unexpanded: list[str] = []
DAYS = {"MO": 0, "TU": 1, "WE": 2, "TH": 3, "FR": 4, "SA": 5, "SU": 6}


def key_of(line: str) -> str:
    return line.split(":", 1)[0].split(";", 1)[0].upper()


def parse_dt(value: str) -> tuple[datetime, str]:
    v = value.strip()
    if len(v) == 8:
        return datetime.strptime(v, "%Y%m%d"), "date"
    return datetime.strptime(v.rstrip("Z"), "%Y%m%dT%H%M%S"), "utc" if v.endswith("Z") else "local"


def format_dt(dt: datetime, kind: str) -> str:
    return dt.strftime("%Y%m%d") if kind == "date" else dt.strftime("%Y%m%dT%H%M%S") + ("Z" if kind == "utc" else "")


def occurrences(start: datetime, kind: str, rrule: str, limit: int = 1000) -> list[datetime] | None:
    """只处理课表会用到的 DAILY/WEEKLY（INTERVAL、COUNT、UNTIL、BYDAY）；其他规则返回 None。"""
    parts = dict(p.split("=", 1) for p in rrule.split(";") if "=" in p)
    if set(parts) - {"FREQ", "INTERVAL", "COUNT", "UNTIL", "BYDAY", "WKST"} or \
            parts.get("FREQ") not in ("DAILY", "WEEKLY") or not ({"COUNT", "UNTIL"} & set(parts)):
        return None
    byday = parts.get("BYDAY", "").split(",") if parts.get("BYDAY") else []
    if any(d not in DAYS for d in byday):
        return None
    interval = int(parts.get("INTERVAL", 1))
    count = int(parts["COUNT"]) if "COUNT" in parts else None
    until = parse_dt(parts["UNTIL"]) if "UNTIL" in parts else None

    def within(dt: datetime) -> bool:
        if until is None:
            return True
        # UNTIL 和 DTSTART 形式不同（UTC 对本地时间）时只比日期
        return dt <= until[0] if until[1] == kind else dt.date() <= until[0].date()

    out: list[datetime] = []
    if parts["FREQ"] == "DAILY":
        cur = start
        while len(out) < limit and within(cur) and (count is None or len(out) < count):
            out.append(cur)
            cur += timedelta(days=interval)
        return out
    days = sorted(DAYS[d] for d in byday) if byday else [start.weekday()]
    week0 = start - timedelta(days=start.weekday())
    for w in range(limit):
        for d in days:
            cur = week0 + timedelta(weeks=w * interval, days=d)
            if cur < start:
                continue
            if not within(cur) or (count is not None and len(out) >= count) or len(out) >= limit:
                return out
            out.append(cur)
    return out


def expand_series(uid: str, events: list[list[str]]) -> list[tuple[str, list[str]]] | None:
    """把带 EXDATE / 例外实例的重复日程展开成单次日程 [(实例 UID, VEVENT 行)]；不支持时返回 None。"""
    master = next((e for e in events if prop(e, "RECURRENCE-ID") is None), None)
    if master is None or not (rrule := prop(master, "RRULE")):
        return None
    ds_head, ds_val = next(l for l in master if key_of(l) == "DTSTART").split(":", 1)
    start, kind = parse_dt(ds_val)
    de_line = next((l for l in master if key_of(l) == "DTEND"), None)
    de_head, de_val = de_line.split(":", 1) if de_line else (None, None)
    delta = parse_dt(de_val)[0] - start if de_line else None
    if (occ := occurrences(start, kind, rrule)) is None:
        return None

    def norm(value: str):
        dt, k = parse_dt(value)
        return dt if k == kind else dt.date()

    excluded = {norm(v) for l in master if key_of(l) == "EXDATE" for v in l.split(":", 1)[1].split(",")}
    overrides = {norm(l.split(":", 1)[1]): e for e in events for l in e if key_of(l) == "RECURRENCE-ID"}
    local, _, domain = uid.rpartition("@")
    out = []
    for o in occ:
        if o in excluded or o.date() in excluded:
            continue
        sid = f"{local}-{format_dt(o, kind)}@{domain}" if local else f"{uid}-{format_dt(o, kind)}"
        ov = overrides.get(o, overrides.get(o.date()))
        if ov is not None:
            if (prop(ov, "STATUS") or "").upper() == "CANCELLED":
                continue
            body = [l for l in ov if key_of(l) not in ("RECURRENCE-ID", "UID", "RRULE", "RDATE", "EXDATE")]
        else:
            body = []
            for l in master:
                k = key_of(l)
                if k in ("RRULE", "RDATE", "EXDATE", "EXRULE", "UID"):
                    continue
                if k == "DTSTART":
                    l = f"{ds_head}:{format_dt(o, kind)}"
                elif k == "DTEND" and delta is not None:
                    l = f"{de_head}:{format_dt(o + delta, parse_dt(de_val)[1])}"
                body.append(l)
        out.append((sid, [body[0], f"UID:{sid}", *body[1:]]))
    return out


def fingerprint(ics: str) -> str:
    # DTSTAMP 每次导出都会变，不算作内容变化
    kept = [l for l in unfold(ics) if not l.upper().startswith("DTSTAMP")]
    return hashlib.sha256("\n".join(kept).encode("utf-8")).hexdigest()


def uid_of(ics: str) -> str | None:
    for name, comp in components(unfold(ics)):
        if name == "VEVENT":
            return prop(comp, "UID")
    return None


# ---------- 同步计划 ----------

def is_managed(uid: str, state: dict) -> bool:
    return uid in state or uid.endswith("@google.com")


def plan(desired: dict[str, str], server: dict[str, tuple[str, str | None]], state: dict) -> list[tuple]:
    """返回动作列表：(kind, uid, (href, etag) | None, ics | None, fingerprint | None)。"""
    actions = []
    for uid, ics in desired.items():
        fp = fingerprint(ics)
        if uid not in server:
            actions.append(("create", uid, None, ics, fp))
        elif state.get(uid) != fp:
            actions.append(("update", uid, server[uid], ics, fp))
    for uid, item in server.items():
        if uid not in desired and is_managed(uid, state):
            actions.append(("delete", uid, item, None, None))
    return actions


def guard(actions: list[tuple], desired: dict, server: dict, state: dict) -> str | None:
    """防止 Google 拉取异常时把 QQ 上的日程大面积删掉。"""
    if not desired:
        return "Google 返回的日历里没有任何日程，已停止（确认无误可加 --force）"
    managed = sum(1 for uid in server if is_managed(uid, state))
    deletes = sum(1 for a in actions if a[0] == "delete")
    if deletes > max(5, managed // 2):
        return f"本次要删除 {deletes} 个日程（共 {managed} 个），超过安全阈值，已停止（确认无误可加 --force）"
    return None


# ---------- HTTP / CalDAV ----------

def fetch_google(url: str, proxy: str, timeout: int) -> str:
    handlers = [urllib.request.ProxyHandler({"http": proxy, "https": proxy})] if proxy else []
    opener = urllib.request.build_opener(*handlers)
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    for attempt in range(3):
        try:
            with opener.open(req, timeout=timeout) as r:
                return r.read().decode("utf-8")
        except urllib.error.HTTPError as e:
            raise RuntimeError(f"Google 拉取失败：HTTP {e.code}（私密地址可能已重置）") from None
        except (urllib.error.URLError, OSError) as e:
            # 代理偶尔断连，重试两次；报错不带出 URL，私密地址本身就是凭据
            if attempt == 2:
                reason = getattr(e, "reason", e)
                raise RuntimeError(f"Google 拉取失败：{type(reason).__name__}（检查代理）") from None
            time.sleep(3)


class CalDAV:
    def __init__(self, base: str, user: str, password: str, timeout: int, label: str = "QQ",
                 direct: bool = False):
        self.base = base
        self.timeout = timeout
        self.label = label
        self.auth = "Basic " + base64.b64encode(f"{user}:{password}".encode()).decode()
        # direct：不走系统代理（国内服务器没必要绕海外节点）
        self.opener = urllib.request.build_opener(
            *([urllib.request.ProxyHandler({})] if direct else []))

    def request(self, method: str, url: str, body: str | None = None, headers: dict | None = None):
        for _ in range(5):
            h = {"Authorization": self.auth, "User-Agent": UA, **(headers or {})}
            data = body.encode("utf-8") if body is not None else None
            req = urllib.request.Request(url, data=data, method=method, headers=h)
            try:
                with self.opener.open(req, timeout=self.timeout) as r:
                    return r.status, r.headers, r.read()
            except urllib.error.HTTPError as e:
                # urllib 不会自动跟随 PROPFIND/REPORT 的重定向
                if e.code in (301, 302, 307, 308) and e.headers.get("Location"):
                    url = urllib.parse.urljoin(url, e.headers["Location"])
                    continue
                return e.code, e.headers, e.read()
        raise RuntimeError(f"{self.label} CalDAV 重定向次数过多")

    def multistatus(self, method: str, url: str, body: str, depth: str):
        status, _, raw = self.request(method, url, body, {
            "Depth": depth, "Content-Type": "application/xml; charset=utf-8"})
        if status == 401:
            raise RuntimeError(f"{self.label} 认证失败：检查用户名和密码（QQ 是邮箱地址和授权码，以及 CalDAV 服务是否已开启）")
        if status != 207:
            raise RuntimeError(f"{self.label} {method} 返回 HTTP {status}")
        return parse_multistatus(raw, url)

    def discover(self) -> list[tuple[str, str]]:
        """返回 [(日历 URL, 显示名)]。"""
        principal_q = ('<d:propfind xmlns:d="DAV:"><d:prop><d:current-user-principal/>'
                       '</d:prop></d:propfind>')
        principal = None
        for start in (urllib.parse.urljoin(self.base, "/.well-known/caldav"), self.base):
            try:
                for _, props in self.multistatus("PROPFIND", start, principal_q, "0"):
                    principal = principal or first_href(props.get("{DAV:}current-user-principal"), start)
            except RuntimeError as e:
                if "认证失败" in str(e):
                    raise
            if principal:
                break
        if not principal:
            raise RuntimeError(f"找不到 {self.label} CalDAV 的用户主体（current-user-principal）")

        home_q = ('<d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop>'
                  '<c:calendar-home-set/></d:prop></d:propfind>')
        home = None
        for _, props in self.multistatus("PROPFIND", principal, home_q, "0"):
            home = home or first_href(props.get(f"{{{NS['c']}}}calendar-home-set"), principal)
        if not home:
            raise RuntimeError(f"找不到 {self.label} 日历主目录（calendar-home-set）")
        self.home = home

        list_q = ('<d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"><d:prop>'
                  '<d:displayname/><d:resourcetype/></d:prop></d:propfind>')
        calendars = []
        for href, props in self.multistatus("PROPFIND", home, list_q, "1"):
            rtype = props.get("{DAV:}resourcetype")
            if rtype is not None and rtype.find("c:calendar", NS) is not None:
                name = (props.get("{DAV:}displayname").text or "").strip() if props.get("{DAV:}displayname") is not None else ""
                calendars.append((href, name or href.rstrip("/").rsplit("/", 1)[-1]))
        return calendars

    def list_events(self, cal: str) -> dict[str, tuple[str, str | None]]:
        """返回 {UID: (href, etag)}。REPORT 不可用时退回 PROPFIND + 逐个 GET。"""
        report_q = ('<c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">'
                    '<d:prop><d:getetag/><c:calendar-data/></d:prop><c:filter>'
                    '<c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT"/></c:comp-filter>'
                    '</c:filter></c:calendar-query>')
        items: list[tuple[str, str | None, str]] = []
        try:
            for href, props in self.multistatus("REPORT", cal, report_q, "1"):
                data = props.get(f"{{{NS['c']}}}calendar-data")
                if data is not None and data.text:
                    items.append((href, text_of(props.get("{DAV:}getetag")), data.text))
        except RuntimeError as e:
            if "认证失败" in str(e):
                raise
            q = '<d:propfind xmlns:d="DAV:"><d:prop><d:getetag/></d:prop></d:propfind>'
            for href, props in self.multistatus("PROPFIND", cal, q, "1"):
                if href.rstrip("/") == cal.rstrip("/"):
                    continue
                status, _, raw = self.request("GET", href)
                if status == 200:
                    items.append((href, text_of(props.get("{DAV:}getetag")), raw.decode("utf-8", "replace")))
        result = {}
        for href, etag, data in items:
            uid = uid_of(data)
            if uid and uid not in result:
                result[uid] = (href, etag)
        return result

    def make_calendar(self, name: str) -> str:
        """新建日历，返回其 URL。先试 MKCALENDAR，不支持再试扩展 MKCOL（RFC 5689）。"""
        href = self.home.rstrip("/") + "/" + hashlib.sha1(f"{name}{time.time()}".encode()).hexdigest()[:16] + "/"
        dn = name.replace("&", "&amp;").replace("<", "&lt;")
        comp = ('<c:supported-calendar-component-set><c:comp name="VEVENT"/>'
                '</c:supported-calendar-component-set>')
        xmlns = 'xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"'
        attempts = [
            ("MKCALENDAR", f'<c:mkcalendar {xmlns}><d:set><d:prop><d:displayname>{dn}</d:displayname>'
                           f'{comp}</d:prop></d:set></c:mkcalendar>'),
            ("MKCOL", f'<d:mkcol {xmlns}><d:set><d:prop><d:resourcetype><d:collection/><c:calendar/>'
                      f'</d:resourcetype><d:displayname>{dn}</d:displayname>{comp}</d:prop></d:set></d:mkcol>'),
        ]
        codes = []
        for method, body in attempts:
            status = self.request(method, href, body, {"Content-Type": "application/xml; charset=utf-8"})[0]
            if status == 401:
                raise RuntimeError(f"{self.label} 认证失败：检查用户名和密码（QQ 是邮箱地址和授权码，以及 CalDAV 服务是否已开启）")
            if status in (200, 201):
                return href
            codes.append(f"{method} {status}")
        raise RuntimeError(f"{self.label} 不支持通过 CalDAV 新建日历（{'，'.join(codes)}）")

    def put(self, href: str, ics: str, etag: str | None, create: bool) -> int:
        headers = {"Content-Type": "text/calendar; charset=utf-8"}
        if create:
            headers["If-None-Match"] = "*"
        elif etag:
            headers["If-Match"] = etag
        return self.request("PUT", href, ics, headers)[0]

    def delete(self, href: str, etag: str | None) -> int:
        return self.request("DELETE", href, None, {"If-Match": etag} if etag else {})[0]


def parse_multistatus(raw: bytes, base: str) -> list[tuple[str, dict]]:
    root = ET.fromstring(raw)
    out = []
    for resp in root.findall("d:response", NS):
        href_el = resp.find("d:href", NS)
        if href_el is None or not href_el.text:
            continue
        props = {}
        for ps in resp.findall("d:propstat", NS):
            st = ps.find("d:status", NS)
            if st is not None and " 200 " not in f"{st.text} ":
                continue
            p = ps.find("d:prop", NS)
            if p is not None:
                props.update({child.tag: child for child in p})
        out.append((urllib.parse.urljoin(base, href_el.text.strip()), props))
    return out


def first_href(el, base: str) -> str | None:
    if el is None:
        return None
    h = el.find("d:href", NS)
    return urllib.parse.urljoin(base, h.text.strip()) if h is not None and h.text else None


def text_of(el) -> str | None:
    return el.text.strip() if el is not None and el.text else None


def resource_href(cal: str, uid: str) -> str:
    return cal.rstrip("/") + "/" + hashlib.sha1(uid.encode()).hexdigest() + ".ics"


def remap_server(server: dict, cal: str, known_uids) -> dict:
    """QQ 会把 UID 改写成资源文件名；按文件名把服务器条目对回原来的 Google UID。"""
    by_name = {resource_href(cal, u).rsplit("/", 1)[-1]: u for u in known_uids}
    out = {}
    for uid, (href, etag) in server.items():
        out[by_name.get(href.rstrip("/").rsplit("/", 1)[-1], uid)] = (href, etag)
    return out


# ---------- 命令 ----------

def log(msg: str) -> None:
    line = f"{time.strftime('%Y-%m-%d %H:%M:%S')} {msg}"
    print(line)
    LOG.parent.mkdir(exist_ok=True)
    with LOG.open("a", encoding="utf-8") as f:
        f.write(line + "\n")


def load_state(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8")) if path.exists() else {}


def state_path(t: dict) -> Path:
    return HERE / t["state"] if t.get("state") else STATE


def get_targets(cfg: dict) -> list[dict]:
    """同步目标列表。旧配置没有 targets 时只有 QQ 一个，状态文件仍是 state.json。"""
    targets = cfg.get("targets") or [{
        "name": "QQ", "base_url": cfg["qq_base_url"], "calendar": cfg["qq_calendar"],
        "user_key": "qq_user", "pass_key": "qq_code"}]
    return [t for t in targets if t.get("enabled", True)]


def pick_target(cfg: dict, name: str | None) -> dict:
    targets = get_targets(cfg)
    if not name:
        return targets[0]
    for t in targets:
        if t["name"] == name:
            return t
    raise SystemExit(f"config.json 里没有名为“{name}”的目标（有：{'、'.join(t['name'] for t in targets)}）")


def connect(t: dict, secrets: dict, timeout: int):
    """返回 (dav, 日历列表, 目标日历 | None)。"""
    user, password = secrets.get(t["user_key"]), secrets.get(t["pass_key"])
    if not (user and password):
        hint = "Sync.cmd setup-home" if t["user_key"] != "qq_user" else "Sync.cmd setup"
        raise RuntimeError(f"{t['name']} 还没有凭据，请先运行：{hint}")
    dav = CalDAV(t["base_url"], user, password, timeout, t["name"], bool(t.get("direct")))
    calendars = dav.discover()
    if t.get("calendar"):
        target = next((c for c in calendars if c[1] == t["calendar"]), None)
    else:
        target = calendars[0] if calendars else None
    return dav, calendars, target


def cmd_setup(_args) -> None:
    user = input("QQ 邮箱地址（如 user@example.com）：").strip()
    code = getpass.getpass("QQ 邮箱授权码（输入不显示）：").strip()
    url = getpass.getpass("Google 日历私密 iCal 地址（输入不显示）：").strip()
    if not (user and code and url):
        raise SystemExit("三项都不能为空")
    if "/private-" not in url:
        print("提示：这个地址看起来不是“私密地址”，请在 Google 日历设置 → 集成日历里复制“iCal 格式的私密地址”。")
    old = load_secrets() if SECRETS.exists() else {}
    save_secrets({**old, "qq_user": user, "qq_code": code, "google_url": url})
    load_config()
    print(f"已加密保存到 {SECRETS.name}（仅当前 Windows 用户可解密）。下一步：Sync.cmd check")


def cmd_setup_home(_args) -> None:
    """经 WireGuard 隧道用管理员钥匙（1Password SSH agent）读服务器上的密码，不显示。"""
    import subprocess
    ssh = Path(r"C:\Windows\System32\OpenSSH\ssh.exe")
    key = Path.home() / ".ssh" / "wxhub_ed25519.pub"
    print("正在从国内服务器读取自建 CalDAV 的密码（1Password 可能会弹窗确认）…")
    r = subprocess.run([str(ssh), "-F", str(Path.home() / ".ssh" / "ucloud.conf"), "-o", "IdentitiesOnly=yes", "-o", "BatchMode=yes",
                        "-o", "ConnectTimeout=15", "-i", str(key), "ucloud-admin",
                        r"type C:\caldav\secrets\password.txt"],
                       capture_output=True, text=True, timeout=120)
    password = r.stdout.strip()
    if r.returncode != 0 or not re.fullmatch(r"[A-Za-z0-9]{16,64}", password):
        raise SystemExit(f"读取失败（ssh 退出码 {r.returncode}）：检查 WireGuard 隧道和 1Password")
    secrets = load_secrets() if SECRETS.exists() else {}
    secrets.update({"home_user": "galin", "home_pass": password})
    save_secrets(secrets)
    print(f"已加密保存到 {SECRETS.name}。下一步：Sync.cmd check")


def cmd_create_calendar(args) -> None:
    cfg, secrets = load_config(), load_secrets()
    t = pick_target(cfg, args.target)
    dav, calendars, _ = connect(t, secrets, cfg["timeout"])
    if any(name == args.name for _, name in calendars):
        raise SystemExit(f"{t['name']} 上已经有名为“{args.name}”的日历了")
    dav.make_calendar(args.name)
    # QQ 会自己分配日历地址，不一定是请求的那个，所以按名字确认
    if not any(name == args.name for _, name in dav.discover()):
        raise RuntimeError("服务器返回创建成功，但日历列表里找不到它")
    if cfg.get("targets"):
        for x in cfg["targets"]:
            if x["name"] == t["name"]:
                x["calendar"] = args.name
    else:
        cfg["qq_calendar"] = args.name
    CONFIG.write_text(json.dumps(cfg, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"已在 {t['name']} 上新建日历“{args.name}”，并设为同步目标（config.json）")


def cmd_check(_args) -> int:
    cfg, secrets = load_config(), load_secrets()
    ics = fetch_google(secrets["google_url"], cfg["google_proxy"], cfg["timeout"])
    desired = split_events(ics)
    print(f"Google：{len(desired)} 个日程条目（无例外的重复日程算 1 条，带停课/调课的系列按节展开）")
    if unexpanded:
        print(f"注意：{len(unexpanded)} 个系列的重复规则无法展开，停课日期会被 QQ 丢掉：{'、'.join(unexpanded)}")
    bad = 0
    for t in get_targets(cfg):
        print(f"\n【{t['name']}】{t['base_url']}")
        try:
            dav, calendars, target = connect(t, secrets, cfg["timeout"])
            for url, name in calendars:
                print(f"  - {name}{'  ← 目标' if target and url == target[0] else ''}")
            if not calendars:
                print("  （没有任何日历，可用 create-calendar 新建）")
            if not target:
                raise RuntimeError(f"config.json 里的目标日历“{t.get('calendar')}”不在上面的列表里")
            state = load_state(state_path(t))
            desired = split_events(ics, bool(t.get("expand_all")))
            if t.get("expand_all"):
                print(f"  （这个目标所有重复日程都按节展开：{len(desired)} 条）")
            server = remap_server(dav.list_events(target[0]), target[0], set(desired) | set(state))
        except (RuntimeError, ValueError, OSError, ET.ParseError) as e:
            print(f"  错误：{e}")
            bad += 1
            continue
        actions = plan(desired, server, state)
        counts = {k: sum(1 for a in actions if a[0] == k) for k in ("create", "update", "delete")}
        others = sum(1 for uid in server if not is_managed(uid, state))
        print(f"  目标日历现有 {len(server)} 个日程，其中 {others} 个不是来自 Google，不会被改动")
        print(f"  计划：新增 {counts['create']}，更新 {counts['update']}，删除 {counts['delete']}（check 不做任何写入）")
        if reason := guard(actions, desired, server, state):
            print("  注意：" + reason)
    return 1 if bad else 0


def sync_target(t: dict, ics: str, secrets: dict, cfg: dict, force: bool) -> bool:
    tag = f"[{t['name']}]"
    desired = split_events(ics, bool(t.get("expand_all")))
    state_file = state_path(t)
    try:
        dav, _, target = connect(t, secrets, cfg["timeout"])
        if not target:
            raise RuntimeError(f"找不到名为“{t.get('calendar')}”的日历")
        server = dav.list_events(target[0])
    except (RuntimeError, ValueError, OSError, ET.ParseError) as e:
        log(f"{tag} 失败 {e}")
        return False
    state = load_state(state_file)
    server = remap_server(server, target[0], set(desired) | set(state))
    actions = plan(desired, server, state)
    if not force and (reason := guard(actions, desired, server, state)):
        log(f"{tag} 停止 {reason}")
        return False

    done = {"create": 0, "update": 0, "delete": 0}
    failed = []
    try:
        for kind, uid, item, ics, fp in actions:
            if kind == "delete":
                status = dav.delete(*item)
                ok = status in (200, 204, 404)
                if ok:
                    state.pop(uid, None)
            else:
                href, etag = item if item else (resource_href(target[0], uid), None)
                status = dav.put(href, ics, etag, create=kind == "create")
                ok = status in (200, 201, 204)
                if ok:
                    state[uid] = fp
            if ok:
                done[kind] += 1
            else:
                failed.append(f"{kind}:{status}")
    except OSError as e:
        failed.append(f"网络中断:{type(e).__name__}")
    finally:
        # 已不在 Google、也不在目标上的记录清掉；中途出错也保存已完成的部分
        for uid in [u for u in state if u not in desired and u not in server]:
            state.pop(uid)
        state_file.write_text(json.dumps(state, ensure_ascii=False, indent=0), encoding="utf-8")

    summary = f"新增 {done['create']} 更新 {done['update']} 删除 {done['delete']}"
    if failed:
        log(f"{tag} 部分失败 {summary}；失败 {len(failed)} 项：{', '.join(failed[:10])}")
        return False
    note = f"；{len(unexpanded)} 个系列未展开：{'、'.join(unexpanded)}" if unexpanded else ""
    log(f"{tag} 完成 {summary}（Google {len(desired)} 条{note}）")
    return True


def cmd_sync(args) -> int:
    cfg, secrets = load_config(), load_secrets()
    try:
        ics = fetch_google(secrets["google_url"], cfg["google_proxy"], cfg["timeout"])
        split_events(ics)  # 先校验一遍，不是日历数据就整体停下
    except (RuntimeError, ValueError, OSError) as e:
        log(f"失败 {e}")
        return 1
    results = [sync_target(t, ics, secrets, cfg, args.force) for t in get_targets(cfg)]
    return 0 if all(results) else 1


def main(argv=None) -> int:
    for stream in (sys.stdout, sys.stderr):
        if stream and hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8", errors="replace")
    ap = argparse.ArgumentParser(description="Google 日历 → CalDAV（QQ / 自建）单向同步")
    sub = ap.add_subparsers(dest="cmd", required=True)
    sub.add_parser("setup").set_defaults(fn=cmd_setup)
    sub.add_parser("setup-home").set_defaults(fn=cmd_setup_home)
    sub.add_parser("check").set_defaults(fn=cmd_check)
    p = sub.add_parser("create-calendar")
    p.add_argument("name")
    p.add_argument("--target", help="config.json targets 里的目标名；默认第一个")
    p.set_defaults(fn=cmd_create_calendar)
    p = sub.add_parser("sync")
    p.add_argument("--force", action="store_true", help="跳过大面积删除保护")
    p.set_defaults(fn=cmd_sync)
    args = ap.parse_args(argv)
    try:
        return args.fn(args) or 0
    except (RuntimeError, ValueError, OSError) as e:
        print(f"错误：{e}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
