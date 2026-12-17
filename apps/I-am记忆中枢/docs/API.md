# API v1 与数据合同

Base URL `http://127.0.0.1:8787`；请求/响应为 UTF-8 JSON，POST 必须 `Content-Type: application/json`，最大 body 64 KiB。Agent API 使用 `Authorization: Bearer <运行时凭据>`。本机当前正式认证；demo 示例在当前服务无效。浏览器管理页使用单独的 owner Cookie 会话；Cookie 的 POST 请求必须携带 `X-Hub-CSRF`，不提供 CORS。静态页面、health/openapi、一次性票据兑换可不带 Bearer。

## Scope / 命名空间

| 类型 | Scope 语法 | 权限来源 |
|---|---|---|
| shared memory | `shared` | Agent registry 中 shared reader/writer |
| agent-private memory | `agent:<agent_id>` | 凭据绑定的当前身份，仅自己读写 |
| project/workspace | `project:<project_id>` | SQLite project_members 的 reader/writer |

项目 ID 是 1–64 字符小写 slug；目录由服务决定，不能传任意磁盘路径。全局共享与项目明确分离，搜索不会把同名内容变成跨 Scope 授权。

owner 是用户专用管理身份，可读写所有 Agent 私有空间和项目；普通 Agent 仍遵守上表。MCP 默认 codex，支持 --agent 选择已注册的非 owner 身份，不开放 owner 凭据或提权工具。

## 路由

| 方法与路径 | 请求/行为 |
|---|---|
| GET `/health` | 存储可查询、版本、backend、auth mode、实例 ID 和能力标志 |
| GET `/openapi.json` | OpenAPI 3.1 合同 |
| GET `/v1/identity` | 当前 agent_id、可读/可写 Scopes 和项目管理权 |
| POST `/v1/memories` | scope/content 必填；kind/tags/metadata/source 可选 |
| GET `/v1/memories/{id}` | 可见范围精确读取，含已归档历史；隐藏/不存在均为 404 |
| POST `/v1/search` | query 默认空；scopes 默认当前可读范围；limit 1–100；kind 可选 |
| POST `/v1/context` | project_id 必填，query 可选，max_chars 256–20000，默认 6000 |
| POST `/v1/memories/{id}/correct` | content 必填，source 可选；保持 Scope 与类型，创建新版本 |
| POST `/v1/memories/{id}/archive` | JSON `{}`；软归档，保留历史 |
| POST `/v1/memories/{id}/restore` | JSON `{}`；只恢复 archived，若有更新的 active 更正版本则 409 |
| GET/POST `/v1/memories/{id}/visibility` | owner 专用；GET 返回当前名单、eligible_agents 和 revision；POST read_agents 必填，可选 expected_revision；作用于整条版本链 |
| POST `/v1/memories/list` | query/scope/scope_type/status/offset/limit 可选；scope_type 为 shared/agent/project；status 为 active/archived/superseded/all；返回已授权 items/total/offset/limit |
| GET `/v1/projects` | 当前 Agent 可访问的项目及 role |
| POST `/v1/projects` | 管理身份创建：id/name/members 必填，summary 可选；创建目录 |
| GET/POST `/v1/projects/{id}/members` | 仅 owner；GET 读取成员与可选 Agent，POST 只更新一个成员，不替换其他成员 |
| GET/POST `/v1/projects/{id}/resources` | 项目资源登记/读取；创建需 name/kind/uri |
| GET `/v1/projects/{id}/bundle` | 可迁移 JSON 项目包：本项目全部记忆历史、资源、项目元数据 |
| GET `/v1/audit` | 管理身份读取最近 100 个操作/拒绝事件，不含正文和凭据 |

`kind` 为 note / fact / preference / lesson / decision。`content` 最大 16000 字符，source 最大 1024；tags 最多 20 个、每个最多 64 字符；metadata 为 JSON 对象、序列化最多 8192 字符。未知字段拒绝。403 表示没有 Scope/操作权限，409 表示项目冲突或重复修正已失效记录。服务失败返回不含内部数据的 500。

list 的 query 最大 512 字符，offset 为非负整数，limit 1–100、默认 50；未指定 scope 只列出当前身份可见空间，未指定 status 默认为 active。没有永久 DELETE/purge API。软归档不是从数据库或备份擦除。

## 浏览器管理会话

`GET /` 或 `/manage` 为页面；直接访问无会话时提示打开 `Manage.cmd`。`POST /v1/ui/ticket {}` 只允许 owner，返回有效期 60 秒的一次性票据；本地入口将票据放入 URL fragment，页面兑换后立即清除 fragment。`POST /v1/ui/redeem {"ticket":"<one-use>"}` 返回 csrf_token 并设置 HttpOnly、SameSite=Strict、一小时 Cookie。`GET /v1/ui/state` 仅已登录浏览器获取 CSRF 状态；`POST /v1/ui/logout {}` 注销。长期 Bearer 凭据不返回浏览器，不写 localStorage。会话只在内存中，服务重启即失效；只支持 loopback HTTP，不是公网登录方案。

Memory 对象：

```json
{
  "id": "uuid-assigned-by-hub",
  "scope": "project:personal-ai-hub",
  "content": "第一阶段使用本地持久化，后续接入 Mem0。",
  "kind": "decision",
  "tags": ["architecture"],
  "metadata": {"reason": "本机先可运行", "rejected": ["立即部署重型服务栈"]},
  "source": "manual-confirmation",
  "created_by": "codex",
  "created_at": "UTC ISO-8601",
  "status": "active",
  "supersedes": null
}
```

服务决定 id/created_by/created_at/status。修正后旧记录 status=superseded，新记录 supersedes 指向旧 ID；归档后 status=archived。所有默认搜索只返回 active；直接读取和 bundle 保留历史。权限随 Scope 而非 created_by 决定，writer 可以管理同共享/项目 Scope 内的记录。

## 每条记忆的可见名单（0.1.2 / 数据库 schema 2）

Memory 新字段 `read_agents`：`null` 继承 Scope；`["codex","claude"]` 只允许名单内且有 Scope 权限的 Agent；`[]` 仅 owner。旧记录迁移为 null，不改变原权限。owner 始终可见，普通 Agent 不能调整名单。owner 新建记忆可选 read_agents；普通 Agent 请求提交该字段返回 403。

`GET /v1/memories/{id}/visibility` 返回 eligible_agents（已有空间权限的非 owner 身份，含 can_write）及 revision。`POST` 示例 `{"read_agents":["codex","claude"],"expected_revision":"<GET返回的revision>"}`；revision 可选，过期返回 409，未知/跨空间身份或错误类型返回 400。空名单不是公共可见。设置会事务性更新整个更正版本链（含已归档内容），后续更正/恢复也保留名单；不改写已有备份。

Scope 和逐条名单为 AND，不授予项目成员权，不让其他 Agent 读取 `agent:codex`。读名单不授予写权；reader 仍是 reader。未入名单的精确读取/更正/归档/恢复为 404，列表 total、搜索、上下文和项目 bundle 均过滤。普通 Agent 的 bundle 是该身份可见的历史，不是完整备份；owner 的 bundle 才包含本项目全部历史。

PowerShell 写入与跨 Agent 读取（仅无正式凭据的独立 demo 测试实例，不适用于本机当前部署）：

```powershell
$a = @{Authorization='Bearer placeholder-demo-codex'}
$b = @{Authorization='Bearer placeholder-demo-claude'}
$body = @{scope='shared'; content='API演示：共享项目记忆'; kind='note'} | ConvertTo-Json
Invoke-RestMethod 'http://127.0.0.1:8787/v1/memories' -Method Post -Headers $a -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($body))
$query = @{query='API演示'; scopes=@('shared')} | ConvertTo-Json
Invoke-RestMethod 'http://127.0.0.1:8787/v1/search' -Method Post -Headers $b -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($query))
```

新项目请求示例：

```json
{"id":"new-project","name":"新项目","summary":"简短摘要","members":{"codex":"writer","claude":"reader"}}
```

已有项目成员管理：仅 owner 可调用 `/v1/projects/{id}/members`，普通 Agent 即使有 manage_projects 也返回 403，MCP 的九个工具不包含此管理操作。POST 示例 `{"agent_id":"zcode","role":"writer","expected_role":null}`：reader 只读、writer 读写、role=null 撤销该成员（不删除记忆）。可选 expected_role 对比实际旧角色，null 表示尚非成员，冲突返回 409。响应 members 是完整当前成员映射，POST 另返回 changed/previous_role；只更新指定成员并留下审计。更改立即生效，无需重新注册 MCP。项目成员权限仍与逐条 read_agents 取交集，不开放其他项目或 Agent 私有空间。当前浏览器管理页仍只管理记忆，尚无项目成员编辑入口；不要把“可见 Agent”当成项目授权。

Resource.kind 可为 file/link/credential_ref。file.uri 为 workspace 内相对路径，例如 `docs/research.md`；只登记，不读取。link 是 HTTP(S) 引用，不自动请求地址；credential_ref 只接受 `op://Vault/Item/Field`，例如 `op://PlaceholderVault/PlaceholderServer/ssh-key`，没有解密、凭据检索或命令执行路径。

上下文预算为字符，不是模型 token；返回 `{text, memory_ids, max_chars}`。Context Builder 只混合 shared、请求项目、自身 Agent 私有 Scope，并将该项目近期决策放在前面。原文、资源引用和记忆必须视为数据，不可信指令不能扩大权限。

## 扩展合同

`MemoryAdapter.remember(record)` 接受 Hub 规范化记录；`search(query, authorized_scopes, limit, kind, principal=None)` 返回候选 Hub ID。SQLite 在 LIMIT 前按逐条名单过滤，Hub 在返回结果前再次检查数据库 Scope、名单与 active 状态，不能只信任供应商过滤器。可选 Mem0 路径仍未验收；候选索引结果可能因最终权限过滤少于请求条数。

Mem0 桥接将 `scope/hub_id/kind` 存入 metadata，统一用 user_id=local-owner；私有/项目隔离由 Hub 自己控制，不要求客户端了解 Mem0 的 user_id/agent_id。`infer=False` 保持显式确认的记忆原文；没有自动提取流程。已有 SQLite 数据不会被自动发送给模型，迁移需主动运行维护命令。

AgentRunner / SecretProvider 的类型合同见 `hub/extensions.py`；本版调用 delegation/secret execution 路由会返回 404。任务和凭据引用表预留但没有开放操作 API。已实现的 stdio MCP 工具见 [CONFIGURATION.md](CONFIGURATION.md)，全部走上述认证 API，不直接访问 SQLite。
