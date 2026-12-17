"""Isolated v1 migration and canonical visibility boundary tests (no listener)."""
import json
import os
from pathlib import Path
import shutil
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

from hub.core import Hub, APIError

ROOT = Path(__file__).resolve().parents[1]


class VisibilityModelTests(unittest.TestCase):
    def test_legacy_migration_and_all_access_paths(self):
        with tempfile.TemporaryDirectory(prefix="hub-visibility-model-", dir=ROOT / "tests") as temporary:
            root = Path(temporary).resolve()
            assert root.is_relative_to((ROOT / "tests").resolve())
            shutil.copytree(ROOT / "config", root / "config")
            (root / "data").mkdir()
            # Exact legacy table, with a synthetic pre-upgrade record.
            with sqlite3.connect(root / "data/hub.sqlite3") as db:
                db.executescript("""CREATE TABLE schema_versions(version INTEGER PRIMARY KEY);
                    INSERT INTO schema_versions VALUES(1);
                    CREATE TABLE memories(id TEXT PRIMARY KEY,scope TEXT NOT NULL,content TEXT NOT NULL,
                        kind TEXT NOT NULL,tags TEXT NOT NULL,metadata TEXT NOT NULL,source TEXT NOT NULL,
                        created_by TEXT NOT NULL,created_at TEXT NOT NULL,status TEXT NOT NULL DEFAULT 'active',
                        supersedes TEXT REFERENCES memories(id));
                    INSERT INTO memories VALUES('legacy-synthetic','shared','legacy synthetic test','note',
                        '["synthetic-test"]','{}','migration-test','codex','2026-10-07','active',NULL);""")
            db.close()
            with patch.dict(os.environ, {"HUB_AUTH_MODE":"demo", "HUB_MEMORY_BACKEND":"sqlite-keyword"}):
                hub = Hub(root)
            principals = {a["id"]: a for a in hub.config["agents"]}
            a, b, owner = principals["codex"], principals["claude"], principals["owner"]
            with hub.db() as db:
                self.assertEqual(db.execute("SELECT max(version) FROM schema_versions").fetchone()[0], 2)
            self.assertIsNone(hub.get_memory(b, "legacy-synthetic")["read_agents"])
            original = hub.remember(owner, {"scope":"project:personal-ai-hub", "content":"visibility model", "read_agents":["codex"]})
            self.assertEqual(hub.get_memory(a, original["id"])["read_agents"], ["codex"])
            with self.assertRaises(APIError) as hidden:
                hub.get_memory(b, original["id"])
            self.assertEqual(hidden.exception.status, 404)
            self.assertEqual(hub.search(b, {"query":"visibility model"}), [])
            self.assertEqual(hub.list_memories(b, {"query":"visibility model", "status":"all"})["total"], 0)
            self.assertNotIn(original["id"], {m["id"] for m in hub.bundle(b,"personal-ai-hub")["memories"]})
            corrected = hub.remember(a, {"scope":original["scope"],"content":"visibility model corrected"}, supersedes=original["id"])
            self.assertEqual(corrected["read_agents"], ["codex"])
            result = hub.visibility(owner, corrected["id"], {"read_agents":[]})
            self.assertEqual(result["updated_versions"], 2)
            for record in (original, corrected):
                with self.assertRaises(APIError):
                    hub.get_memory(a,record["id"])
                self.assertEqual(hub.get_memory(owner,record["id"])["read_agents"], [])
            with patch.dict(os.environ, {"HUB_AUTH_MODE":"demo", "HUB_MEMORY_BACKEND":"sqlite-keyword"}):
                restarted = Hub(root)
            self.assertEqual(restarted.get_memory(owner,corrected["id"])["read_agents"], [])
            self.assertIsNone(restarted.get_memory(b,"legacy-synthetic")["read_agents"])


if __name__ == "__main__":
    unittest.main()
