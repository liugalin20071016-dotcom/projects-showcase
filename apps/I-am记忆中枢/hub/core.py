"""Canonical repository, identities and scope policy. No third-party dependencies."""
import contextlib
import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import sqlite3
import uuid
from datetime import datetime, timezone


def now():
    return datetime.now(timezone.utc).isoformat()


class APIError(Exception):
    def __init__(self, status, message):
        self.status, self.message = status, message


def fields(body, allowed, required=()):
    if not isinstance(body, dict) or set(body) - set(allowed):
        raise APIError(400, "Unknown fields or invalid JSON object")
    if any(k not in body for k in required):
        raise APIError(400, "Missing required fields")


def text(value, name, maximum=16000):
    if not isinstance(value, str) or not value.strip() or len(value) > maximum:
        raise APIError(400, f"Invalid {name}")
    return value.strip()


def slug(value):
    if not isinstance(value, str) or not re.fullmatch(r"[a-z][a-z0-9-]{0,63}", value):
        raise APIError(400, "ID must be a lowercase slug")
    return value


class Hub:
    def __init__(self, root):
        self.root = Path(root).resolve()
        self.config = json.loads((self.root / "config/hub.json").read_text(encoding="utf-8"))
        from .local_auth import inject
        self.local_credentials = inject(self.root)
        self.auth_mode = os.environ.get("HUB_AUTH_MODE", "demo")
        if self.auth_mode not in ("demo", "env"):
            raise RuntimeError("HUB_AUTH_MODE must be demo or env")
        self.tokens = {}
        for principal in self.config["agents"]:
            token = (principal["demo_token"] if self.auth_mode == "demo"
                     else os.environ.get(principal["token_env"], ""))
            if not token or (self.auth_mode == "env" and
                             (len(token) < 32 or "placeholder" in token.lower() or token.startswith("op://"))):
                raise RuntimeError(f"Set a runtime token in {principal['token_env']} (32+ characters)")
            digest = hashlib.sha256(token.encode()).digest()
            if digest in self.tokens:
                raise RuntimeError("Agent tokens must be distinct")
            self.tokens[digest] = principal
        self.data = self.root / "data"
        self.data.mkdir(parents=True, exist_ok=True)
        self.db_path = self.data / "hub.sqlite3"
        self.workspace_root = self.root / "workspaces"
        self.workspace_root.mkdir(exist_ok=True)
        self.instance_id = str(uuid.uuid4())
        self.initialize()
        from .memory import make_adapter
        self.memory = make_adapter(self)

    @contextlib.contextmanager
    def db(self):
        conn = sqlite3.connect(self.db_path, timeout=10)
        conn.row_factory = sqlite3.Row
        conn.execute("PRAGMA foreign_keys=ON")
        conn.execute("PRAGMA busy_timeout=10000")
        try:
            with conn:
                yield conn
        finally:
            conn.close()

    def initialize(self):
        with self.db() as db:
            db.execute("PRAGMA journal_mode=WAL")
            db.executescript("""
                CREATE TABLE IF NOT EXISTS schema_versions(version INTEGER PRIMARY KEY);
                INSERT OR IGNORE INTO schema_versions VALUES(1);
                CREATE TABLE IF NOT EXISTS projects(
                    id TEXT PRIMARY KEY, name TEXT NOT NULL, summary TEXT NOT NULL,
                    workspace TEXT NOT NULL, created_by TEXT NOT NULL, created_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS project_members(
                    project_id TEXT REFERENCES projects(id), agent_id TEXT NOT NULL,
                    role TEXT NOT NULL CHECK(role IN ('reader','writer')),
                    PRIMARY KEY(project_id,agent_id));
                CREATE TABLE IF NOT EXISTS memories(
                    id TEXT PRIMARY KEY, scope TEXT NOT NULL, content TEXT NOT NULL,
                    kind TEXT NOT NULL, tags TEXT NOT NULL, metadata TEXT NOT NULL,
                    source TEXT NOT NULL, created_by TEXT NOT NULL, created_at TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'active', supersedes TEXT REFERENCES memories(id),
                    read_agents TEXT);
                CREATE INDEX IF NOT EXISTS memories_scope_status ON memories(scope,status);
                CREATE TABLE IF NOT EXISTS resources(
                    id TEXT PRIMARY KEY, project_id TEXT REFERENCES projects(id),
                    kind TEXT NOT NULL, name TEXT NOT NULL, uri TEXT NOT NULL,
                    created_by TEXT NOT NULL, created_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS audit_events(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, agent_id TEXT NOT NULL,
                    action TEXT NOT NULL, target TEXT NOT NULL, outcome TEXT NOT NULL,
                    created_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS tasks(
                    id TEXT PRIMARY KEY, project_id TEXT REFERENCES projects(id),
                    created_by TEXT, assigned_to TEXT, parent_task_id TEXT,
                    status TEXT DEFAULT 'pending', payload_json TEXT, created_at TEXT);
                CREATE TABLE IF NOT EXISTS task_events(
                    id TEXT PRIMARY KEY, task_id TEXT REFERENCES tasks(id),
                    event_type TEXT, actor TEXT, payload_json TEXT, created_at TEXT);
                CREATE TABLE IF NOT EXISTS credential_refs(
                    id TEXT PRIMARY KEY, project_id TEXT REFERENCES projects(id),
                    provider TEXT, reference TEXT, purpose TEXT);
            """)
            # Additive migration: NULL preserves every existing Scope permission.
            columns = {r['name'] for r in db.execute("PRAGMA table_info(memories)")}
            if "read_agents" not in columns:
                db.execute("ALTER TABLE memories ADD COLUMN read_agents TEXT")
            db.execute("INSERT OR IGNORE INTO schema_versions VALUES(2)")
            for project in self.config["projects"]:
                created = db.execute("INSERT OR IGNORE INTO projects VALUES(?,?,?,?,?,?)",
                    (project["id"], project["name"], project["summary"],
                     f"workspaces/{project['id']}", "bootstrap", now())).rowcount
                if created:
                    for agent, role in project["members"].items():
                        db.execute("INSERT INTO project_members VALUES(?,?,?)", (project["id"], agent, role))
        # Existing workspace files are preserved; these are human-readable seed summaries.
        with self.db() as db:
            projects = list(db.execute("SELECT * FROM projects"))
        for p in projects:
            self.seed_workspace(dict(p))

    def seed_workspace(self, project):
        directory = self.workspace_root / slug(project["id"])
        directory.mkdir(exist_ok=True)
        bundle = directory / ".personal-ai"
        bundle.mkdir(exist_ok=True)
        for name in ("docs", "src", "artifacts"):
            (directory / name).mkdir(exist_ok=True)
        files = {
            "manifest.json": json.dumps({"schema_version": 1, "project_id": project["id"],
                "name": project["name"], "scope": f"project:{project['id']}",
                "canonical_state": "Hub API / data/hub.sqlite3"}, ensure_ascii=False, indent=2),
            "context.md": f"# {project['name']}\n\n{project['summary']}\n\n此文件是摘要；实时状态以 Hub API 为准。\n",
            "decisions.jsonl": "", "tasks.jsonl": "", "memory_refs.json": "[]\n"}
        for name, content in files.items():
            target = bundle / name
            if not target.exists():
                target.write_text(content, encoding="utf-8")

    def authenticate(self, authorization):
        if not authorization or not authorization.startswith("Bearer "):
            raise APIError(401, "Bearer authentication required")
        candidate = hashlib.sha256(authorization[7:].encode()).digest()
        for digest, principal in self.tokens.items():
            if hmac.compare_digest(candidate, digest):
                return principal
        raise APIError(401, "Invalid credential")

    def scopes(self, principal, write=False):
        if principal.get("owner"):
            with self.db() as db:
                projects = [f"project:{r['id']}" for r in db.execute("SELECT id FROM projects")]
            return sorted(["shared", *[f"agent:{a['id']}" for a in self.config["agents"]], *projects])
        scopes = [f"agent:{principal['id']}"]
        if principal["shared"] == "writer" or not write and principal["shared"] == "reader":
            scopes.append("shared")
        with self.db() as db:
            rows = db.execute("SELECT project_id,role FROM project_members WHERE agent_id=?", (principal["id"],))
            scopes.extend(f"project:{r['project_id']}" for r in rows if not write or r["role"] == "writer")
        return sorted(scopes)

    def authorize(self, principal, scope, write=False):
        if scope not in self.scopes(principal, write):
            self.audit(principal, "scope.write" if write else "scope.read", str(scope), "denied")
            raise APIError(403, "Scope access denied")

    @staticmethod
    def visibility_sql(principal):
        if principal.get("owner"):
            return "1", []
        return "(read_agents IS NULL OR EXISTS (SELECT 1 FROM json_each(read_agents) WHERE value=?))", [principal["id"]]

    @staticmethod
    def visible(principal, memory):
        return principal.get("owner", False) or memory["read_agents"] is None or principal["id"] in memory["read_agents"]

    def eligible_agents(self, scope):
        return [{"id": a["id"], "can_write": scope in self.scopes(a, True)}
                for a in self.config["agents"] if not a.get("owner") and scope in self.scopes(a)]

    def validate_read_agents(self, value, scope):
        if value is None:
            return None
        eligible = {a["id"] for a in self.eligible_agents(scope)}
        if (not isinstance(value, list) or len(value) > 100 or
            any(not isinstance(a, str) or a not in eligible for a in value)):
            raise APIError(400, "Visible Agents must already have access to this Scope")
        return sorted(set(value))

    @staticmethod
    def visibility_revision(read_agents):
        return hashlib.sha256(json.dumps(read_agents, sort_keys=True).encode()).hexdigest()

    def visibility(self, principal, memory_id, body=None):
        if not principal.get("owner"):
            raise APIError(403, "Only the owner can manage memory visibility")
        record = self.get_memory(principal, memory_id)
        if body is None:
            return {"id": memory_id, "read_agents": record["read_agents"],
                    "eligible_agents": self.eligible_agents(record["scope"]),
                    "revision": self.visibility_revision(record["read_agents"]), "owner_always_visible": True}
        fields(body, ("read_agents", "expected_revision"), ("read_agents",))
        selected = self.validate_read_agents(body["read_agents"], record["scope"])
        with self.db() as db:
            db.execute("BEGIN IMMEDIATE")
            current = self.decode(db.execute("SELECT * FROM memories WHERE id=?", (memory_id,)).fetchone())
            if "expected_revision" in body and body["expected_revision"] != self.visibility_revision(current["read_agents"]):
                raise APIError(409, "Visibility changed elsewhere; reopen the dialog")
            # Restrict the entire version family, not just the current text.
            root_id = db.execute("""WITH RECURSIVE ancestors(id,supersedes) AS (
                SELECT id,supersedes FROM memories WHERE id=? UNION ALL
                SELECT m.id,m.supersedes FROM memories m JOIN ancestors a ON m.id=a.supersedes)
                SELECT id FROM ancestors WHERE supersedes IS NULL""", (memory_id,)).fetchone()["id"]
            encoded = None if selected is None else json.dumps(selected)
            ids = [r["id"] for r in db.execute("""WITH RECURSIVE family(id) AS (
                SELECT ? UNION ALL SELECT m.id FROM memories m JOIN family f ON m.supersedes=f.id)
                SELECT id FROM family""", (root_id,))]
            db.executemany("UPDATE memories SET read_agents=? WHERE id=?", [(encoded, i) for i in ids])
            self.audit(principal, "memory.visibility", memory_id, db=db)
        return {"id": memory_id, "read_agents": selected, "updated_versions": len(ids),
                "revision": self.visibility_revision(selected)}

    def audit(self, principal, action, target, outcome="allowed", db=None):
        args = (principal["id"], action, target[:256], outcome, now())
        if db is not None:
            db.execute("INSERT INTO audit_events(agent_id,action,target,outcome,created_at) VALUES(?,?,?,?,?)", args)
        else:
            with self.db() as conn:
                conn.execute("INSERT INTO audit_events(agent_id,action,target,outcome,created_at) VALUES(?,?,?,?,?)", args)

    @staticmethod
    def decode(row):
        memory = dict(row)
        for key in ("tags", "metadata"):
            memory[key] = json.loads(memory[key])
        memory["read_agents"] = json.loads(memory["read_agents"]) if memory.get("read_agents") is not None else None
        return memory

    def get_memory(self, principal, memory_id):
        scopes = self.scopes(principal)
        marks = ",".join("?" for _ in scopes)
        visibility, extra = self.visibility_sql(principal)
        with self.db() as db:
            row = db.execute(f"SELECT * FROM memories WHERE id=? AND scope IN ({marks}) AND {visibility}",
                             [memory_id, *scopes, *extra]).fetchone()
        if not row:
            raise APIError(404, "Memory not found")
        return self.decode(row)

    def remember(self, principal, body, supersedes=None):
        fields(body, ("scope", "content", "kind", "tags", "metadata", "source", "read_agents"), ("scope", "content"))
        scope = text(body["scope"], "scope", 100)
        self.authorize(principal, scope, True)
        if "read_agents" in body and not principal.get("owner"):
            raise APIError(403, "Only the owner can set memory visibility")
        read_agents = self.validate_read_agents(body.get("read_agents"), scope)
        content = text(body["content"], "content")
        kind = body.get("kind", "note")
        if kind not in ("note", "fact", "preference", "lesson", "decision"):
            raise APIError(400, "Invalid memory kind")
        tags, metadata = body.get("tags", []), body.get("metadata", {})
        if (not isinstance(tags, list) or len(tags) > 20 or
            any(not isinstance(t, str) or len(t) > 64 for t in tags) or
            not isinstance(metadata, dict) or len(json.dumps(metadata)) > 8192):
            raise APIError(400, "Invalid tags or metadata")
        source = text(body.get("source", "manual"), "source", 1024)
        memory = dict(id=str(uuid.uuid4()), scope=scope, content=content, kind=kind,
            tags=tags, metadata=metadata, source=source, created_by=principal["id"],
            created_at=now(), status="active", supersedes=supersedes, read_agents=read_agents)
        # Optional engines must accept the record before canonical publication.
        self.memory.remember(memory)
        with self.db() as db:
            db.execute("BEGIN IMMEDIATE")
            if supersedes:
                row = db.execute("SELECT * FROM memories WHERE id=?", (supersedes,)).fetchone()
                prior = self.decode(row) if row else None
                if prior and (prior["scope"] != scope or not self.visible(principal, prior)):
                    raise APIError(404, "Memory not found")
                if not prior or prior["status"] != "active":
                    raise APIError(409, "Only active memories can be corrected")
                memory["read_agents"] = read_agents = prior["read_agents"]
                db.execute("UPDATE memories SET status='superseded' WHERE id=?", (supersedes,))
            db.execute("INSERT INTO memories(id,scope,content,kind,tags,metadata,source,created_by,created_at,status,supersedes,read_agents) VALUES(?,?,?,?,?,?,?,?,?,?,?,?)", (
                memory["id"], scope, content, kind, json.dumps(tags), json.dumps(metadata, ensure_ascii=False),
                source, principal["id"], memory["created_at"], "active", supersedes,
                None if read_agents is None else json.dumps(read_agents)))
            self.audit(principal, "memory.correct" if supersedes else "memory.remember", memory["id"], db=db)
        return memory

    def search(self, principal, body):
        fields(body, ("query", "scopes", "limit", "kind"))
        query = body.get("query", "")
        if not isinstance(query, str) or len(query) > 512:
            raise APIError(400, "Invalid query")
        limit = body.get("limit", 20)
        if type(limit) is not int or not 1 <= limit <= 100:
            raise APIError(400, "Limit must be 1..100")
        if body.get("kind") is not None and body["kind"] not in ("note", "fact", "preference", "lesson", "decision"):
            raise APIError(400, "Invalid memory kind")
        scopes = body.get("scopes", self.scopes(principal))
        if not isinstance(scopes, list) or not scopes or len(scopes) > 100 or any(not isinstance(s, str) for s in scopes):
            raise APIError(400, "Invalid scopes")
        for scope in scopes:
            self.authorize(principal, scope)
        scopes = sorted(set(scopes))
        ids = self.memory.search(query.strip(), scopes, limit, body.get("kind"), principal=principal)
        # Never trust engine-side metadata filters as the sole authorization boundary.
        marks = ",".join("?" for _ in scopes)
        with self.db() as db:
            rows = {r["id"]: self.decode(r) for r in db.execute(
                f"SELECT * FROM memories WHERE status='active' AND scope IN ({marks})", scopes)}
        self.audit(principal, "memory.search", ",".join(scopes))
        return [rows[i] for i in ids if i in rows and self.visible(principal, rows[i]) and
                (not body.get("kind") or rows[i]["kind"] == body["kind"])][:limit]

    def archive(self, principal, memory_id):
        record = self.get_memory(principal, memory_id)
        self.authorize(principal, record["scope"], True)
        with self.db() as db:
            db.execute("BEGIN IMMEDIATE")
            current = self.decode(db.execute("SELECT * FROM memories WHERE id=?", (memory_id,)).fetchone())
            if not self.visible(principal, current):
                raise APIError(404, "Memory not found")
            db.execute("UPDATE memories SET status='archived' WHERE id=?", (memory_id,))
            self.audit(principal, "memory.archive", memory_id, db=db)
        return {"id": memory_id, "status": "archived"}

    def restore(self, principal, memory_id):
        record = self.get_memory(principal, memory_id)
        self.authorize(principal, record["scope"], True)
        with self.db() as db:
            db.execute("BEGIN IMMEDIATE")
            current = self.decode(db.execute("SELECT * FROM memories WHERE id=?", (memory_id,)).fetchone())
            if not self.visible(principal, current):
                raise APIError(404, "Memory not found")
            if current["status"] != "archived":
                raise APIError(409, "Only recycled memories can be restored")
            newer = db.execute("""WITH RECURSIVE newer(id) AS (
                SELECT id FROM memories WHERE supersedes=? UNION ALL
                SELECT m.id FROM memories m JOIN newer n ON m.supersedes=n.id)
                SELECT 1 FROM memories WHERE id IN (SELECT id FROM newer) AND status='active' LIMIT 1""", (memory_id,)).fetchone()
            if newer:
                raise APIError(409, "A newer active correction exists; restore that version instead")
            db.execute("UPDATE memories SET status='active' WHERE id=?", (memory_id,))
            self.audit(principal, "memory.restore", memory_id, db=db)
        return {"id": memory_id, "status": "active"}

    def list_memories(self, principal, body):
        fields(body, ("query", "scope", "scope_type", "status", "offset", "limit"))
        scope = body.get("scope")
        scopes = self.scopes(principal)
        if scope:
            self.authorize(principal, scope)
            scopes = [scope]
        scope_type = body.get("scope_type")
        if scope_type is not None:
            if scope_type not in ("shared", "agent", "project"):
                raise APIError(400, "Invalid scope_type")
            scopes = [s for s in scopes if s == "shared"] if scope_type == "shared" else [s for s in scopes if s.startswith(scope_type + ":")]
        status = body.get("status", "active")
        if status not in ("active", "archived", "superseded", "all"):
            raise APIError(400, "Invalid status")
        query = body.get("query", "")
        offset, limit = body.get("offset", 0), body.get("limit", 50)
        if (not isinstance(query, str) or len(query) > 512 or type(offset) is not int or offset < 0 or
            type(limit) is not int or not 1 <= limit <= 100):
            raise APIError(400, "Invalid pagination/query")
        if not scopes:
            return {"items": [], "total": 0, "offset": offset, "limit": limit}
        visibility, extra = self.visibility_sql(principal)
        sql = " FROM memories WHERE scope IN (" + ",".join("?" for _ in scopes) + ") AND " + visibility
        args = [*scopes, *extra]
        if status != "all":
            sql += " AND status=?"
            args.append(status)
        for word in query.lower().split():
            sql += " AND instr(lower(content || ' ' || tags), ?) > 0"
            args.append(word)
        with self.db() as db:
            total = db.execute("SELECT count(*)" + sql, args).fetchone()[0]
            rows = [self.decode(r) for r in db.execute("SELECT *" + sql + " ORDER BY created_at DESC,id LIMIT ? OFFSET ?", [*args, limit, offset])]
        return {"items": rows, "total": total, "offset": offset, "limit": limit}

    def projects(self, principal):
        with self.db() as db:
            if principal.get("owner"):
                return [dict(r, role="owner") for r in db.execute("SELECT * FROM projects ORDER BY id")]
            return [dict(row) for row in db.execute("""SELECT p.*,m.role FROM projects p
                JOIN project_members m ON p.id=m.project_id WHERE m.agent_id=? ORDER BY p.id""", (principal["id"],))]

    def project_members(self, principal, project_id, body=None):
        """Owner-only, single-member updates; never replace the whole member table."""
        if not principal.get("owner"):
            self.audit(principal, "project.members", str(project_id), "denied")
            raise APIError(403, "Owner project membership management required")
        project_id = slug(project_id)
        eligible = sorted(a["id"] for a in self.config["agents"] if not a.get("owner"))
        if body is not None:
            fields(body, ("agent_id", "role", "expected_role"), ("agent_id", "role"))
            agent_id, role = body["agent_id"], body["role"]
            if not isinstance(agent_id, str) or agent_id not in eligible:
                raise APIError(400, "Unknown or owner Agent cannot be a project member")
            if role not in ("reader", "writer", None):
                raise APIError(400, "Project role must be reader, writer or null")
            if "expected_role" in body and body["expected_role"] not in ("reader", "writer", None):
                raise APIError(400, "Invalid expected project role")
        with self.db() as db:
            if body is not None:
                db.execute("BEGIN IMMEDIATE")
            if not db.execute("SELECT 1 FROM projects WHERE id=?", (project_id,)).fetchone():
                raise APIError(404, "Project not found")
            result = {"project_id": project_id, "eligible_agents": eligible}
            if body is not None:
                previous = db.execute("SELECT role FROM project_members WHERE project_id=? AND agent_id=?",
                                      (project_id, agent_id)).fetchone()
                previous_role = previous["role"] if previous else None
                if "expected_role" in body and body["expected_role"] != previous_role:
                    raise APIError(409, "Project member changed; reload before saving")
                if role is None:
                    db.execute("DELETE FROM project_members WHERE project_id=? AND agent_id=?",
                               (project_id, agent_id))
                else:
                    db.execute("INSERT INTO project_members(project_id,agent_id,role) VALUES(?,?,?) "
                               "ON CONFLICT(project_id,agent_id) DO UPDATE SET role=excluded.role",
                               (project_id, agent_id, role))
                self.audit(principal, "project.member.set", f"{project_id}/{agent_id}", db=db)
                result.update(changed=previous_role != role, previous_role=previous_role)
            result["members"] = {r["agent_id"]: r["role"] for r in db.execute(
                "SELECT agent_id,role FROM project_members WHERE project_id=? ORDER BY agent_id", (project_id,))}
        return result

    def create_project(self, principal, body):
        if not principal.get("manage_projects"):
            raise APIError(403, "Project management denied")
        fields(body, ("id", "name", "summary", "members"), ("id", "name", "members"))
        project_id, name = slug(body["id"]), text(body["name"], "name", 200)
        summary = body.get("summary", "")
        if not isinstance(summary, str) or len(summary) > 8000:
            raise APIError(400, "Invalid summary")
        members = body["members"]
        known = {a["id"] for a in self.config["agents"]}
        if (not isinstance(members, dict) or not members or set(members) - known or
            any(role not in ("reader", "writer") for role in members.values())):
            raise APIError(400, "Invalid project members")
        project = dict(id=project_id, name=name, summary=summary, workspace=f"workspaces/{project_id}",
                       created_by=principal["id"], created_at=now())
        with self.db() as db:
            if db.execute("SELECT 1 FROM projects WHERE id=?", (project_id,)).fetchone():
                raise APIError(409, "Project already exists")
            self.seed_workspace(project)
            db.execute("INSERT INTO projects VALUES(?,?,?,?,?,?)", tuple(project.values()))
            for agent, role in members.items():
                db.execute("INSERT INTO project_members VALUES(?,?,?)", (project_id, agent, role))
            self.audit(principal, "project.create", project_id, db=db)
        return project

    def resource(self, principal, project_id, body=None):
        self.authorize(principal, f"project:{project_id}", write=body is not None)
        if body is None:
            with self.db() as db:
                return [dict(r) for r in db.execute("SELECT * FROM resources WHERE project_id=? ORDER BY created_at", (project_id,))]
        fields(body, ("name", "kind", "uri"), ("name", "kind", "uri"))
        kind, uri = body["kind"], text(body["uri"], "uri", 2048)
        if kind not in ("file", "link", "credential_ref"):
            raise APIError(400, "Invalid resource kind")
        if kind == "file":
            if "\\" in uri or ":" in uri or Path(uri).is_absolute() or ".." in Path(uri).parts:
                raise APIError(400, "File URI must be a workspace-relative path")
            target = (self.workspace_root / project_id / uri).resolve()
            if not target.is_relative_to((self.workspace_root / project_id).resolve()):
                raise APIError(400, "Resource escapes workspace")
        if kind == "credential_ref" and not re.fullmatch(r"op://[^\s?#]+/[^\s?#]+/[^\s?#]+", uri):
            raise APIError(400, "Credential must be an op:// reference, never a secret value")
        if kind == "link" and not uri.startswith(("https://", "http://")):
            raise APIError(400, "Link must use HTTP(S)")
        result = dict(id=str(uuid.uuid4()), project_id=project_id, kind=kind,
            name=text(body["name"], "name", 200), uri=uri, created_by=principal["id"], created_at=now())
        with self.db() as db:
            db.execute("INSERT INTO resources VALUES(?,?,?,?,?,?,?)", tuple(result.values()))
            self.audit(principal, "resource.create", result["id"], db=db)
        return result

    def bundle(self, principal, project_id):
        self.authorize(principal, f"project:{project_id}")
        project = next(p for p in self.projects(principal) if p["id"] == project_id)
        with self.db() as db:
            visibility, extra = self.visibility_sql(principal)
            rows = [self.decode(r) for r in db.execute("SELECT * FROM memories WHERE scope=? AND " + visibility + " ORDER BY created_at", (f"project:{project_id}", *extra))]
        return {"schema_version": 2, "project": project, "memories": rows,
                "resources": self.resource(principal, project_id), "exported_at": now()}
