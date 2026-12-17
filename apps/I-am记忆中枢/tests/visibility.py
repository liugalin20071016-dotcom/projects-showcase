"""Real HTTP allowlist, history, export, pagination and UI-filter acceptance."""
import json
import argparse
from pathlib import Path
import uuid

from hub.client import HubClient
from hub.local_auth import token_for

ROOT = Path(__file__).resolve().parents[1]


def main():
    clients = {a: HubClient(token_for(ROOT, a)) for a in ("owner", "codex", "claude", "reviewer")}
    owner, codex, claude, reviewer = (clients[a] for a in ("owner", "codex", "claude", "reviewer"))
    checks = []
    def check(name, condition):
        if not condition: raise AssertionError(name)
        checks.append(name)
    def request(client, method, path, body=None, expected=200):
        status, response = client.request(method,path,body)
        check(f"{method} {path}: {expected}", status==expected)
        return response
    parser = argparse.ArgumentParser()
    parser.add_argument("--read-back", action="store_true")
    args = parser.parse_args()
    report_path = ROOT / "logs/visibility-acceptance.json"
    if args.read_back:
        previous = json.loads(report_path.read_text(encoding="utf-8"))
        example_id = previous["ui_example_id"]
        for agent in (codex, claude):
            example = request(agent,"GET","/v1/memories/"+example_id)
            check("two-Agent list persists", example["read_agents"]==["claude","codex"])
        request(reviewer,"GET","/v1/memories/"+example_id,expected=404)
        check("excluded Agent still hidden after restart", example_id not in {m["id"] for m in reviewer.search("权限验收示例")})
        legacy_matches = owner.search("已验证配置：Personal AI Hub 0.1.1", ["project:personal-ai-hub"], limit=1)
        if legacy_matches:
            legacy = request(codex,"GET","/v1/memories/"+legacy_matches[0]["id"])
            check("pre-upgrade project memory still inherits original Scope", legacy["read_agents"] is None)
        previous["persistence"]={"passed":True,"checks":checks,"check_count":len(checks)}
        report_path.write_text(json.dumps(previous,ensure_ascii=False,indent=2),encoding="utf-8")
        print(json.dumps(previous["persistence"],ensure_ascii=False,indent=2))
        return
    marker = "visibility-test-" + uuid.uuid4().hex
    public = owner.remember("shared",marker+" 默认继承",tags=["synthetic-test"],source="visibility-acceptance")
    check("legacy default still inherits Scope", request(claude,"GET","/v1/memories/"+public["id"])["read_agents"] is None)
    restricted = owner.remember("project:personal-ai-hub",marker+" 指定名单",tags=["synthetic-test"],source="visibility-acceptance",read_agents=["codex","claude"])
    for agent in (codex,claude): request(agent,"GET","/v1/memories/"+restricted["id"])
    request(reviewer,"GET","/v1/memories/"+restricted["id"],expected=404)
    check("excluded agent search hides record", restricted["id"] not in {m["id"] for m in reviewer.search(marker)})
    listing=request(reviewer,"POST","/v1/memories/list",{"query":marker,"status":"all"})
    check("excluded agent list total hides record", listing["total"]==1 and {m["id"] for m in listing["items"]}=={public["id"]})
    context=request(reviewer,"POST","/v1/context",{"project_id":"personal-ai-hub","query":marker,"max_chars":20000})
    check("context excludes restricted decision and content", restricted["id"] not in context["memory_ids"] and "指定名单" not in context["text"])
    export=request(reviewer,"GET","/v1/projects/personal-ai-hub/bundle")
    check("bundle hides restricted records", restricted["id"] not in {m["id"] for m in export["memories"]})
    request(codex,"POST","/v1/memories/"+restricted["id"]+"/visibility",{"read_agents":None},expected=403)
    request(claude,"GET","/v1/memories/"+restricted["id"]+"/visibility",expected=403)
    request(codex,"POST","/v1/memories",{"scope":"shared","content":marker,"read_agents":["codex"]},expected=403)
    corrected=request(codex,"POST","/v1/memories/"+restricted["id"]+"/correct",{"content":marker+" 更正保留名单"},expected=201)
    check("ordinary Agent correction preserves list", corrected["read_agents"]==["claude","codex"])
    policy=request(owner,"GET","/v1/memories/"+corrected["id"]+"/visibility")
    result=request(owner,"POST","/v1/memories/"+corrected["id"]+"/visibility",{"read_agents":["codex"],"expected_revision":policy["revision"]})
    check("visibility applies across entire history", result["updated_versions"]==2)
    for record in (restricted,corrected):request(claude,"GET","/v1/memories/"+record["id"],expected=404)
    request(owner,"POST","/v1/memories/"+corrected["id"]+"/visibility",{"read_agents":["claude"],"expected_revision":policy["revision"]},expected=409)
    request(claude,"POST","/v1/memories/"+corrected["id"]+"/correct",{"content":marker+" denied"},expected=404)
    request(claude,"POST","/v1/memories/"+corrected["id"]+"/archive",{},expected=404)
    request(owner,"POST","/v1/memories/"+corrected["id"]+"/archive",{})
    request(claude,"POST","/v1/memories/"+corrected["id"]+"/restore",{},expected=404)
    request(owner,"POST","/v1/memories/"+corrected["id"]+"/restore",{})
    check("restore preserves exact list", request(codex,"GET","/v1/memories/"+corrected["id"])["read_agents"]==["codex"])
    request(owner,"POST","/v1/memories/"+corrected["id"]+"/visibility",{"read_agents":[]})
    request(codex,"GET","/v1/memories/"+corrected["id"],expected=404)
    check("owner-only remains manageable", request(owner,"GET","/v1/memories/"+corrected["id"])["read_agents"]==[])
    request(owner,"POST","/v1/memories/"+corrected["id"]+"/visibility",{"read_agents":None})
    request(reviewer,"GET","/v1/memories/"+corrected["id"])
    request(reviewer,"POST","/v1/memories/"+corrected["id"]+"/correct",{"content":marker},expected=403)
    private=owner.remember("agent:codex",marker+" 私有边界",tags=["synthetic-test"],source="visibility-acceptance")
    eligible=request(owner,"GET","/v1/memories/"+private["id"]+"/visibility")
    check("private scope only offers its Agent", {a["id"] for a in eligible["eligible_agents"]}=={"codex"})
    request(owner,"POST","/v1/memories/"+private["id"]+"/visibility",{"read_agents":["claude"]},expected=400)
    isolated=owner.remember("project:isolation-lab",marker+" 项目边界",tags=["synthetic-test"],source="visibility-acceptance")
    request(owner,"POST","/v1/memories/"+isolated["id"]+"/visibility",{"read_agents":["claude"]},expected=400)
    request(owner,"POST","/v1/memories/"+public["id"]+"/visibility",{"read_agents":["unknown-agent"]},expected=400)
    request(owner,"POST","/v1/memories/"+public["id"]+"/visibility",{"read_agents":"codex"},expected=400)
    for category in ("shared","agent","project"):
        listed=request(owner,"POST","/v1/memories/list",{"query":marker,"scope_type":category,"status":"all"})
        check("navigation category "+category, all(m["scope"]=="shared" if category=="shared" else m["scope"].startswith(category+":") for m in listed["items"]))
    request(owner,"POST","/v1/memories/list",{"scope_type":"invalid"},expected=400)
    # Hidden records must not consume search LIMIT slots before policy filtering.
    public_limit=owner.remember("shared",marker+" limit",tags=["synthetic-test"],source="visibility-acceptance")
    for i in range(3):owner.remember("shared",marker+f" limit hidden {i}",read_agents=["codex"],tags=["synthetic-test"],source="visibility-acceptance")
    check("search limit applies after visibility", claude.search(marker+" limit",["shared"],limit=1)[0]["id"]==public_limit["id"])
    # UI demonstration: a harmless new two-Agent shared record, left for inspection.
    example=owner.remember("shared","权限验收示例：这是一条仅 Codex 与 Claude 可见的合成记忆，不是用户事实。",read_agents=["codex","claude"],tags=["synthetic-test"],source="visibility-acceptance")
    result={"passed":True,"check_count":len(checks),"checks":checks,"marker":marker,
            "ui_example_id":example["id"],"readback_id":public_limit["id"],"test_data":"Only new synthetic records; pre-existing memories and permissions unchanged"}
    report_path.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")
    print(json.dumps(result,ensure_ascii=False,indent=2))


if __name__=="__main__":main()
