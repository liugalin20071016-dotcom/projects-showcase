# ClaudePet 源码

这个文件夹位于 `D:\Apps\AAA\桌面娱乐\Claude桌宠\源码`；`D:\Agent\claude\ClaudePet` 是指向这里的目录链接（junction），旧路径照常能用。
使用说明见上一层的 `说明.md`；形象定稿见 `形象设定.md`，权威原型 `原型\v8-widget.html`。

## 目录

| 路径 | 内容 |
|---|---|
| `build.ps1` | 编译自用版并放到上一层（应用文件夹），更新开始菜单快捷方式，重新启动 |
| `build-family.ps1`、`家用版/` | 打包家用版（-p:Edition=Family：自带运行时、无状态端口、lite 渲染）到上一层的 `给妈妈的版本`；`家用版/` 是给妈妈的使用说明和卸载脚本 |
| `src/ClaudePet/PetForm.cs` | 主窗口：DirectComposition + WebView2 可视化托管（按像素透明），穿透开关、拖动、缩放、托盘菜单 |
| `src/ClaudePet/PetForm.Occlusion.cs` | 减少遮挡：靠近变透明（幽灵）+ Ctrl 判定、贴边与探头、全屏自动隐藏 |
| `src/ClaudePet/PetForm.BehindWatch.cs` | 身后画面变化就淡出：不进截图 + 后台每秒 4 次截身后小图比对 |
| `src/ClaudePet/DComp.cs` | DirectComposition 最小互操作 |
| `src/ClaudePet/InputHooks.cs` | WH_KEYBOARD_LL / WH_MOUSE_LL / 焦点事件，独立线程 |
| `src/ClaudePet/KeyMap.cs` | 扫描码 → `KeyboardEvent.code` |
| `src/ClaudePet/PasswordWatcher.cs` | UI Automation（直接调系统 COM，不依赖 WPF）判断焦点是否密码框 |
| `src/ClaudePet/StatusServer.cs` | 127.0.0.1:47621 状态端口 + 多会话汇总 |
| `src/ClaudePet/QuotaMonitor.cs` | AI 额度（只有自用版）：后台读 Claude A/B 的 usage 接口、Codex 会话记录、Antigravity；`QuotaTip` 是悬停圆环时跟着光标的小窗 |
| `src/ClaudePet/AntigravityQuota.cs` | Antigravity 额度：找本机 language_server（命令行 / 发现文件 + TCP 监听表核对），只连 127.0.0.1 问 RetrieveUserQuotaSummary / GetUserStatus，解析成按窗口归类的各组额度 |
| `src/ClaudePet/ui/pet.js` | 渲染页，由原型 v8 改来：去掉演示 UI，输入改为宿主推送，补"等你批准""干完活了"，左右手镜像，眼神/高光/侧身仰头跟光标，状态动作和用户操作的通道分配 |
| `src/ClaudePet/ui/three.min.js` | Three.js r128（和原型同一版本，cdnjs） |
| `原型/`、`形象设定.md` | 设计阶段的原型和定稿 |
| `截图/` | 实机截图 |

## 实现要点

- **透明**：窗口带 `WS_EX_NOREDIRECTIONBITMAP`，画面只来自 DirectComposition 可视树，WebView2 背景透明，地面阴影的半透明能保住。
- **穿透**：窗口平时带 `WS_EX_LAYERED | WS_EX_TRANSPARENT`。宿主每帧把光标位置推给网页，网页每 50ms 做一次射线检测，命中螃蟹/键盘/鼠标模型时回报，宿主才去掉 `WS_EX_TRANSPARENT`。
- **大小**：窗口 = 基准 480×311 × 设置比例（15%～160%，默认 60%）× 显示器缩放；`WM_DPICHANGED` 时自己重算（取消 WinForms 默认缩放）。
- **帧率分档**（`pet.js` 的 `calm()`/`frameGap()`）：上限 = 宿主 `cfg.fps`（自用版设置 `MaxFps` 默认 60，0 = 跟屏幕刷新率；家用版 lite 固定 30）。自用版按 `cfg.motion`（设置 `Motion`，托盘「动画」）分档：**smooth（默认）** 醒着一律按上限、睡着 30 帧；**balanced** = 12-12 的省电分档（醒着没动静 30、睡着 20、淡成幽灵最多 30）；**saver** 最多 30、睡着 20。家用版照旧按 balanced。rAF 照常每个 vsync 回调，没到间隔就直接返回；**门槛 = 间隔 − min(间隔/2, 实测 rAF 平均间隔/2)**（`rafAvg`）——以前是"间隔 − 3ms"，显卡被别的程序占满时浏览器给的 rAF 会变稀、一阵一阵（实测 BF1 在后台占 RTX 4060 3D 88% 时只有约 50 次/秒，8ms、50ms 交替），旧门槛会再扔掉一半，60 帧档实际只剩约 24 帧。
- **清晰度**：窗口画布本来就和设备像素 1:1（4K 150%、60% 时 288×187 CSS = 432×280 设备像素），不是 DPI 对不上。自用版 `cfg.sharp`（设置 `Sharp`，默认开，托盘「高清画面」）把 `setPixelRatio` 提到 2×dpr（上限 4），按 864×561 画、合成时正好 2:1 缩小 = 2×2 超采样，主要改善键帽字（Nearest 贴图）和细边在动起来时的闪烁；家用版 lite 仍是 min(1.25, dpr)。实测在后台有游戏占显卡的噪声下，开关前后 CPU 差别在测量误差（±8 个百分点）以内；GPU 侧这点像素量对 RTX 4060 可以忽略。宿主在锁屏（`SystemEvents.SessionSwitch`）时把 `CompositionController.IsVisible` 关掉，Chromium 就不画了。
- **Claude A 圆环**读 `Settings.QuotaAPath`，默认 `D:\Agent\claude-A\config\.credentials.json`（大号用 `D:\Agent\claude-A\claude-a.cmd auth login` 单独登录）；`~\.claude` 是命令行小号，别指回去。
- **网页不接收真实鼠标**：所有输入由宿主推送（`key` `mm` `cur` `click` `wheel` `tap` `state` `cfg` `ghost` `dock` `measure`）。在普通浏览器里打开 `ui/index.html` 会换成页面自己的键鼠调试替身；`window.__pet.setState('waiting')` 预览状态，`window.__pet.advance(ms)` 不等动画帧直接推进模拟（页面被隐藏时用）。
- **动作优先级**：身体移动归用户（打字 > 用鼠标 > 欢呼原地蹦）；握鼠标的手归鼠标，状态手势用空着的手，按 `st.mA` 连续交接；表情、头顶标志、粒子随时叠加。头顶星芒固定 130ms 一帧。
- **键盘和鼠标掉头**：键位坐标在 `LAYOUT` 循环里直接取反（F 行在 +z 靠近用户，键帽字的上方朝 +z，正着给面朝 +z 的螃蟹看），踩键、亮灯、光圈、灯带闪光都用这些世界坐标。灯带（`led`，跑马灯 / 挡位电平 / 踩键闪光 / 大写锁定染绿和扫光，全在 `ledTick`）只有家用版有：自用版搭额度壳板时把它从场景里拿掉并置空，`ledTick` 开头见空就返回。鼠标在螃蟹自己的右手边 = 世界 -x（屏幕左侧），代码里 `MSX = -HS` 是鼠标所在的 x 方向；按键一头朝 +z、左键在 +x。鼠标模型像镜子：光标往上，鼠标朝 +z 走。键盘线从远离鼠标那一端的侧面出来往后拖（换手时子组按 x 镜像）。
- **鼠标线（软线）**：一头是鼠标按键头的护套，一头插在键盘朝鼠标那侧的侧面、离顶边（+z，朝用户那边）0.9 格的接口 `kbPort`（额度壳板搭起来后接口不动，只把线的避让盒子 `kbFront` 延到壳板前沿）。中间 22 个 verlet 质点：重力 + 桌面摩擦、相邻定长（总长 `cab.len` = 原始弧长 × 1.12，留松弛）、隔一点至少 1.75 段（每处拐角 ≥ 约 120°，不折死）、弱拉力拉向一道贝塞尔弧（停下后慢慢理顺）。**弧的鼓度 k 每帧二分到弧长 = 线长，再按弧长等距取目标点**（`cabCurve`/`cabRest`）——以前按参数 t 均分、弧又比线短 12%，目标点间距比线段短，拉力和定长互相顶，线被挤成 Z 字甚至自交打结（无头测试：旧版静止时就有 83° 的折角，换手 / 拖到头后会自交；新版静止 ≤ 25°，乱晃、来回猛拖、换手、贴边后最尖约 80°，0 次自交）。每轮约束后把点推出键盘 / 鼠标的盒子（留 0.32 格边）：上一刻在盒子外就从进来的那一面推回去（鼠标盒子按它这一步挪的量回算上一刻的位置），不再一律推向最浅的一面（那样鼠标扫过线时会把相邻两点推到鼠标两侧）。两头各钉两个点，保证出线方向。画法：按 0.3 格世界网格吸附成体素、相邻格只差一个方向（`cabDraw`，InstancedMesh，格子没变不重传）。两头不动且质点都停了 20 帧以上就整段跳过（`cab.sleep`）。动的时候每帧约 55µs（无头 Chrome 量的）。外框测量 `measure()` 也算上线的质点。换手、加额度宽边框时 `cabReset()` 重摆。
- **额度显示**（只有自用版）：宿主第一次推送 `quota` 时网页才搭（`buildExt`）：键盘朝用户那条顶边壳板（掉头后 F 键外侧）往前加宽 `RB=5`，截面是往下斜 10° 的梯形（和外壳同色同宽，前沿约 0.2 高），斜面上一块和顶面同色的浅色嵌板，4 个 AI 各占一格（`QGW`）。坐标系 `qSlope`：原点在斜边上沿中点、绕 x 转 10°，x 横向、z 顺着斜面朝用户、y 是斜面法线。家用版的彩色灯带（`led`，全在 `ledTick`）在这里被拿掉并置空。每格两条横向进度：上面粗的 = 5 小时，下面细的 = 本周（浅一号的颜色），从左往右填，亮 = 剩余、暗 = 同色底槽；剩 20% 以下变红约 0.5 秒一闪；旧数据（`s:1`）褪成灰调；不知道整条灰。圆环在斜面上会成椭圆，所以换成横条。外观（12-12 Galin 定 LED 灯格，原来的像素小屏方案 B 和 `QSTYLE` / `cfg.quotaStyle` 已删；同晚 v4 排法：字母挪到最下一行）：每格最上面一排 10 格高高的 InstancedMesh 小方块灯占满整格宽（`Q5D`，一格 10%）= 5 小时，是主条；下面一排矮的（`QWD`）同样满宽 = 本周；最下面一行体素字（`voxText`，字母和两个数字合成一个 InstancedMesh，字变了才重搭、闪红只改颜色、共用一个 `VOXG` 几何体）：「A  52 … 98」= 米白字母、和字母一样高的 5 小时剩余%、靠右缩到 82% 的本周剩余%，颜色跟各自那排灯（低于 20% 变红跟着闪，旧数据灰，不知道写"?"）。全是几何体，跟着透视走、边缘交给 WebGL 抗锯齿，没有贴图，`quotaRelayout()` 留空。悬停：每格一块不画的平面（`userData.ring`），`pick()` 射线检测命中就发 `{t:"ring",i}`，宿主弹 `QuotaTip`。鼠标线接口不动，避让盒子 `kbFront` 延到壳板前沿。数据读取在 `QuotaMonitor` 的后台定时器里（1 秒一拍，只看各来源的 `NextAt`）：
  - Claude 常规 4 分钟一次，失败按 1/2/4/5 分钟退避，429 至少等 5 分钟；`Nudge()`（状态端口收到 done/idle、解锁屏幕）和 `TipOpened()`（小窗打开、数据超过 1 分钟或出错）把下一次提前，同一来源至少隔 90 秒。
  - Codex 用 `FileSystemWatcher` 盯 `~\.codex\sessions\*.jsonl`，一变 0.8 秒后先读那份文件的尾巴，2 分钟兜底扫一次。
  - **Antigravity**（`AntigravityQuota.cs`，第 4 个环，绿「G」）：按进程名找 `language_server`（桌面版）/ `agy`（命令行版）；用 `NtQueryInformationProcess(ProcessCommandLineInformation)` 读命令行（系统直接给，不读目标进程内存），旧版本在里面有 `--csrf_token`。现在的 2.x（hub 架构）故意把校验码放在子进程环境变量 `ANTIGRAVITY_SERVER_CSRF_TOKEN` 里（不读），但 language_server 会写 `%USERPROFILE%\.gemini\<app_data_dir>\daemon\hub_<httpPort>.json`（pid / httpsPort / httpPort / lsVersion / csrfToken），只认 pid 对得上、活着的那份（目录里有很多旧的）。发请求前用 `GetExtendedTcpTable` 确认端口正是这个 pid 在本机监听。请求：Connect 协议 JSON，`POST https://127.0.0.1:<httpsPort>/exa.language_server_pb.LanguageServerService/<方法>`，头 `connect-protocol-version: 1`、`x-codeium-csrf-token`；HttpClient 的 ConnectCallback 不管 URL 一律连 `IPAddress.Loopback`，自签证书只在这个客户端上放行，不走代理；HTTPS 传输层失败再试 httpPort（明文）。先问 `RetrieveUserQuotaSummary`（`{"request":{},"forceRefresh":false}` → `response.groups[].buckets[]`：displayName / window / remainingFraction / resetTime / disabled），不好使（非 200 或没有桶）半小时内改问 `GetUserStatus`（`userStatus.cascadeModelConfigData.clientModelConfigs[].quotaInfo`，共用额度的模型合成一行）。proto3 JSON 会省掉 0：有 resetTime 却没 remainingFraction 算用完。窗口归类 `Classify`：文字里有 5h/hour/小时 → 短，week/7d/周/day → 长；没写按重置时间，12 小时内 = 短。外圈 = 短窗口（含不明）里剩得最少的一组，内圈 = 长窗口里剩得最少的一组（`ApplyAntigravity`）。开着 3 分钟问一次，失败 30s/1/2/3 分钟退避；没开每 30 秒只枚举一次进程名；小窗打开时数据超过 1 分钟就提前问（至少隔 15 秒）。没开立刻变灰"?"，开着但读失败时 4 分钟内先留着旧数；小窗列各组额度并标出外圈 / 内圈取的哪一组，没开时附「上次读到」。校验码只在 `Conn.Csrf` 里活一次请求，`finally` 清空，不写日志；返回里的邮箱名字不取。
  - **A 续期**（只有 `Renew=true` 的 A）：`expiresAt` 剩 15 分钟内、或 usage 返回 401 时，用 refresh token 向 `https://platform.claude.com/v1/oauth/token`（Claude Code 自己的端点和 client_id）换新令牌；写回前重读文件，refresh token 被别处换过就不覆盖；只改 accessToken/refreshToken/expiresAt/refreshTokenExpiresAt/scopes，先写同目录临时文件再 `File.Move(overwrite)`。写不回去时新令牌先留在内存（`Held`），下次读取再写。`invalid_grant` 记下文件修改时间，文件没变（没重新登录）就不再白试。环境变量 `CLAUDEPET_RENEW_TEST=1` 启动后先强制续期一次（实测用）。
  - A 读不到 / 续不上时退回桌面 app 的 `%LOCALAPPDATA%\Claude-Data\claude_*\plan-usage-history.json`（按 organizationUuid 取最新一条 `{t,org,u:{fh,sd}}`），`Via="desktop"`。
  - 旧数据：Claude 超过 10 分钟（桌面 app 记录 25 分钟）、Codex 超过 10 分钟没成功读到，`Payload` 里 `s:1`，网页把圆环褪成灰调、数字变灰、不闪红；小窗写「⚠ 旧数据」。过了 resets_at 的窗口按回满算（宿主每 30 秒重算一次），小窗标「推算」。返回格式不认识就降级成"?"。
  - 令牌只在请求时读进内存，不写日志。托盘「立刻刷新 AI 额度」可以手动刷新。
- **减少遮挡**（`PetForm.Occlusion.cs` + `PetForm.BehindWatch.cs`，四个开关 `GhostNear` / `FadeOnChange` / `EdgeDock` / `HideFullscreen`，默认都开；家用版 `GhostNear`、`FadeOnChange` 默认关，见 `Settings.cs` 的 `#if FAMILY`）：
  - 网页量出画面外框（键盘 + 鼠标 + 螃蟹投影到屏幕的范围，0..1）发 `{t:"box",l,top,r,b}`；宿主拿它算"靠近"的范围和贴边位置。
  - 幽灵：光标进入外框外扩 10px（离开要出 28px，防抖）就发 `{t:"ghost",on,a,slow?}`，网页把 #stage 的 opacity 调到 `a/用户透明度`（`a` = `Settings.FadeOpacity`，默认 0.3，乘上用户透明度后正好是这个数）、命中检测关掉、帧率封顶 30；淡出 0.14s，身后静止引起的恢复 `slow` 用 0.9s；宿主让窗口整个 `WS_EX_TRANSPARENT`。Ctrl 判定：`GetAsyncKeyState` 看按没按住，`InputHooks` 记这次按下 Ctrl 的时刻和期间有没有按别的键（`CtrlChord`），单独按住 ≥200ms 才算实体；按下鼠标后一直保持实体到松开。
  - 贴边：窗口**始终完整落在那块屏的工作区里**（贴底边时窗口底 = 工作区底，贴左右时窗口贴着那条边），整幅画面在窗口里用 CSS transform 平移（`{t:"dock",x,y,a,fx?,fy?}`，按窗口宽高的比例），超出窗口的部分被窗口边界裁掉，看起来就是藏到任务栏后面 / 缩进屏幕边缘。这样窗口不会跨显示器，DPI 不会来回跳，也不用跟任务栏抢 Z 序。宿主推给网页的光标坐标减去平移量。探头只改平移（0.24s 过渡），不挪窗口；松手吸附时窗口跳到贴边位置，同时让网页先瞬移到等效起点再动画过去。
  - 身后画面变化（`PetForm.BehindWatch.cs`）：开关开着时窗口 `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`（失败就弹一次提示、功能不开）。UI 线程每帧把 `ContentRect(true)`、光标、DPI 交给后台；`System.Threading.Timer` 每 250ms 用 GDI `StretchBlt(HALFTONE)` 把那块屏幕直接缩成每格约 8 逻辑像素的 32 位 DIB，转灰度和上一帧比（一格差 > 12 算变）。光标现在和上一帧位置外扩 24 逻辑像素内的格子不算。判定「在变」：一帧变的格子 ≥ max(8, 3%)（视频、滚动），或最近 6 帧（约 1.5s）累计变过的不同格子 ≥ max(12, 2%)（打字）；光标闪烁、时钟跳秒只来回动那几格，到不了。外框挪了（探头、缩放）那一帧只当新起点。「在变」后 `FadeStillSeconds`（默认 3s）内和幽灵合并：`ghost = (GhostNear && near || behind) && !ctrlSolid && !hold`。不盯：没显示 / 全屏藏起来 / 锁屏 / 拖动按住 / Ctrl 实体 / 菜单或额度小窗开着。小图只在内存里，不存盘不写日志。
  - 全屏：每 0.5s 看前台窗口：没最大化、没最小化、没被 cloak、矩形盖满它所在显示器、且就是桌宠所在的显示器、不是桌面/任务栏/任务视图/开始菜单（按类名和进程名排除）；外加每 2s 问一次 `SHQueryUserNotificationState`（3 = D3D 独占全屏、4 = 演示模式）。连续两次命中才藏，退出立刻回来。藏起来走和"隐藏桌宠"同一条路（`PetShown` = 用户没隐藏 且 没因全屏藏起来）。
- **密码框**：宿主把真实按键换成随机字母键再发给网页，并标记 `m:true`，键帽印"•"。
- 调试：环境变量 `CLAUDEPET_DEVTOOLS=1` 打开 WebView2 开发者工具；`CLAUDEPET_CT=t` 改用不带分层样式的穿透方式（备用）。

## 构建

需要 .NET 10 SDK。在 PowerShell 里：

```powershell
& "D:\Apps\AAA\桌面娱乐\Claude桌宠\源码\build.ps1"
```

发布设置在 `ClaudePet.csproj`：单文件 exe（依赖本机 .NET 10 桌面运行时），`ui\` 放在 exe 旁边。
程序图标 `Assets\ClaudePet.ico` 由程序自己生成：`ClaudePet.exe --make-icon Assets\ClaudePet.ico`。
