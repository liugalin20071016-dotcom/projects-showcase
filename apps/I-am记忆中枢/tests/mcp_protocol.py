"""Read-only stdio protocol and relevant project-context verification."""
import json
from pathlib import Path
import subprocess
import sys


def main():
    root = Path(__file__).resolve().parents[1]
    messages = [
        {"jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {"protocolVersion": "2025-03-26"}},
        [{"jsonrpc": "2.0", "id": 2, "method": "tools/call", "params": {"name": "project_list", "arguments": {}}},
         {"jsonrpc": "2.0", "method": "notifications/initialized"},
         {"jsonrpc": "2.0", "id": 3, "method": "tools/call", "params": {"name": "memory_search", "arguments": {"query": "Codex", "scopes": ["project:personal-ai-hub"]}}}],
        [],
        {"jsonrpc": "2.0", "id": 4, "method": "missing"},
        {"jsonrpc": "2.0", "id": 5, "method": "tools/list", "params": []},
        [{"jsonrpc": "2.0", "method": "notifications/initialized"}]
    ]
    completed = subprocess.run([sys.executable, "-B", str(root / "hub/mcp_server.py"), "--root", str(root)],
        input="".join(json.dumps(m) + "\n" for m in messages) + "invalid-json\n",
        text=True, encoding="utf-8", capture_output=True, timeout=20)
    assert completed.returncode == 0
    results = [json.loads(line) for line in completed.stdout.splitlines()]
    assert len(results) == 6
    assert results[0]["result"]["protocolVersion"] == "2025-03-26"
    assert len(results[1]) == 2
    projects, memories = [json.loads(r["result"]["content"][0]["text"]) for r in results[1]]
    assert "personal-ai-hub" in {p["id"] for p in projects["items"]}
    assert isinstance(memories["items"], list)
    assert [r["error"]["code"] for r in results[2:]] == [-32600, -32601, -32602, -32700]
    print(json.dumps({"passed": True, "checks": 8, "read_only": True,
        "project_context_available": True, "project_memory_matches": len(memories["items"])}))


if __name__ == "__main__":
    main()
