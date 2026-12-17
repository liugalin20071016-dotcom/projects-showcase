"""Isolated membership policy tests; no real database, credentials or listener."""
import json
import os
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest.mock import patch

from hub.core import APIError, Hub

ROOT = Path(__file__).resolve().parents[1]
PROJECT = "personal-ai-hub"


class ProjectMemberTests(unittest.TestCase):
    def setUp(self):
        self.fixture = tempfile.TemporaryDirectory(prefix="members-model-", dir=ROOT / "tests")
        self.addCleanup(self.fixture.cleanup)
        root = Path(self.fixture.name).resolve()
        self.assertTrue(root.is_relative_to((ROOT / "tests").resolve()))
        shutil.copytree(ROOT / "config", root / "config")
        config_path = root / "config/hub.json"
        config = json.loads(config_path.read_text(encoding="utf-8"))
        config["projects"][0]["members"].pop("zcode", None)
        config_path.write_text(json.dumps(config), encoding="utf-8")
        with patch.dict(os.environ, {"HUB_AUTH_MODE": "demo", "HUB_MEMORY_BACKEND": "sqlite-keyword"}):
            self.hub = Hub(root)
        self.root = root
        self.agents = {a["id"]: a for a in config["agents"]}
        self.owner = self.agents["owner"]

    def grant(self, role="writer", **extra):
        return self.hub.project_members(self.owner, PROJECT, {"agent_id": "zcode", "role": role, **extra})

    def denied(self, status, fn):
        with self.assertRaises(APIError) as error:
            fn()
        self.assertEqual(error.exception.status, status)

    def test_owner_read_and_preserve_other_members(self):
        before = self.hub.project_members(self.owner, PROJECT)
        self.assertNotIn("owner", before["eligible_agents"])
        self.assertNotIn("zcode", before["members"])
        after = self.grant(expected_role=None)
        self.assertTrue(after["changed"])
        self.assertIsNone(after["previous_role"])
        self.assertEqual({k: v for k, v in after["members"].items() if k != "zcode"}, before["members"])

    def test_all_nonowners_denied_even_codex_manage_projects(self):
        for agent_id in ("codex", "claude", "zcode", "reviewer"):
            with self.subTest(agent=agent_id):
                principal = self.agents[agent_id]
                self.denied(403, lambda: self.hub.project_members(principal, PROJECT))
                self.denied(403, lambda: self.hub.project_members(principal, PROJECT, {"agent_id": "zcode", "role": "writer"}))

    def test_reader_and_writer_scopes_immediate(self):
        zcode = self.agents["zcode"]
        self.grant("reader")
        self.assertIn("project:" + PROJECT, self.hub.scopes(zcode))
        self.assertNotIn("project:" + PROJECT, self.hub.scopes(zcode, True))
        self.grant("writer", expected_role="reader")
        self.assertIn("project:" + PROJECT, self.hub.scopes(zcode, True))
        self.assertNotIn("project:isolation-lab", self.hub.scopes(zcode))
        self.assertNotIn("agent:codex", self.hub.scopes(zcode))

    def test_unknown_owner_and_bad_types_rejected(self):
        for agent_id in ("owner", "unknown", [], 42):
            self.denied(400, lambda: self.hub.project_members(self.owner, PROJECT, {"agent_id": agent_id, "role": "writer"}))
        for role in ("owner", [], {}, False):
            self.denied(400, lambda: self.grant(role))
        self.denied(400, lambda: self.grant(expected_role="owner"))

    def test_unknown_missing_fields(self):
        for body in ({}, {"agent_id": "zcode"}, {"role": "writer"}, {"agent_id": "zcode", "role": "writer", "owner": True}):
            self.denied(400, lambda: self.hub.project_members(self.owner, PROJECT, body))

    def test_project_ids_and_missing_project(self):
        self.denied(400, lambda: self.hub.project_members(self.owner, "../../etc"))
        self.denied(404, lambda: self.hub.project_members(self.owner, "missing-project"))
        self.denied(404, lambda: self.hub.project_members(self.owner, "missing-project", {"agent_id": "zcode", "role": "writer"}))

    def test_stale_expected_role_does_not_change_member(self):
        self.grant()
        self.denied(409, lambda: self.grant("reader", expected_role=None))
        self.assertEqual(self.hub.project_members(self.owner, PROJECT)["members"]["zcode"], "writer")

    def test_idempotence_and_audit(self):
        self.grant(expected_role=None)
        self.assertFalse(self.grant(expected_role="writer")["changed"])
        with self.hub.db() as db:
            self.assertEqual(db.execute("SELECT count(*) FROM project_members WHERE project_id=? AND agent_id='zcode'", (PROJECT,)).fetchone()[0], 1)
            self.assertEqual(db.execute("SELECT count(*) FROM audit_events WHERE action='project.member.set'").fetchone()[0], 2)

    def test_revoke_keeps_data_and_visibility(self):
        record = self.hub.remember(self.owner, {"scope": "project:" + PROJECT, "content": "synthetic membership boundary", "read_agents": ["codex"]})
        self.grant()
        self.denied(404, lambda: self.hub.get_memory(self.agents["zcode"], record["id"]))
        self.grant(None, expected_role="writer")
        self.assertNotIn("project:" + PROJECT, self.hub.scopes(self.agents["zcode"]))
        self.assertEqual(self.hub.get_memory(self.owner, record["id"])["read_agents"], ["codex"])

    def test_grant_persists_across_hub_reload(self):
        self.grant(expected_role=None)
        with patch.dict(os.environ, {"HUB_AUTH_MODE": "demo", "HUB_MEMORY_BACKEND": "sqlite-keyword"}):
            restarted = Hub(self.root)
        self.assertIn("project:" + PROJECT, restarted.scopes(self.agents["zcode"], True))
        self.assertEqual(restarted.projects(self.agents["zcode"])[0]["role"], "writer")


if __name__ == "__main__":
    unittest.main()
