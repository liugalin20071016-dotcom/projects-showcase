"""Replaceable memory engine. SQLite remains the canonical policy/state store."""
import json
import os
from pathlib import Path
from typing import Protocol


class MemoryAdapter(Protocol):
    name: str
    def remember(self, record: dict) -> None: ...
    def search(self, query: str, scopes: list[str], limit: int, kind: str | None, principal: dict | None = None) -> list[str]: ...


class SQLiteKeywordAdapter:
    name = "sqlite-keyword"

    def __init__(self, hub):
        self.hub = hub

    def remember(self, record):
        # Canonical publication is committed by Hub after adapter acceptance.
        pass

    def search(self, query, scopes, limit, kind=None, principal=None):
        marks = ",".join("?" for _ in scopes)
        sql = f"SELECT id FROM memories WHERE status='active' AND scope IN ({marks})"
        args = list(scopes)
        if principal is not None:
            visibility, extra = self.hub.visibility_sql(principal)
            sql += " AND " + visibility
            args.extend(extra)
        # Literal Unicode substrings, AND between whitespace-separated words.
        # instr has no SQL wildcard semantics: %, _, quotes stay literal.
        for word in query.lower().split():
            sql += " AND instr(lower(content || ' ' || tags), ?) > 0"
            args.append(word)
        if kind:
            sql += " AND kind=?"
            args.append(kind)
        sql += " ORDER BY created_at DESC,id LIMIT ?"
        args.append(limit)
        with self.hub.db() as db:
            return [r["id"] for r in db.execute(sql, args)]


class Mem0Adapter:
    """Optional OSS bridge, explicit configuration only; unverified in this machine.

    Explicit records use infer=False. Automatic extraction is a later ingestion
    workflow; arbitrary model-generated facts are not silently published here.
    """
    name = "mem0"

    def __init__(self, hub):
        from mem0 import Memory
        config_file = Path(os.environ["HUB_MEM0_CONFIG"])
        if not config_file.is_absolute():
            config_file = hub.root / config_file
        config = json.loads(config_file.read_text(encoding="utf-8"))
        self.engine = Memory.from_config(config)
        self.hub = hub

    def remember(self, record):
        self.engine.add(record["content"], user_id="local-owner", infer=False,
            metadata={"hub_id": record["id"], "scope": record["scope"], "kind": record["kind"]})

    def search(self, query, scopes, limit, kind=None, principal=None):
        if not query:
            return SQLiteKeywordAdapter(self.hub).search("", scopes, limit, kind, principal=principal)
        results = []
        for scope in scopes:
            filters = {"scope": scope}
            if kind:
                filters["kind"] = kind
            response = self.engine.search(query, user_id="local-owner", filters=filters, limit=limit)
            for item in response.get("results", []):
                hub_id = item.get("metadata", {}).get("hub_id")
                if hub_id:
                    results.append((float(item.get("score", 0)), hub_id))
        return list(dict.fromkeys(i for _, i in sorted(results, reverse=True)))[:limit]


def make_adapter(hub):
    backend = os.environ.get("HUB_MEMORY_BACKEND", "sqlite-keyword")
    if backend == "sqlite-keyword":
        return SQLiteKeywordAdapter(hub)
    if backend == "mem0":
        return Mem0Adapter(hub)
    raise RuntimeError("Unknown memory backend; no automatic cloud fallback")
