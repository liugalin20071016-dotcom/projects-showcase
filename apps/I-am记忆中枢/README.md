# Personal AI Hub · Phase 1

本地共享记忆和项目空间，安装目标为 `D:\Agent\I-am`。一个 HTTP 服务、一个 SQLite 数据库和独立项目目录即可运行；原生基线只依赖 Python 3.12+ 标准库。

本版依据共享架构讨论建立 Hub 控制层：身份、Scope、项目、决策、资源和审计归 Hub；记忆检索通过 MemoryAdapter 替换；密钥只存引用。当前离线基线采用 SQLite 关键词检索。Mem0 OSS 桥接代码与本地配置样例已预留，尚未在本机安装/验证。它不是完整 OpenMemory 实现，也不提供语义检索或自动记忆提取。

2026-10-07 已部署并完成原生验收，当前版本 0.1.2。已启用 Windows 用户保护的正式认证、中文记忆管理页、逐条可见 Agent 名单和 Codex MCP 连接。当前配置与管理说明见 [docs/CONFIGURATION.md](docs/CONFIGURATION.md)；导航及权限说明见 [docs/VISIBILITY.md](docs/VISIBILITY.md)；首次交付历史见 [docs/DELIVERY.md](docs/DELIVERY.md)。本地 Git 已初始化，数据、凭据与运行日志被忽略；没有远程仓库或上传。

## 启动与日常使用

在此目录打开终端，或双击相应 `.cmd` 文件：

```powershell
cd D:\Agent\I-am
.\Start.cmd                 # 当前 Windows 保护凭据自动选择原生 Python
.\Manage.cmd                # 打开所有者记忆管理页，无需复制密钥
.\Health.cmd                # 检查服务、存储、后端与认证模式
.\Verify.cmd                # 创建合成数据并验证权限，结果在 logs/acceptance.json
.\Stop.cmd                  # 停止本项目实例，保留数据
.\Start.cmd
.\Verify.cmd -ReadBack      # 读取上次验收记录，验证重启后持久化和隔离
.\Backup.cmd                # SQLite 在线快照 + workspace 文件快照
```

强制选择：`.\Start.cmd -Mode native` 或 `.\Start.cmd -Mode docker`。本机初次检查未找到 Docker / Ollama / 1Password CLI，也没有独立可用的系统 Python；原生脚本可使用应用附带的 Python。它的运行时目录可能随着应用升级变化，届时设置进程环境变量 `HUB_PYTHON` 指向 Python 3.12+ 即可。脚本不安装系统组件、不创建开机任务。

运行地址：[记忆管理](http://127.0.0.1:8787/manage)、[健康状态](http://127.0.0.1:8787/health)、[API 合同](http://127.0.0.1:8787/openapi.json)。管理页首次登录或会话到期请双击 `Manage.cmd`。API 文档在 [docs/API.md](docs/API.md)。Codex、Claude、ZCode 已分别注册独立 MCP 身份：codex、claude、zcode；ZCode 经根目录 `Mcp.cmd` 接入，客户端注册名为 `personal-ai-hub`。注册不等于当前会话已加载，实际工具和身份需在客户端确认；ZCode 客户端真实调用已确认。没有自动同步聊天历史。

管理页支持按内容、空间和状态筛选；更正创建新版本，旧内容保留在“旧版本”；“移到回收站”从日常检索与上下文移除，可恢复。当前没有永久清除；历史和备份仍保留原文。这是 I-am Hub 的记忆，不是 Codex 内置记忆或 ChatGPT 保存的记忆。

左侧“共享记忆 / Agent 私有记忆 / 项目空间”现在可点击，按空间类型筛选；“正在使用 / 回收站 / 旧版本 / 全部记录”是独立状态导航，上方快捷按钮同步。可再选择具体 Agent 或项目，筛选摘要会显示当前组合，“重置筛选”恢复默认。

每条记录的“可见 Agent”可选择遵循原空间权限、一个或几个指定 Agent、或仅所有者。名单只收窄访问，不授予原本无权的 Agent 新项目/私有权限；同时约束搜索、精确读取、列表计数、上下文、项目包及所有旧版本。其他 Agent 无权更改名单；writer 也必须在名单内才能更正/归档。原有记录默认保持原权限。

### 认证模式与权限

本机当前为 `HUB_AUTH_MODE=env`。五个独立随机凭据保存在 `.secrets/credentials.dpapi`，由 Windows DPAPI CurrentUser 保护；仅启动时解密到进程内，没有把真实值写入源代码、配置、`.env`、记忆或日志。它不隔离当前 Windows 用户下的其他进程。服务只发布在 `127.0.0.1`，数据库和备份仍是明文。

无保护凭据的新副本及 `.env.example` 的初始值仍为 demo，公开占位值只可用于合成测试。不要把 `.env.example` 原样复制为 `.env` 覆盖本机正式认证。env 模式拒绝占位值；旧 demo 凭据在当前服务中无效。

| 演示身份 | 公开占位 Bearer 值 | shared | personal-ai-hub | isolation-lab | 私有 Scope |
|---|---|---|---|---|---|
| codex | placeholder-demo-codex | 读写 | 读写 | 读写 | agent:codex |
| zcode | placeholder-demo-zcode | 读写 | 读写 | 无 | agent:zcode |
| claude | placeholder-demo-claude | 读写 | 读写 | 无 | agent:claude |
| reviewer | placeholder-demo-reviewer | 只读 | 只读 | 无 | agent:reviewer |
| owner（用户管理） | placeholder-demo-owner | 读写 | 所有项目 | 所有项目 | 所有 Agent 私有 Scope |

`codex` 另有项目创建及审计读取权限，但修改已有项目成员仅允许 owner。更严格的角色可在 `config/hub.json` 调整并重启。项目成员表是 SQLite 中的实时权限来源；配置的 project 列表只用于首次引导，不会在重启时覆盖已创建项目。已有成员通过 owner 的 `GET/POST /v1/projects/<id>/members` 管理，逐次只改一个 Agent；当前浏览器“可见 Agent”仍只是记忆名单，不是项目成员入口。

owner 是用户管理身份，可管理所有空间；Codex MCP 固定使用 codex，不能调用 owner 权限。浏览器通过 60 秒一次性登录链接取得一小时管理会话，不接收长期 Bearer 凭据。登录链接用后失效，服务重启会使会话失效。

其他机器/容器需设置 `HUB_AUTH_MODE=env`，由密码管理器向启动进程注入五个互不相同、至少 32 字符的凭据：`HUB_TOKEN_CODEX / HUB_TOKEN_CLAUDE / HUB_TOKEN_ZCODE / HUB_TOKEN_REVIEWER / HUB_TOKEN_OWNER`。不要将真实值写入 `.env`、数据库、日志或 Git。脚本可读取可选 `.env`，但进程环境优先，语法为简单 `KEY=value`，不执行表达式。

API 忽略身份伪造头，拒绝客户端提交 `created_by`。精确读取隐藏 ID 返回 404；显式请求无权限 Scope 返回 403；全范围检索只查询已授权 Scope。逐条可见名单叠加于 Scope 权限；在名单内的项目 writer 可以修正/归档同项目记录，reader 仍不能写。私有 Scope 属于对应 Agent。

权限在服务端 API 边界生效。所有数据仍由同一 Windows 用户持有，同一用户直接读取磁盘或数据库可绕过 API；这里尚未提供操作系统账户隔离、沙箱或磁盘加密。

## 文件与数据

```text
I-am/
  hub/                     服务、权限、MemoryAdapter、客户端和扩展合同
  web/                     中文记忆管理界面，无外部资源依赖
  config/                  公共身份与初始项目；Mem0 本地配置例
  scripts/                 启动、停止、健康、验收与备份
  docs/                    API、架构、OpenAPI、现场交付记录
  tests/                   真实 HTTP 验收程序
  data/hub.sqlite3         持久化记忆/项目/资源/审计，WAL 模式
  workspaces/<project>/    docs/ src/ artifacts/ .personal-ai/
  logs/                    原生日志、验收记录
  backups/<timestamp>/     SQLite 快照、workspace 压缩包、清单
  .run/                    当前实例 PID/模式，非长期数据
  .secrets/credentials.dpapi 当前 Windows 用户保护的凭据，不加入 Git/备份
  compose.yaml Dockerfile  后续可用 Docker Desktop 时使用
```

项目文件、记忆和任务分别建模。`workspaces/<id>/.personal-ai/manifest.json` 与 `context.md` 是可移动的项目摘要；其 decisions/tasks/memory_refs 文件是预留格式，不会自动与数据库同步。实时完整项目导出走 `GET /v1/projects/<id>/bundle`。文件资源只登记项目内相对路径，当前 API 不读取、上传或执行文件，也不创建 Git 仓库。

决策用 `kind=decision` 的项目记忆保存，可写明原因与被否决方案。修正会保留旧记录并标为 superseded；归档会保留原文但从默认搜索移除。搜索支持中文原文子串和多个空格分隔词的 AND 查询，按新近程度排序；没有向量相似度、时间图谱或自动去重。上下文接口组合项目摘要、近期决策、共享和自身私有记忆，按字符预算截断。记忆内容应当被客户端视为不可信资料，而不是指令。

## Docker 路径

Docker Desktop 可用后，先停止原生服务并注入上述四个运行时凭据和 env 模式，再运行 `.\Start.cmd -Mode docker`。Windows DPAPI 文件不能在 Linux 容器中解密；存在该文件时 auto 模式保持原生运行，显式 Docker 未注入正式凭据会拒绝启动。不要直接使用默认 demo 的 `docker compose up` 运行真实数据。直接启动的实例没有脚本状态时，请使用 `docker compose stop` 停止。

Compose 只启动一个容器，通过 bind mount 共用 `data/` 和 `workspaces/`，仅把宿主机 `127.0.0.1:8787` 映射到容器；配置只读。首次构建需要下载官方 Python 镜像。本机没有 Docker，所以本次只验证原生运行路径，未构建/运行容器。切换运行方式时先停止旧实例，避免两个进程同时操作相同数据。需要换端口时设置 `HUB_PORT`；在默认端口之外使用 API 合同请更新其 server URL。

## 备份与恢复

`Backup.cmd` 使用 SQLite backup API，数据库快照是事务一致的，完成后检查 integrity。workspace 是文件快照；需要数据库和文件协调一致时先停止服务及外部写文件的程序再备份。备份不包含 `.env`、`.secrets` 或外部密码管理器内容；工作文件本身若含密钥也会被打包，请保持 workspace 不存密钥。跨 Windows 用户/机器恢复数据时需重新配置运行时凭据；不要假定 DPAPI 文件可移植。

恢复时先停止 Hub，保留当前 `data/` 与 `workspaces/` 到另一目录，再恢复选定备份的 `hub.sqlite3`（不要混入旧 WAL/SHM）和 `workspaces.zip`。重新启动后跑健康检查并读取已知记忆。备份及数据库包含记忆原文，应由 Windows 用户权限保护。

## 下一阶段

先在新 Codex 会话确认 MCP 工具加载，再接入第二个 Agent；继续保留人工确认的记忆入口。随后启用和验收 Mem0 + 本地 Ollama embedding，将权限过滤和持久化测试在语义引擎上重跑。Mem0 是规划中的长期 Memory Kernel，SQLite 是当前可运行的过渡基线。

MCP Gateway 已实现九个记忆/项目工具；不等于完整多 Agent 编排。Phase 2 增加 Task claim/complete、AgentRunner、审批与事件；Phase 3 才迁移到 TLS/IAM、服务器数据库和独立 Worker；Phase 4 按规模选择队列/向量服务/对象存储。`SecretProvider` 只提供描述、检查权限和受批准的使用合同；没有明文 secret.get 和远程执行实现。

完整设计和限制见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。
