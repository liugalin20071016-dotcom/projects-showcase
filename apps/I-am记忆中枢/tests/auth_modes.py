"""Strict-mode integration in an isolated temporary instance.

Test credentials are generated in memory, inherited only by the temporary child
process and never printed or written to disk. Existing Hub data is not touched.
"""
import json
import os
from pathlib import Path
import secrets
import shutil
import socket
import subprocess
import sys
import tempfile
import time

from hub.client import HubClient

ROOT = Path(__file__).resolve().parents[1]


def main():
    checks = []
    with tempfile.TemporaryDirectory(prefix="personal-ai-hub-auth-") as temporary:
        root = Path(temporary)
        for name in ("config", "docs"):
            shutil.copytree(ROOT / name, root / name)
        with socket.socket() as bound:
            bound.bind(("127.0.0.1", 0))
            port = bound.getsockname()[1]
        base_url = f"http://127.0.0.1:{port}"
        environment = {k: v for k, v in os.environ.items() if not k.startswith("HUB_")}
        environment.update(HUB_AUTH_MODE="env", HUB_PORT=str(port), HUB_BIND="127.0.0.1", PYTHONUTF8="1")
        command = [sys.executable, "-B", "-m", "hub.server", "--root", str(root)]
        # Missing credentials and sample placeholders must not open a listener.
        for mode in ("missing", "placeholder"):
            rejected_env = dict(environment)
            if mode == "placeholder":
                for agent in ("CODEX", "CLAUDE", "REVIEWER", "OWNER"):
                    rejected_env["HUB_TOKEN_" + agent] = "replace-with-runtime-secret-placeholder"
            completed = subprocess.run(command, cwd=ROOT, env=rejected_env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10)
            assert completed.returncode != 0, mode + " should fail closed"
            checks.append(mode + " credentials rejected before startup")
        tokens = {agent: secrets.token_urlsafe(36) for agent in ("CODEX", "CLAUDE", "REVIEWER", "OWNER")}
        environment.update({"HUB_TOKEN_" + k: v for k, v in tokens.items()})
        process = subprocess.Popen(command, cwd=ROOT, env=environment, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            client = HubClient(tokens["CODEX"], base_url)
            for _ in range(50):
                if process.poll() is not None:
                    raise AssertionError("temporary strict-auth service exited")
                try:
                    status, health = client.request("GET", "/health")
                    if status == 200:
                        break
                except OSError:
                    pass
                time.sleep(0.1)
            else:
                raise AssertionError("temporary service not healthy")
            assert health["auth_mode"] == "env"
            checks.append("env authentication starts with runtime-only credentials")
            status, identity = client.request("GET", "/v1/identity")
            assert status == 200 and identity["agent_id"] == "codex"
            checks.append("runtime credential maps to the correct identity")
            status, _ = HubClient("placeholder-demo-codex", base_url).request("GET", "/v1/identity")
            assert status == 401
            checks.append("public demo token rejected in env mode")
            private = client.remember("agent:codex", "temporary strict-mode isolation test")
            other = HubClient(tokens["CLAUDE"], base_url)
            status, _ = other.request("GET", "/v1/memories/" + private["id"])
            assert status == 404
            checks.append("agent-private isolation enforced with runtime credentials")
            status, _ = HubClient(tokens["REVIEWER"], base_url).request("POST", "/v1/memories", {"scope": "shared", "content": "temporary"})
            assert status == 403
            checks.append("reader cannot write shared memory in env mode")
        finally:
            process.terminate()
            process.wait(timeout=10)
        # All files inside this randomly generated test fixture belong to this
        # test; TemporaryDirectory removes only that exact fixture on exit.
    result = {"passed": True, "checks": checks, "count": len(checks), "credentials_persisted": False}
    (ROOT / "logs/auth-modes.json").write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
