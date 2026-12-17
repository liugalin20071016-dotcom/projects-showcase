"""Real HTTP write/read/isolation acceptance. Uses synthetic records only."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import sqlite3
import uuid
from datetime import datetime, timezone

from hub.client import HubClient
from hub.local_auth import token_for

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", default="http://127.0.0.1:8787")
    parser.add_argument("--read-back", action="store_true")
    args = parser.parse_args()
    config = json.loads((ROOT / "config/hub.json").read_text(encoding="utf-8"))
    clients = {a["id"]: HubClient(token_for(ROOT, a["id"]), args.base_url) for a in config["agents"]}
    a, b, reviewer = clients["codex"], clients["claude"], clients["reviewer"]
    report_path = ROOT / "logs/acceptance.json"
    checks = []
    def check(name, condition):
        if not condition:
            raise AssertionError(name)
        checks.append(name)
    def code(client, method, path, body, expected):
        status, result = client.request(method, path, body)
        check(f"{method} {path}: HTTP {expected}", status == expected)
        return result

    if args.read_back:
        previous = json.loads(report_path.read_text(encoding="utf-8"))
        ids = previous["memory_ids"]
        check("shared persisted after restart", code(b, "GET", f"/v1/memories/{ids['shared']}", None, 200)["content"].startswith(previous["marker"]))
        code(b, "GET", f"/v1/memories/{ids['private']}", None, 404)
        code(b, "GET", f"/v1/memories/{ids['isolated']}", None, 404)
        check("corrected record persisted", code(a, "GET", f"/v1/memories/{ids['corrected']}", None, 200)["status"] == "active")
        previous["persistence"] = {"passed": True, "checks": checks, "verified_at": datetime.now(timezone.utc).isoformat()}
        report_path.write_text(json.dumps(previous, ensure_ascii=False, indent=2), encoding="utf-8")
        print(json.dumps(previous["persistence"], ensure_ascii=False, indent=2))
        return

    marker = "hub验收-" + uuid.uuid4().hex
    shared = a.remember("shared", marker + " 共享偏好：本地持久化", kind="preference", tags=["synthetic-test"])
    private = a.remember("agent:codex", marker + " Codex私有计划", tags=["synthetic-test"])
    private_b = b.remember("agent:claude", marker + " Claude私有计划", tags=["synthetic-test"])
    project = a.remember("project:personal-ai-hub", marker + " 项目共同决策", kind="decision", tags=["synthetic-test"])
    isolated = a.remember("project:isolation-lab", marker + " 独立项目内容", tags=["synthetic-test"])
    check("codex write then retrieve Chinese query", shared["id"] in {r["id"] for r in a.search("共享偏好")})
    visible_b = {r["id"] for r in b.search(marker)}
    check("claude reads shared and common project", {shared["id"], project["id"], private_b["id"]} <= visible_b)
    check("claude search excludes other agent/private project", not {private["id"], isolated["id"]} & visible_b)
    check("codex search excludes claude private", private_b["id"] not in {r["id"] for r in a.search(marker)})
    code(b, "GET", f"/v1/memories/{private['id']}", None, 404)
    code(b, "GET", f"/v1/memories/{isolated['id']}", None, 404)
    code(b, "POST", "/v1/search", {"query": marker, "scopes": ["agent:codex"]}, 403)
    code(b, "POST", "/v1/search", {"query": marker, "scopes": ["project:isolation-lab"]}, 403)
    code(b, "POST", "/v1/memories", {"scope": "agent:codex", "content": marker}, 403)
    code(b, "POST", "/v1/memories", {"scope": "project:isolation-lab", "content": marker}, 403)
    code(reviewer, "POST", "/v1/memories", {"scope": "shared", "content": marker}, 403)
    code(reviewer, "POST", "/v1/memories", {"scope": "project:personal-ai-hub", "content": marker}, 403)
    code(b, "POST", "/v1/memories", {"scope": "shared", "content": marker, "created_by": "codex"}, 400)
    status, _ = b.request("POST", "/v1/search", {"scopes": ["agent:codex"]}, {"X-Agent-ID": "codex"})
    check("forged agent header cannot expand authority", status == 403)
    status, _ = a.request("GET", "/health", extra_headers={"Host": "evil.example"})
    check("DNS rebinding Host rejected", status == 403)
    status, _ = a.request("POST", "/v1/search", {}, {"Origin": "https://evil.example"})
    check("cross-origin browser request rejected", status == 403)
    code(a, "POST", "/v1/search", {"kind": {"invalid": True}}, 400)
    code(b, "POST", "/v1/projects", {"id": "should-not-exist", "name": "Invalid", "members": {"claude": "writer"}}, 403)
    code(a, "POST", "/v1/projects", {"id": "../escape", "name": "Invalid", "members": {"codex": "writer"}}, 400)
    code(a, "POST", "/v1/projects/personal-ai-hub/resources", {"name": "Invalid", "kind": "file", "uri": "../isolation-lab/test"}, 400)
    code(a, "POST", "/v1/projects/personal-ai-hub/resources", {"name": "Invalid", "kind": "credential_ref", "uri": "plaintext-placeholder"}, 400)
    reference = code(a, "POST", "/v1/projects/personal-ai-hub/resources", {"name": "Synthetic 1Password reference", "kind": "credential_ref", "uri": "op://PlaceholderVault/PlaceholderServer/ssh-key"}, 201)
    code(b, "GET", "/v1/projects/isolation-lab/resources", None, 403)
    bundle = code(b, "GET", "/v1/projects/personal-ai-hub/bundle", None, 200)
    check("project export excludes private and other project", all(r["scope"] == "project:personal-ai-hub" for r in bundle["memories"]))
    context = code(b, "POST", "/v1/context", {"project_id": "personal-ai-hub", "query": marker, "max_chars": 1600}, 200)
    check("context bounded and isolated", len(context["text"]) <= 1600 and private["id"] not in context["memory_ids"] and isolated["id"] not in context["memory_ids"])
    corrected = code(a, "POST", f"/v1/memories/{private['id']}/correct", {"content": marker + " 已修正的Codex私有计划"}, 201)
    check("correction preserves history", code(a, "GET", f"/v1/memories/{private['id']}", None, 200)["status"] == "superseded")
    code(a, "POST", f"/v1/memories/{private['id']}/correct", {"content": "repeat"}, 409)
    code(b, "POST", f"/v1/memories/{corrected['id']}/archive", {}, 404)
    code(b, "POST", f"/v1/memories/{private_b['id']}/archive", {}, 200)
    check("archive excluded from search", private_b["id"] not in {r["id"] for r in b.search(marker)})
    check("literal query wildcards do not match everything", not a.search(marker + "%"))
    code(HubClient("invalid-placeholder", args.base_url), "POST", "/v1/search", {"query": marker}, 401)
    code(HubClient("", args.base_url), "GET", "/v1/identity", None, 401)
    code(b, "POST", "/v1/agents/delegate", {}, 404)
    code(b, "POST", "/v1/secrets/execute", {}, 404)
    with ThreadPoolExecutor(max_workers=4) as pool:
        concurrent = list(pool.map(lambda i: a.remember("agent:codex", marker + f" 并发-{i}", tags=["synthetic-test"]), range(4)))
    check("concurrent writes are durable", {r["id"] for r in concurrent} <= {r["id"] for r in a.search(marker, ["agent:codex"])})
    new_project_id = "acceptance-" + uuid.uuid4().hex[:12]
    new_project = code(a, "POST", "/v1/projects", {"id": new_project_id, "name": "API项目创建验收", "summary": "合成验收空间", "members": {"codex": "writer", "claude": "reader"}}, 201)
    check("workspace bundle created", (ROOT / new_project["workspace"] / ".personal-ai/manifest.json").is_file())
    code(b, "POST", "/v1/memories", {"scope": f"project:{new_project_id}", "content": marker}, 403)
    code(reviewer, "GET", f"/v1/projects/{new_project_id}/bundle", None, 403)
    with sqlite3.connect(ROOT / "data/hub.sqlite3") as db:
        check("SQLite integrity", db.execute("PRAGMA integrity_check").fetchone()[0] == "ok")
        check("denials audited without content", db.execute("SELECT count(*) FROM audit_events WHERE outcome='denied'").fetchone()[0] >= 6)
    result = {"passed": True, "base_url": args.base_url, "marker": marker, "checks": checks, "check_count": len(checks),
        "verified_at": datetime.now(timezone.utc).isoformat(), "memory_ids": {"shared": shared["id"], "private": private["id"], "isolated": isolated["id"], "corrected": corrected["id"]},
        "resource_ref_id": reference["id"], "created_project_id": new_project_id,
        "test_data": "Synthetic records retained for inspection; do not treat them as personal facts."}
    report_path.parent.mkdir(exist_ok=True)
    report_path.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf-8")
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
