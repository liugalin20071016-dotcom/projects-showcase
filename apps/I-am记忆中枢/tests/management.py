"""Authenticated management, reversible lifecycle and real stdio MCP acceptance."""
from http.cookiejar import CookieJar
import json
from pathlib import Path
import subprocess
import sys
from urllib.error import HTTPError
from urllib.request import Request, build_opener, HTTPCookieProcessor, ProxyHandler
import uuid

from hub.client import HubClient
from hub.local_auth import token_for

ROOT = Path(__file__).resolve().parents[1]
BASE = "http://127.0.0.1:8787"


def main():
    checks = []
    def check(name, condition):
        if not condition:
            raise AssertionError(name)
        checks.append(name)
    owner = HubClient(token_for(ROOT, "owner"))
    codex = HubClient(token_for(ROOT, "codex"))
    claude = HubClient(token_for(ROOT, "claude"))
    _, health = owner.request("GET", "/health")
    check("formal local authentication active", health["auth_mode"] == "env" and health["credential_provider"] == "windows-dpapi")
    check("demo owner token rejected", HubClient("placeholder-demo-owner").request("GET", "/v1/identity")[0] == 401)
    marker = "management-test-" + uuid.uuid4().hex
    private = claude.remember("agent:claude", marker + " 合成私有记忆", source="management-acceptance", tags=["synthetic-test"])
    check("owner can manage another agent's private test record", owner.request("GET", "/v1/memories/" + private["id"])[0] == 200)
    check("codex still cannot read claude private", codex.request("GET", "/v1/memories/" + private["id"])[0] == 404)
    check("codex cannot mint owner login", codex.request("POST", "/v1/ui/ticket", {})[0] == 403)
    _, result = owner.request("POST", "/v1/memories/" + private["id"] + "/correct", {"content": marker + " 更正后内容"})
    corrected = result["id"]
    check("owner correction retains lineage", result["supersedes"] == private["id"])
    owner.request("POST", "/v1/memories/" + corrected + "/archive", {})
    check("recycled record absent from search", not claude.search(marker))
    status, recycled = owner.request("POST", "/v1/memories/list", {"scope": "agent:claude", "query": marker, "status": "archived"})
    check("recycle bin lists archived memory", status == 200 and corrected in {m["id"] for m in recycled["items"]})
    check("restore works", owner.request("POST", "/v1/memories/" + corrected + "/restore", {})[0] == 200)
    check("restored record searchable", corrected in {m["id"] for m in claude.search(marker)})
    owner.request("POST", "/v1/memories/" + private["id"] + "/archive", {})
    check("old version cannot override active correction", owner.request("POST", "/v1/memories/" + private["id"] + "/restore", {})[0] == 409)
    check("agent listing preserves private boundary", codex.request("POST", "/v1/memories/list", {"scope": "agent:claude", "status": "all"})[0] == 403)

    # Cookie/CSRF path: actual HTTP requests, no browser or model sees bearer keys.
    cookies = CookieJar()
    opener = build_opener(ProxyHandler({}), HTTPCookieProcessor(cookies))
    def browser(path, body=None, csrf=None):
        headers = {"Content-Type": "application/json", "Origin": BASE}
        if csrf:
            headers["X-Hub-CSRF"] = csrf
        request = Request(BASE + path, data=json.dumps(body).encode() if body is not None else None, headers=headers)
        try:
            with opener.open(request, timeout=5) as response:
                return response.status, json.load(response)
        except HTTPError as error:
            return error.code, json.load(error)
    _, issued = owner.request("POST", "/v1/ui/ticket", {})
    status, session = browser("/v1/ui/redeem", {"ticket": issued["ticket"]})
    check("one-use owner browser login", status == 200 and session["agent_id"] == "owner")
    check("login ticket replay denied", browser("/v1/ui/redeem", {"ticket": issued["ticket"]})[0] == 401)
    check("owner cookie identity", browser("/v1/identity")[1]["owner"] is True)
    check("browser mutations without CSRF denied", browser("/v1/memories/list", {})[0] == 403)
    check("browser list with CSRF succeeds", browser("/v1/memories/list", {"query": marker}, session["csrf_token"])[0] == 200)
    check("cookie HttpOnly and SameSite", all(c.has_nonstandard_attr("HttpOnly") and c.get_nonstandard_attr("SameSite") == "Strict" for c in cookies))
    browser("/v1/ui/logout", {}, session["csrf_token"])
    check("logout invalidates session", browser("/v1/identity")[0] == 401)

    messages = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-03-26", "capabilities": {}, "clientInfo": {"name": "acceptance", "version": "1"}}},
        {"jsonrpc": "2.0", "method": "notifications/initialized"},
        {"jsonrpc": "2.0", "id": 2, "method": "tools/list"},
        {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "hub_identity", "arguments": {}}},
        {"jsonrpc": "2.0", "id": 4, "method": "tools/call", "params": {"name": "memory_remember", "arguments": {"scope": "agent:codex", "content": marker + " MCP写入验收", "source": "stdio-acceptance", "tags": ["synthetic-test"]}}},
        {"jsonrpc": "2.0", "id": 5, "method": "tools/call", "params": {"name": "memory_search", "arguments": {"query": marker, "scopes": ["agent:codex"]}}},
        {"jsonrpc": "2.0", "id": 6, "method": "tools/call", "params": {"name": "memory_search", "arguments": {"query": marker, "scopes": ["agent:claude"]}}}
    ]
    completed = subprocess.run([sys.executable, "-B", str(ROOT / "hub/mcp_server.py"), "--root", str(ROOT)],
        input="".join(json.dumps(m) + "\n" for m in messages), text=True, encoding="utf-8", capture_output=True, timeout=20)
    check("stdio bridge process completes", completed.returncode == 0)
    responses = {r["id"]: r["result"] for r in map(json.loads, completed.stdout.splitlines())}
    check("MCP initialize exposes instructions", bool(responses[1]["instructions"]))
    check("MCP discovers nine tools", len(responses[2]["tools"]) == 9)
    check("MCP identity fixed to codex", json.loads(responses[3]["content"][0]["text"])["agent_id"] == "codex")
    written = json.loads(responses[4]["content"][0]["text"])
    retrieved = json.loads(responses[5]["content"][0]["text"])
    check("MCP write then retrieval", written["id"] in {m["id"] for m in retrieved["items"]})
    check("MCP cannot cross agent-private boundary", responses[6]["isError"])
    result = {"passed": True, "check_count": len(checks), "checks": checks,
        "test_data": "Only newly created synthetic records were corrected/recycled/restored; prior memories retained",
        "ui_example_id": written["id"]}
    (ROOT / "logs/management-acceptance.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
