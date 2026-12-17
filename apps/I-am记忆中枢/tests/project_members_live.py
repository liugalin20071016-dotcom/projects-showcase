"""Grant only ZCode's Hub project role via owner API, then verify API + MCP."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import uuid

if __package__ in (None, ""):
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from hub.client import HubClient
from hub.local_auth import token_for

PROJECT = "personal-ai-hub"
SCOPE = "project:" + PROJECT


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", required=True)
    parser.add_argument("--grant", action="store_true")
    parser.add_argument("--read-back", action="store_true")
    args = parser.parse_args()
    if args.grant and args.read_back:
        parser.error("read-back must not grant permissions")
    root = Path(args.root).resolve()
    clients = {a: HubClient(token_for(root, a)) for a in ("owner", "codex", "claude", "zcode", "reviewer")}
    checks = []
    report = {"project_id": PROJECT, "scope": SCOPE, "requested_member": "zcode", "requested_role": "writer", "checks": checks}

    def check(label, condition):
        checks.append({"check": label, "passed": bool(condition)})
        if not condition:
            raise RuntimeError("Verification failed: " + label)

    def request(agent, method, path, body=None, status=200):
        actual, response = clients[agent].request(method, path, body)
        check(f"{agent} {method} {path} status={status}", actual == status)
        return response

    def snapshot():
        records, offset = {}, 0
        while True:
            page = request("owner", "POST", "/v1/memories/list", {"scope": SCOPE, "status": "all", "offset": offset, "limit": 100})
            for record in page["items"]:
                records[record["id"]] = hashlib.sha256(json.dumps(record, sort_keys=True, ensure_ascii=False).encode()).hexdigest()
            offset += len(page["items"])
            if offset >= page["total"]:
                return records
            check("pagination makes progress", bool(page["items"]))

    def mcp_tool(agent, name, arguments):
        lines = [{"jsonrpc": "2.0", "id": 0, "method": "initialize", "params": {"protocolVersion": "2025-06-18", "capabilities": {}, "clientInfo": {"name": "membership-acceptance", "version": "1"}}},
                 {"jsonrpc": "2.0", "method": "notifications/initialized"},
                 {"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": name, "arguments": arguments}}]
        process = subprocess.run(["cmd.exe", "/d", "/c", str(root / "Mcp.cmd"), "--agent", agent],
            input="".join(json.dumps(line, ensure_ascii=False) + "\n" for line in lines),
            capture_output=True, text=True, encoding="utf-8", timeout=30,
            env={**os.environ, "PYTHONUTF8": "1", "PYTHONDONTWRITEBYTECODE": "1"})
        check(f"{agent} MCP {name} clean stdio exit", process.returncode == 0 and not process.stderr)
        messages = [json.loads(line) for line in process.stdout.splitlines()]
        check("MCP notifications have no replies", len(messages) == 2)
        result = next(message["result"] for message in messages if message["id"] == 1)
        check(f"{agent} MCP {name} succeeds", not result.get("isError"))
        return json.loads(result["content"][0]["text"])

    record_id = None
    try:
        baseline = snapshot() if args.grant else None
        claude_before = request("claude", "GET", "/v1/identity")
        before = request("owner", "GET", f"/v1/projects/{PROJECT}/members")
        check("Claude was already a writer", before["members"].get("claude") == "writer")
        if args.grant:
            changed = request("owner", "POST", f"/v1/projects/{PROJECT}/members",
                {"agent_id": "zcode", "role": "writer", "expected_role": before["members"].get("zcode")})
            check("all other project members unchanged", {k: v for k, v in changed["members"].items() if k != "zcode"} == {k: v for k, v in before["members"].items() if k != "zcode"})
            report["members_before"] = before["members"]
        after = request("owner", "GET", f"/v1/projects/{PROJECT}/members")
        check("ZCode and Claude are writers", after["members"].get("zcode") == after["members"].get("claude") == "writer")
        report["members_after"] = after["members"]
        for agent in ("zcode", "claude"):
            identity = request(agent, "GET", "/v1/identity")
            check(agent + " project read and write scopes", SCOPE in identity["read_scopes"] and SCOPE in identity["write_scopes"])
            check(agent + " is not owner or project manager", not identity["owner"] and not identity["manage_projects"])
            request(agent, "POST", "/v1/context", {"project_id": PROJECT, "max_chars": 600})
            request(agent, "POST", "/v1/context", {"project_id": "isolation-lab", "max_chars": 600}, status=403)
            request(agent, "POST", "/v1/search", {"scopes": ["agent:codex"], "limit": 1}, status=403)
        zcode_projects = request("zcode", "GET", "/v1/projects")["items"]
        check("ZCode joins only the requested project", [(p["id"], p["role"]) for p in zcode_projects] == [(PROJECT, "writer")])
        check("Claude permissions unchanged", request("claude", "GET", "/v1/identity") == claude_before)
        for agent in ("codex", "claude", "zcode", "reviewer"):
            request(agent, "GET", f"/v1/projects/{PROJECT}/members", status=403)
            if not args.read_back:
                request(agent, "POST", f"/v1/projects/{PROJECT}/members", {"agent_id": "zcode", "role": "writer"}, status=403)
        identity = mcp_tool("zcode", "hub_identity", {})
        check("ZCode MCP sees granted project immediately", SCOPE in identity["read_scopes"] and SCOPE in identity["write_scopes"])
        check("ZCode MCP project list", mcp_tool("zcode", "project_list", {})["items"][0]["role"] == "writer")
        context = mcp_tool("zcode", "memory_context", {"project_id": PROJECT, "max_chars": 600})
        check("ZCode MCP project context readable", bool(context["text"]))
        if not args.read_back:
            marker = "synthetic-member-grant-" + uuid.uuid4().hex
            created = mcp_tool("zcode", "memory_remember", {"scope": SCOPE, "content": "[synthetic-test] " + marker + " ZCode project writer acceptance; not a user fact.",
                "tags": ["synthetic-test", "membership-acceptance"], "source": "verified-project-membership-2026-10-07"})
            record_id = created["id"]
            check("MCP write attributed to ZCode", created["created_by"] == "zcode" and created["scope"] == SCOPE)
            check("MCP exact read", mcp_tool("zcode", "memory_get", {"id": record_id})["id"] == record_id)
            found = mcp_tool("zcode", "memory_search", {"query": marker, "scopes": [SCOPE], "limit": 10})
            check("MCP project search finds new record", record_id in [m["id"] for m in found["items"]])
            for agent in ("codex", "claude"):
                request(agent, "GET", "/v1/memories/" + record_id)
            archived = mcp_tool("zcode", "memory_archive", {"id": record_id})
            check("synthetic record finally archived", archived["status"] == "archived")
            report["synthetic_record_id"] = record_id
        if baseline is not None:
            current = snapshot()
            check("all pre-existing project memories and ACLs unchanged", all(current.get(k) == v for k, v in baseline.items()))
            report["unchanged_existing_project_records"] = len(baseline)
        report["passed"] = True
    finally:
        if record_id is not None:
            # Only this script's own synthetic record is touched on failure.
            status, existing = clients["zcode"].request("GET", "/v1/memories/" + record_id)
            if status == 200 and existing.get("status") == "active":
                clients["zcode"].request("POST", "/v1/memories/" + record_id + "/archive", {})
        report["check_count"] = len(checks)
        output = root / "logs" / ("project-membership-read-back.json" if args.read_back else "project-membership-acceptance.json")
        output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps({"passed": report["passed"], "checks": len(checks), "members": report["members_after"], "synthetic_record_id": report.get("synthetic_record_id"), "report": str(output)}, ensure_ascii=False))


if __name__ == "__main__":
    main()
