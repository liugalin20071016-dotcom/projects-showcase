# 第一阶段架构与演进边界

## 选择

用户共享讨论中的长期方向：Mem0 OSS 作为 Memory Kernel，Hub 负责权限、项目、资源、决策和上下文；OpenTech-Lab/OpenMemory 用作抽象参考；1Password 负责真实密钥。第一阶段用单进程标准库服务实现相同控制边界。由于本机无 Docker、Mem0 或 Ollama，当前先用 SQLiteKeywordAdapter 实现离线基线，不宣称已经验证 Mem0 或实现语义记忆。

```text
Agent clients -> Codex stdio MCP / REST v1 -> Hub identity/scope policy
                           |-- canonical SQLite: memory/project/resource/audit
                           |-- MemoryAdapter: SQLiteKeyword / optional Mem0 bridge
                           |-- workspaces/<id>: files and portable summary bundle
                           `-- reserved AgentRunner / SecretProvider contracts
```

这是一个个人本机服务。Python http.server 是当前小范围运行方式；公开服务器需要换用正式 ASGI 服务、TLS、IAM、速率限制和操作系统隔离。当前不提供对互联网暴露的支持。

## 安全和数据权威

- 身份从 Bearer 凭据确定。服务使用摘要常量时间比较，不接受客户端宣称身份。
- 权限在访问前和候选结果回读后执行；SQL 参数化，Scope 为精确相等。
- 0.1.2 增加每条记忆 read_agents allowlist，和 Scope 权限取交集；NULL 继承，空名单仅 owner。owner 调整名单会事务性同步整个更正版本链，避免旧版本/回收站/项目导出绕过新限制。普通 Agent 不能改名单或绕过私有/项目边界。
- SQLite 是规范化状态源，项目文件摘要不覆盖数据库。
- 日志不记录凭据、正文或完整异常。审计存操作、目标 ID、Scope、结果与时间；它不是防篡改审计系统。
- 同一 OS 用户仍能读取明文数据库/文件/备份。API 权限不等于 Windows 账户隔离。
- 当前启用 env 凭据，由 Windows DPAPI CurrentUser 保护静态凭据文件；这不是记忆数据库加密，也不隔离当前用户下的进程。demo 只保留为独立合成测试模式。
- owner 浏览器管理会话可管理所有空间；普通 Agent 不继承 owner 权限。一次性票据、HttpOnly/SameSite Cookie、CSRF 和 Host/Origin 检查保护本机管理入口。
- CredentialRef 只含 provider/reference/purpose。普通 Agent 没有明文密钥获取接口。

## Mem0 路径（可选，未现场验证）

本机尚无本地模型；不安装模型或调用云端 API。桥接实现依据 [Mem0 OSS Quickstart](https://docs.mem0.ai/open-source/python-quickstart) 和 [Memory 源码](https://github.com/mem0ai/mem0/blob/main/mem0/memory/main.py) 的 add/search 合同。

准备独立虚拟环境，安装并锁定已验证的 mem0ai 版本，部署本机 Ollama，准备 embedding/LLM 模型，再审核 `config/mem0.local.example.json`。示例模型与 768 维配置必须与实际模型核对。当前桥接代码未运行，上游字段也可能随版本变化，应在启用前重新跑全部验收。

停止基线服务，将 HUB_MEMORY_BACKEND=mem0 和 HUB_MEM0_CONFIG=config/mem0.local.example.json 注入启动进程；确保工作目录在仓库根目录，使示例 Qdrant/history 相对路径落在 data 下。先通过维护入口 `python -m hub.maintenance reindex-mem0 --root D:\Agent\I-am` 将已授权迁移的 active 记录建立索引，再启动服务。迁移应使用新 collection；反复 reindex 会产生重复向量。私有内容的 embedding 只指向本地 Ollama；变更 endpoint 到远程意味着数据会发送到该远程模型，必须由用户主动决定。

Mem0 是辅助索引；新增先写索引再写规范库。索引成功而规范库失败可能留下孤立向量，Hub 回读会排除它；旧版本与归档向量仍可能存在，但不会从 API 返回。生产语义引擎升级时加入事务 outbox、幂等索引和后台清理。基线 SQLite 路径没有此双写问题。

Compose 基线镜像仅含标准库，没有 mem0ai/Ollama；要容器化语义引擎需单独审核镜像、服务地址和持久化，而非直接把上述 localhost JSON 塞入容器。

## 1Password 路径

只预留 SecretProvider.check_access / describe / execute_with；不实现任意 shell 执行或 secret.get。未来操作由允许列表 operation_id 标识，审批绑定 Agent/项目/目标/有效期，并由执行器使用凭据，避免进入模型上下文。

运行时凭据可通过 [1Password CLI op run](https://www.1password.dev/cli/secrets-scripts) 注入；Windows SSH 场景可评估 [1Password SSH Agent](https://www.1password.dev/ssh/agent)。当前没有读取 1Password Vault，也没有配置 SSH/服务器。环境引用示例只能出现 `op://PlaceholderVault/PlaceholderItem/Field`，不要把真实值写入记忆。1Password 环境变量注入是进程级边界；所有托管 Agent 不应共享可读整个环境的高权限宿主进程。

## 后续阶段

Codex MCP Gateway 已实现九个工具，并完成真实 stdio 写入/检索/隔离测试；客户端注册与本对话工具加载是两回事，需核对新会话工具列表。Phase 2 复用 task/task_events 表，补充 task.claim/complete 的原子状态迁移、独立 Agent registry、输入/输出资源引用、事件和审批。

Phase 3 将 metadata repository 迁移到 PostgreSQL、文件到 NAS/对象存储、Mem0/Qdrant 到服务端；增加 TLS、短期凭据、操作系统账户隔离和独立 Runner。SQLite 不能直接作为多节点共享文件数据库。

Phase 4 根据实际负载拆分 Memory/Project/Task/Agent/Secret 服务，再选择队列、向量集群和缓存。Scope、UUID、source/created_by、supersedes、资源引用和版本化项目包保持不变。不存在已实现的跨 Agent 调用、集群协调或远程部署能力。

部署参考：[Docker Compose 服务定义](https://docs.docker.com/reference/compose-file/services/)、[bind mount](https://docs.docker.com/engine/storage/bind-mounts/)、[SQLite Python API](https://docs.python.org/3/library/sqlite3.html)。
