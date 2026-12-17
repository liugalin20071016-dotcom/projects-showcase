"""Consistent online SQLite snapshots and opt-in Mem0 indexing of canonical records."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import sqlite3
import zipfile


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["backup", "reindex-mem0"])
    parser.add_argument("--root", required=True)
    args = parser.parse_args()
    root = Path(args.root).resolve()
    if args.command == "reindex-mem0":
        from .core import Hub
        from .memory import Mem0Adapter
        hub = Hub(root)
        engine = hub.memory if isinstance(hub.memory, Mem0Adapter) else Mem0Adapter(hub)
        with hub.db() as db:
            records = [hub.decode(r) for r in db.execute("SELECT * FROM memories WHERE status='active'")]
        for record in records:
            engine.remember(record)
        print(json.dumps({"indexed": len(records), "note": "Maintenance only; run while server is stopped. Do not repeatedly reindex into the same collection."}))
        return
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    directory = root / "backups" / stamp
    directory.mkdir(parents=True)
    source = sqlite3.connect(f"file:{(root / 'data/hub.sqlite3').as_posix()}?mode=ro", uri=True)
    destination = sqlite3.connect(directory / "hub.sqlite3")
    try:
        source.backup(destination)
        integrity = destination.execute("PRAGMA integrity_check").fetchone()[0]
        database_schema = destination.execute("SELECT max(version) FROM schema_versions").fetchone()[0]
        if integrity != "ok":
            raise RuntimeError("Backup integrity failed")
    finally:
        source.close()
        destination.close()
    with zipfile.ZipFile(directory / "workspaces.zip", "w", zipfile.ZIP_DEFLATED) as archive:
        for path in (root / "workspaces").rglob("*"):
            if path.is_file() and not path.is_symlink() and path.resolve().is_relative_to((root / "workspaces").resolve()):
                archive.write(path, path.relative_to(root))
    manifest = {"schema_version": database_schema, "backup_format_version": 1, "database_integrity": integrity,
        "sqlite_consistent": True, "workspace_snapshot": "best-effort; pause writers for coordinated snapshot",
        "secrets_policy": "Environment files and external stores excluded; workspace content copied as-is",
        "memory_backend_backup": "canonical SQLite only; rebuild optional Mem0 index"}
    (directory / "manifest.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    print(json.dumps({"backup": str(directory), "integrity": integrity}))


if __name__ == "__main__":
    main()
