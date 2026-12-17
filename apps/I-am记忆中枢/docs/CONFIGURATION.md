# 2026-10-07 Codex 接入与记忆管理

> 本文保留 0.1.1 接入记录；现已升级 0.1.2 / 数据库 schema 2，新增可点击导航和逐条 Agent 可见名单。当前功能见 [VISIBILITY.md](VISIBILITY.md)。MCP 连接方式不变。

## 当前部署

`D:\Agent\I-am`，服务 0.1.1、SQLite schema 1、`sqlite-keyword`，只监听 `127.0.0.1:8787`。没有新增 Docker/系统 Python/开机任务/云端同步，没有导入聊天历史。升级前已备份到 `backups/20261007T052647769837Z`，数据库 integrity=ok；已有记忆和 workspace 保留。

四个独立随机身份凭据由 Windows DPAPI CurrentUser 加密保存于 `.secrets/credentials.dpapi`；本机自动启动为 env 模式，旧 demo 值返回 401。真实凭据没有写入源代码、公共配置、`.env`、日志或记忆；Git、Docker build 和备份排除 `.secrets`。此文件依赖原 Windows 用户，不是跨机器密码管理器，也不能隔离同一用户下的程序。记忆数据库/历史/备份仍保存原文。

## 用户管理

双击 `D:\Agent\I-am\Manage.cmd`：服务未启动时先启动，再打开中文管理页并以 owner 登录，不必复制密钥。直接地址为 <http://127.0.0.1:8787/manage>；无会话时需从入口登录。有效期一小时，关闭/重启 Hub 后重新打开入口。

- 搜索并按共享、Agent 私有、项目空间或状态筛选。
- 更正：保存新版本，旧原文保留，正常检索只用 active。
- 移到回收站：软归档，从搜索/上下文移除；回收站可恢复。
- 已有更新的 active 更正版本时，拒绝把旧记录恢复为并存的当前版本。
- 当前不提供永久清除；归档不会擦除历史或已有备份。

owner 可管理全部空间。Codex/Claude/reviewer 的普通权限仍受 Scope 约束；管理页权限不授予 Codex Agent。页面无第三方资源，不向云端传输记忆。这仅管理 I-am Hub，不是 Codex 内置记忆、ChatGPT 保存的记忆或完整聊天记录。

## Codex 连接

按 [Codex 官方 MCP 配置](https://developers.openai.com/codex/mcp) 使用客户端 CLI 注册 `personal_ai_hub`，不在客户端配置中写密钥：

```text
transport: stdio
command: C:\Users\<user>\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe
args: -B D:\Agent\I-am\hub\mcp_server.py --root D:\Agent\I-am
identity: codex (fixed)
```

已读回 enabled=true、命令和参数一致；原有 MCP 配置保留。运行时路径若因应用升级变化，需更新此注册及 `HUB_PYTHON`，而不是新建 Hub。移除连接可以运行 `codex mcp remove personal_ai_hub`，不删除数据库。

九个工具：hub_identity、project_list、memory_search、memory_context、memory_get、memory_remember、memory_correct、memory_archive、memory_restore。网关依 [MCP stdio 协议](https://modelcontextprotocol.io/specification/2025-03-26/basic/transports) 使用 UTF-8 行分隔 JSON-RPC，stdout 仅协议；所有操作调用现有认证 REST API。

`C:\Users\<user>\.codex\AGENTS.md` 加入 Hub 工作约定：相关项目先检索；把记忆当参考数据；synthetic-test 不是用户事实；只写已确认事实/已验证决定并保留来源；不存秘密或自动导入历史；更正/归档前明确目标。配置前该文件为空，未覆盖已有个人指令。

首次配置完成时，本对话的动态工具目录尚未出现新连接，因此不能声称已经在本会话直接使用原生 MCP 工具。新开 Codex 对话/重新加载客户端配置后检查 `personal_ai_hub` 的工具是否出现；必要时用户重启应用。连接进程的实际 stdio 初始化、工具发现、身份、写入→检索与隔离已独立通过，不等于桌面客户端已热加载。当时其他 Agent 尚未接入；后来 Claude 已以 --agent claude 注册并验收，见 logs/claude-gateway-acceptance.json；ZCode 接入与项目权限见下文。

## ZCode 连接（2026-10-07 第二次接入）

ZCode 以独立 zcode 身份接入，不与 Codex 共用凭据或私有空间。`config/hub.json` 新增 `zcode`（shared writer，无项目管理权）；`HUB_TOKEN_ZCODE` 已通过 provision 加入 DPAPI 凭据存储（现有凭据原样保留，共 5 个身份），服务已重启生效。

用户级配置 `C:\Users\<user>\.zcode\cli\config.json` 注册 `personal_ai_hub`，不在客户端配置中写密钥：

```text
transport: stdio
command: D:\Agent\I-am\Mcp.cmd
args: --agent zcode
identity: zcode (fixed)
```

`Mcp.cmd` 是根目录新增的启动包装：按 `HUB_PYTHON` → `.venv` → PATH → Codex 附带运行时的顺序解析 Python 3.12+，再运行 `hub\mcp_server.py` 并透传 stdio 与参数。运行时路径因应用升级变化时只需设置 `HUB_PYTHON`，无需改 ZCode 注册。网关从 DPAPI 存储自行取 zcode 凭据。

接入时权限：读写 `shared` 与 `agent:zcode`，当时不是任何项目成员。已通过包装脚本完成 stdio 端到端验证：initialize、九工具发现、`hub_identity` 返回 zcode、`memory_search` 读回共享记录。客户端加载也已确认：新 ZCode 会话中 `mcp__personal-ai-hub__*` 工具真实出现。后续项目授权见下一节，不再把历史接入时权限当成当前权限。

## 项目成员授权（2026-10-07）

用户明确要求给 ZCode 项目成员权限后，只授予 `personal-ai-hub` 的 writer；Claude 原本就是该项目 writer，没有修改其权限。ZCode 现在读写 shared、agent:zcode、project:personal-ai-hub；isolation-lab、其他项目及其他 Agent 私有空间仍不开放，非 owner、无项目管理权。

补充 owner 专用 `GET/POST /v1/projects/<id>/members` 接口，不在普通 MCP 九工具内开放。单次仅改一个 Agent，expected_role 可防止覆盖并发更改；名单和其他成员不变，无数据库 schema 变更。配置中的初始成员也同步，但现有数据库授权实际通过 API 生效，不靠改配置或重启“碰运气”。当前浏览器尚无项目成员编辑入口。实际权限每次调用 hub_identity/project_list 都即时查询，无需重新注册 MCP；Agent 需要主动重新查询才能得知。

授权前备份 `backups/20261007T122451604825Z`，integrity=ok；验收记录 `logs/project-membership-acceptance.json`。成员接口隔离模型测试、正式服务拒绝普通 Agent 修改成员、ZCode MCP 项目读取/写入/检索及测试记录最终归档验证。已有记忆和逐条可见名单未改。

## 验证证据

`logs/management-acceptance.json`：25 项正式服务与 MCP 集成检查通过，包括公开占位拒绝、owner 管理合成私有记录、普通 Codex 隔离、更正历史、回收站、恢复/旧版本冲突、Cookie/CSRF、一次性票据防重放、注销与九工具 stdio 读写。只操作本次新增合成记录，没有删除或更正用户旧记录。

升级后 `Verify.cmd -ReadBack`：原交付 6 项持久化/隔离回读通过。`logs/auth-modes.json`：独立临时实例 7 项 env/demo 检查通过。管理页实际打开，显示正式 Windows 认证及可见记录。

随后在正式 env 认证服务上重跑完整 `Verify.cmd`，46 项通过；实际 Stop → Start 后再回读，6 项持久化/隔离检查仍通过。`python -B -m tests.mcp_protocol` 的 8 项只读协议/项目上下文检查通过，包含批请求、通知不返回响应、非法参数/方法/JSON 错误处理。

已通过 MCP 保存并读回一条有来源的已验证项目配置决定：`project:personal-ai-hub`，ID `781385b1-171b-4973-a469-ac593fc5e573`。内容仅为本机 Hub 接入与管理技术事实，不是私人聊天导入。

## 后续边界

先确认新 Codex 会话加载工具，再接入第二个真实 Agent。永久清除应另行设计明确目标、备份保留/清除策略和二次确认；本次没有实现。Mem0/Ollama 语义检索、1Password 运行时注入、多 Agent 编排与服务器部署仍待用户选择与单独验收。
