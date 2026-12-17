"""Loopback-first REST service. Run: python -m hub.server --root <hub directory>."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import logging
import os
from pathlib import Path
import signal
import hmac
import threading
from urllib.parse import urlsplit

from . import VERSION
from .core import APIError, Hub, fields, text
from .ui_auth import BrowserSessions


class Handler(BaseHTTPRequestHandler):
    server_version = "PersonalAIHub/" + VERSION

    def setup(self):
        super().setup()
        self.connection.settimeout(10)

    def log_message(self, *args):
        # Access logs contain neither credentials, request bodies nor query text.
        pass

    def reply(self, status, body, headers=None):
        data = json.dumps(body, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("X-Content-Type-Options", "nosniff")
        for name, value in (headers or {}).items():
            self.send_header(name, value)
        self.end_headers()
        self.wfile.write(data)

    def static(self, relative, content_type):
        data = (self.server.hub.root / "web" / relative).read_bytes()
        self.send_response(200)
        self.send_header("Content-Type", content_type)
        self.send_header("Content-Length", str(len(data)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Referrer-Policy", "no-referrer")
        self.send_header("X-Content-Type-Options", "nosniff")
        self.send_header("Content-Security-Policy", "default-src 'self'; script-src 'self'; style-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'")
        self.end_headers()
        self.wfile.write(data)

    def body(self):
        if self.headers.get("Transfer-Encoding"):
            raise APIError(400, "Chunked bodies are unsupported")
        if self.headers.get_content_type() != "application/json":
            raise APIError(415, "Use application/json")
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= 65536:
                raise APIError(413, "Body must be 1..65536 bytes")
            value = json.loads(self.rfile.read(size))
            if not isinstance(value, dict):
                raise APIError(400, "JSON object required")
            return value
        except (ValueError, UnicodeError):
            raise APIError(400, "Invalid JSON body") from None

    def handle_api(self):
        path = urlsplit(self.path).path.rstrip("/") or "/"
        try:
            # Reject DNS rebinding and browser cross-origin requests. No CORS.
            host = self.headers.get("Host", "").lower()
            allowed = {f"127.0.0.1:{self.server.server_port}", f"localhost:{self.server.server_port}"}
            public_port = os.environ.get("HUB_PUBLIC_PORT", str(self.server.server_port))
            allowed.update({f"127.0.0.1:{public_port}", f"localhost:{public_port}"})
            if host not in allowed:
                raise APIError(403, "Invalid Host")
            origin = self.headers.get("Origin")
            if origin and origin not in {f"http://{h}" for h in allowed}:
                raise APIError(403, "Cross-origin requests denied")
            hub = self.server.hub
            static_files = {"/": ("manager.html", "text/html; charset=utf-8"),
                "/manage": ("manager.html", "text/html; charset=utf-8"),
                "/assets/manager.js": ("manager.js", "text/javascript; charset=utf-8"),
                "/assets/manager.css": ("manager.css", "text/css; charset=utf-8")}
            if self.command == "GET" and path in static_files:
                return self.static(*static_files[path])
            if self.command == "GET" and path == "/health":
                with hub.db() as db:
                    schema_version = db.execute("SELECT max(version) FROM schema_versions").fetchone()[0]
                return self.reply(200, {"status": "ok", "service": "personal-ai-hub", "version": VERSION,
                    "instance_id": hub.instance_id, "auth_mode": hub.auth_mode,
                    "memory_backend": hub.memory.name, "schema_version": schema_version,
                    "credential_provider": "windows-dpapi" if hub.local_credentials and hub.auth_mode == "env" else "environment" if hub.auth_mode == "env" else "demo",
                    "capabilities": {"memory": True, "projects": True, "resources": True,
                        "decisions": True, "memory_manager": True, "restore": True, "memory_visibility": True,
                        "project_members": True,
                        "agent_delegation": False, "secret_execution": False}})
            if self.command == "GET" and path == "/openapi.json":
                return self.reply(200, json.loads((hub.root / "docs/openapi.json").read_text(encoding="utf-8")))
            if self.command == "POST" and path == "/v1/ui/redeem":
                body = self.body()
                fields(body, ("ticket",), ("ticket",))
                state, cookie = self.server.ui.redeem(body["ticket"])
                return self.reply(200, {"agent_id": "owner", "csrf_token": state["csrf"]}, {"Set-Cookie": cookie})
            session = None
            if self.headers.get("Authorization"):
                principal = hub.authenticate(self.headers.get("Authorization"))
            else:
                session = self.server.ui.state(self.headers.get("Cookie"))
                principal = session["principal"]
                if self.command != "GET" and not hmac.compare_digest(self.headers.get("X-Hub-CSRF", ""), session["csrf"]):
                    raise APIError(403, "CSRF verification required")
            method = self.command
            if method == "POST" and path == "/v1/ui/ticket":
                self.body()
                return self.reply(200, {"ticket": self.server.ui.issue(principal)})
            if method == "GET" and path == "/v1/ui/state":
                if not session:
                    raise APIError(401, "Browser session required")
                return self.reply(200, {"agent_id": principal["id"], "csrf_token": session["csrf"]})
            if method == "POST" and path == "/v1/ui/logout":
                if session:
                    self.server.ui.logout(self.headers.get("Cookie"))
                return self.reply(200, {"signed_out": True}, {"Set-Cookie": "hub_session=; HttpOnly; SameSite=Strict; Path=/; Max-Age=0"})
            if method == "GET" and path == "/v1/identity":
                return self.reply(200, {"agent_id": principal["id"], "read_scopes": hub.scopes(principal),
                    "write_scopes": hub.scopes(principal, True), "manage_projects": principal.get("manage_projects", False),
                    "owner": principal.get("owner", False)})
            if path == "/v1/projects":
                if method == "GET":
                    return self.reply(200, {"items": hub.projects(principal)})
                if method == "POST":
                    return self.reply(201, hub.create_project(principal, self.body()))
            if method == "POST" and path == "/v1/memories":
                return self.reply(201, hub.remember(principal, self.body()))
            if method == "POST" and path == "/v1/search":
                return self.reply(200, {"items": hub.search(principal, self.body())})
            if method == "POST" and path == "/v1/memories/list":
                return self.reply(200, hub.list_memories(principal, self.body()))
            if method == "POST" and path == "/v1/context":
                body = self.body()
                fields(body, ("project_id", "query", "max_chars"), ("project_id",))
                project_id = text(body["project_id"], "project_id", 64)
                hub.authorize(principal, f"project:{project_id}")
                budget = body.get("max_chars", 6000)
                if type(budget) is not int or not 256 <= budget <= 20000:
                    raise APIError(400, "max_chars must be 256..20000")
                scopes = ["shared", f"project:{project_id}", f"agent:{principal['id']}"]
                scopes = [s for s in scopes if s in hub.scopes(principal)]
                memories = hub.search(principal, {"query": body.get("query", ""), "scopes": scopes, "limit": 100})
                decisions = hub.search(principal, {"scopes": [f"project:{project_id}"], "kind": "decision", "limit": 10})
                project = next(p for p in hub.projects(principal) if p["id"] == project_id)
                context = f"Project: {project['name']}\n{project['summary']}\n"
                used, seen = [], set()
                for m in decisions + memories:
                    if m["id"] in seen:
                        continue
                    seen.add(m["id"])
                    line = f"[{m['scope']} | {m['id']} | {m['kind']}] {m['content']}\n"
                    if len(context) + len(line) <= budget:
                        context += line
                        used.append(m["id"])
                return self.reply(200, {"text": context[:budget], "memory_ids": used, "max_chars": budget})
            parts = path.split("/")
            if len(parts) >= 4 and parts[1:3] == ["v1", "memories"]:
                memory_id = parts[3]
                if len(parts) == 4 and method == "GET":
                    return self.reply(200, hub.get_memory(principal, memory_id))
                if len(parts) == 5 and parts[4] == "visibility" and method in ("GET", "POST"):
                    return self.reply(200, hub.visibility(principal, memory_id, self.body() if method == "POST" else None))
                if len(parts) == 5 and method == "POST" and parts[4] == "archive":
                    self.body()  # Explicit JSON {}, consistent with all POST requests.
                    return self.reply(200, hub.archive(principal, memory_id))
                if len(parts) == 5 and method == "POST" and parts[4] == "restore":
                    self.body()
                    return self.reply(200, hub.restore(principal, memory_id))
                if len(parts) == 5 and method == "POST" and parts[4] == "correct":
                    old = hub.get_memory(principal, memory_id)
                    body = self.body()
                    fields(body, ("content", "source"), ("content",))
                    old_body = {k: old[k] for k in ("scope", "kind", "tags", "metadata", "source")}
                    old_body.update(body)
                    return self.reply(201, hub.remember(principal, old_body, supersedes=memory_id))
            if len(parts) == 5 and parts[1:3] == ["v1", "projects"]:
                project_id, operation = parts[3:5]
                if operation == "members" and method in ("GET", "POST"):
                    return self.reply(200, hub.project_members(principal, project_id,
                        self.body() if method == "POST" else None))
                if operation == "resources" and method in ("GET", "POST"):
                    result = hub.resource(principal, project_id, self.body() if method == "POST" else None)
                    return self.reply(201 if method == "POST" else 200, result if method == "POST" else {"items": result})
                if operation == "bundle" and method == "GET":
                    return self.reply(200, hub.bundle(principal, project_id))
            if method == "GET" and path == "/v1/audit":
                if not principal.get("manage_projects"):
                    raise APIError(403, "Audit access denied")
                with hub.db() as db:
                    events = [dict(r) for r in db.execute("SELECT * FROM audit_events ORDER BY id DESC LIMIT 100")]
                return self.reply(200, {"items": events})
            raise APIError(404, "Endpoint not found; delegation and secret execution are not enabled")
        except APIError as error:
            self.reply(error.status, {"error": error.message})
        except Exception as error:
            logging.error("Request failed: %s", type(error).__name__)
            self.reply(500, {"error": "Internal error; inspect local server log"})

    do_GET = handle_api
    do_POST = handle_api


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(Path(__file__).resolve().parents[1]))
    args = parser.parse_args()
    bind = os.environ.get("HUB_BIND", "127.0.0.1")
    if bind not in ("127.0.0.1", "localhost") and not (
        bind == "0.0.0.0" and os.environ.get("HUB_CONTAINER") == "1"):
        raise RuntimeError("Native mode is restricted to loopback; container requires localhost port publication")
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    hub = Hub(args.root)
    server = ThreadingHTTPServer((bind, int(os.environ.get("HUB_PORT", "8787"))), Handler)
    server.daemon_threads = True
    server.hub = hub
    server.ui = BrowserSessions()
    def shutdown(*_):
        threading.Thread(target=server.shutdown, daemon=True).start()
    signal.signal(signal.SIGTERM, shutdown)
    logging.info("Personal AI Hub %s at %s:%s; backend=%s auth=%s", VERSION, bind, server.server_port, hub.memory.name, hub.auth_mode)
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
