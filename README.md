# Galin 的项目合集

2026 年下半年开始用 AI（Claude Code、Codex、Antigravity）做东西。下面是几个月里做出来、自己每天在用的工具。

- **`apps/`**：完整源码，可以直接编译运行。
- **`writeups/`**：涉及服务器、隐私或第三方服务条款的项目，只放设计说明和经验，不放可直接使用的配置。

## 桌面与系统工具

| 项目 | 一句话 | 技术 |
|---|---|---|
| [GeekFan 风扇控制](apps/GeekFan风扇控制) | ThinkBook 16p G5（i9-14900HX）的风扇曲线控制，后台服务 + WebView2 界面 | C# · .NET · EC 读写 · WebView2 |
| [Claude 桌宠](apps/Claude桌宠) | 体素像素风的 Clawd 在桌面上跳舞打字，实时显示 Claude / Codex / Antigravity 在干什么、额度还剩多少 | C# · three.js · hooks |
| [声音切换 AudioSwitch](apps/声音切换AudioSwitch) | 托盘一键切换音频输入输出，带全局热键，通话设备一起切 | C# · Core Audio |
| [护眼时钟](apps/护眼时钟) | 给家人干眼症做的 20/5 休息提醒，单 exe，兼容 Win7 | C# · .NET 3.5 |
| [笔记本节能](apps/笔记本节能) | 按场景切换笔记本功耗策略，顺手解决 USB 设备休眠卡顿 | PowerShell · WMI |
| [老电脑体检优化](apps/老电脑体检优化) | 给老电脑做体检和一键优化，所有改动都能还原 | PowerShell |
| [手机声音转电脑](apps/手机声音转电脑) | 用 scrcpy 只转发手机声音，边听歌边打游戏 | scrcpy |
| [数据目录迁移](apps/数据目录迁移) | 把 Codex / Antigravity 的数据目录安全挪到 D 盘，可回滚 | PowerShell · junction |
| [显示器均匀性测试](apps/显示器均匀性测试) · [战地1 HDR 调校](apps/战地1-HDR调校) | 新 HDR 显示器的测试页和游戏 HDR 调参报告 | HTML |

## 硬件与手机

| 项目 | 一句话 | 技术 |
|---|---|---|
| [随身扩音 LiveMic](apps/随身扩音LiveMic) | Android 麦克风直通扬声器的低延迟扩音，实测 8～37 ms；支持扬声器加蓝牙双输出、最多 4 台手机 Wi-Fi 联动、声学校准 | Kotlin · C++ · AAudio MMAP |
| [G20S 遥控中枢](apps/G20S遥控中枢) | 把一个空鼠遥控器改成 AI 编程遥控器：语音输入、发送、批准、打断、环形切窗口；只拦截确认来自遥控器的按键，真键盘零延迟 | C# · Raw Input · 零驱动 |
| [SIFA 无线脚踏板](apps/SIFA无线脚踏板) | 给模拟火车游戏用的三模无线脚踏板：固件、配置网页、PCB | nRF Connect SDK · Zephyr · BLE · KiCad |

## 游戏

| 项目 | 一句话 | 技术 |
|---|---|---|
| [TSW 路书](apps/TSW路书) | Train Sim World 的本地 EBuLa 电子时刻表，读游戏接口实时定位 | C# · GDI · WebView2 |
| [TSW-zhloc 工具链](apps/TSW-zhloc工具链) | TSW 中文本地化的提取、批量翻译、校对工具 | Python · PowerShell · LLM |
| [MC 整合包服务器](writeups/MC整合包服务器.md) | ATM10 服务器：增量备份、通行密钥登录、UUID 迁移、JVM 崩溃诊断 | Linux · restic · systemd |

## AI 与自动化

| 项目 | 一句话 | 技术 |
|---|---|---|
| [I-am 记忆中枢](apps/I-am记忆中枢) | 本地多 Agent 共享记忆 Hub：身份、Scope 权限、版本历史、审计，MCP 接入 | Python 标准库 · SQLite · MCP |
| [项目历史](writeups/项目历史) | 把 400 多个 AI 会话整理成分层的项目历史，任何一家 AI 都能通过 MCP 查 | Python · DeepSeek · 向量检索 |
| [微信记忆](writeups/微信记忆.md) | 把自己的聊天记录对账成带版本、带冲突裁决的事件库 | Python · DeepSeek · MCP |
| [多 AI 连通器分层](writeups/多AI连通器分层.md) | 给几家 AI 互相派活加上分层权限和安全底线 | Node.js · 规则引擎 |
| [AI 实验](writeups/AI实验.md) | 换模型的成本对比；“规则数数、AI 讲人话”的提示词实验 | 评测 |
| [微信群批量艾特](writeups/微信群批量艾特.md) | 在微信群里批量 @ 人，停在输入框绝不发送 | UI Automation · OCR |
| [课程日历同步](apps/课程日历同步) | Google 课程日历同步到 QQ 邮箱和自建 CalDAV，展开重复规则 | Python · iCalendar · CalDAV |
| [定时上下翻页扩展](apps/定时上下翻页扩展) | Chrome 扩展，按标签页定时上下滚动 | MV3 |

## 网络与服务器

| 项目 | 一句话 |
|---|---|
| [多地 VPS 集群运维](writeups/多地VPS集群运维.md) | 一个人维护的小集群：唯一事实表、git 分支管理服务器生命周期、可回滚的主控迁移、撤机清单 |
| [宿舍软路由控制面](writeups/软路由控制面.md) | OpenWrt 双出口控制服务，v2 单写者状态机重构，热切换上线不断网 |

## 其他

- [用代码做 PPT](writeups/演示文稿流水线)：python-pptx 排版加 PowerPoint COM 动画
- [Pixel 退出 Beta 踩坑](writeups/Pixel退出Beta踩坑.md)：版本号里的日期会骗人

---

很多代码是和 AI 结对写的：我定需求、架构和验收标准，AI 写实现，再交给另一家 AI 复审。仓库里的 `AGENTS.md`、`CLAUDE.md`、交接文档就是这种协作方式留下的。
