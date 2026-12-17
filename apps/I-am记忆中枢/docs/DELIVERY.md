# 2026-10-07 本机交付记录

> 以下保留首次 0.1.0 交付历史，包含当时 demo 状态。此后已升级到 0.1.1：正式 Windows 认证、记忆管理页、Codex MCP 已配置；当前记录见 [CONFIGURATION.md](CONFIGURATION.md)。

目标 `D:\Agent\I-am`，原始目录为空。本地 Git 已初始化，无远程仓库，无提交或上传。此记录描述交付时状态，后续状态以 `Health.cmd` 为准。

## 已部署

- Python 标准库 HTTP API、SQLite WAL 持久化、scope/角色权限和操作审计。
- shared / agent-private / project-workspace 三类命名空间。
- 显式记忆写入、中文关键词检索、上下文组合、修正历史、软归档。
- 项目创建和 workspace bundle、资源引用、项目决策和 JSON 导出。
- Docker Compose 单容器配置以及当前实际使用的 Windows 原生路径。
- 启动/停止/健康/验收/备份入口、OpenAPI 3.1 合同、客户端示例和维护说明。
- 可替换 MemoryAdapter、可选 Mem0 OSS 桥接代码、本地配置例、AgentRunner 和 SecretProvider 合同。

启动脚本选择的解释器：`C:\Users\<user>\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe`，Python 3.12.14 / SQLite 3.53.1。系统 python.exe 是不可用的 WindowsApps 入口；未找到 Docker 命令/常规安装、Ollama 进程或 1Password CLI。没有安装这些系统组件。

已确认实际监听：`127.0.0.1:8787`，后端 `sqlite-keyword`，认证 `demo`，schema version 1。服务当前保留运行，没有配置开机启动。

## 实际验收

功能与安全检查 46 项通过，记录在 `D:\Agent\I-am\logs\acceptance.json`：

- Codex 写入共享记录，Claude 检索并读取；共同项目决策亦可跨 Agent 读取。
- Claude 搜索不会返回 Codex 私有记忆和 isolation-lab 项目内容；反向私有隔离同样有效。
- 直接猜隐藏记录 ID 返回 404；显式检索/写入无权限 Scope 返回 403。
- Reviewer 的 shared 与共同项目写入被拒绝。
- 客户端 created_by 和 X-Agent-ID 不能伪造权限；外部 Host/Origin 请求被拒绝。
- 项目路径越界、明文形式的 credential resource 被拒绝；合法占位 op:// 引用只登记元数据。
- 项目包与上下文不泄漏其他 Scope；上下文遵守字符预算。
- 修正保留旧版本，重复修正失效记录冲突；归档后从检索消失。
- 并发写入、项目 API 创建与工作目录生成通过；SQLite integrity 为 ok。

生命周期与持久化：实际运行 Stop.cmd，确认端口无监听，再运行 Start.cmd（auto 模式选择 native）。`Verify.cmd -ReadBack` 的 6 项检查通过：共享记录重启后可读、修正记录仍 active、私有与项目边界仍返回 404。详见同一验收文件的 persistence 字段。

正式认证在独立临时实例中做了 7 项集成检查，记录在 `logs/auth-modes.json`：缺失/占位凭据阻止启动；仅进程内临时凭据可以启动 env 模式；身份绑定正确；demo 公开值在 env 模式返回 401；私有隔离和只读角色均生效。临时实例已停止，临时目录已自动清理；临时凭据没有输出或写入文件。当前主服务仍处于 demo 模式。

备份入口实际运行两次；最新目录为 `backups/20261007T050804034846Z`，包含 `hub.sqlite3`、`workspaces.zip` 和 `manifest.json`，数据库 integrity 为 ok。首次快照 `backups/20261007T050632679586Z` 同样完整保留。时间戳使用 UTC。

数据库只填入带 `synthetic-test` 标记的合成验收内容，没有导入现有私人聊天、项目代码或真实密钥。验收数据和合成 API 创建项目保留供核查；未删除用户内容。

## 使用入口

```powershell
cd D:\Agent\I-am
.\Health.cmd
.\Stop.cmd
.\Start.cmd
.\Verify.cmd -ReadBack
.\Backup.cmd
```

健康地址：`http://127.0.0.1:8787/health`，合同地址：`http://127.0.0.1:8787/openapi.json`。README / docs/API.md 有完整示例。

## 尚未启用或验证

Docker 实际构建/启动、Mem0/Ollama 语义记忆、自动记忆提取、MCP Gateway、真实 Codex/Claude 会话接入、Agent 互调、任务编排、1Password 读取/注入、SSH/服务器操作和集群部署。Mem0 桥接是待启用的代码路径，不能当成已验收能力。

下一阶段先配置运行时认证，接入一个真实客户端并确认记忆入口，再部署和验收 Mem0 + 本地 embedding；之后补 Task/AgentRunner/MCP 和审批流程。当前 API 隔离不是 Windows 账户隔离；demo 认证只适合合成数据。
