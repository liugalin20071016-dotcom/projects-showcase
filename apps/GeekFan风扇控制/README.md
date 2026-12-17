# GeekFan

ThinkBook 16p G5 IRX（21N5）的极客模式风扇控制器。它重写了 GeekFanController 0.4.3，保留了那一版里经过验证的部分（EC 协议、联想模式切换、白名单、交还固件的各种时机），重新设计了以下三块：

- **控制策略**：不再限制输出，而是先过滤输入。温度取 2.5 秒中位数，把尖峰滤掉。功耗要持续 2 秒才计入。确认是重负载时快速升速，其余情况缓慢升速。负载下降后先保持 15 秒，再慢慢降速。
- **架构**：拆成两个程序。后台服务以系统权限常驻运行；界面是普通权限程序，不弹 UAC，关掉界面也不影响控制。
- **界面**：WebView2 + HTML，按 Apple HIG 的思路设计，支持浅色和深色模式。

## 目录

| 路径 | 内容 |
|---|---|
| `src/GeekFan.Core` | 纯逻辑：策略 `FanPolicy`、状态机 `ControllerCore`、配置、管道协议 |
| `src/GeekFan.Hardware` | EC（PMC2 0x68/0x6C）、LibreHardwareMonitor 传感器、联想模式、心跳共享内存 |
| `src/GeekFan.Service` | Windows 服务：控制循环、命名管道、配置存储、看门狗、遥测日志 |
| `src/GeekFan.App` | 托盘 + WebView2 外壳；`ui/` 是界面，`ui/dev/` 是浏览器预览用的模拟数据（不随程序发布） |
| `src/GeekFan.Tests` | 52 个测试，包括用 2026-10-10 实测日志做的回放回归和独显独占的设置恢复 |
| `scripts/` | 构建、安装、卸载、图标生成、界面预览服务器 |
| `probe/`、`logger/`、`logs/` | 前期的探测脚本、采集脚本和实测日志 |

## 安全设计

- 只有同时满足以下条件才接管风扇：处于极客模式；型号、主板和 BIOS 都已验证；能读到温度；没有运行 ThinkBook Toolkit 或旧版 GeekFanController。任何一条不满足，都会交还联想固件。
- EC 偶发一次出错会重试；连续三次出错，就交还固件 30 秒，然后自动重新接管。
- 看门狗是一个独立进程。服务进程意外退出，或者控制循环超过 5 秒没有心跳，看门狗都会交还固件控制。看门狗不读配置文件。
- 服务停止、系统关机、进入睡眠时，都会交还固件控制。
- 服务每次启动先交还一次固件控制，从干净状态开始。
- BIOS 更新后会停在"等待确认 BIOS"。在界面里点"检查并信任"后，服务先只读一次 EC，确认读数合理才会信任新版本。
- 演练模式：照常计算曲线，但不写入风扇，适合第一次使用。
- 控制管道只允许本机管理员和当前登录的用户访问，拒绝网络访问。所有设置都由服务端校验。

## 构建

需要 .NET 10 SDK。

```powershell
pwsh -File scripts\Build.ps1
```

这一步会先跑测试，再把程序发布到 `dist\GeekFan`（约 8 MB，依赖 .NET 10 运行时）。

## 安装（需要管理员权限）

1. 先彻底退出旧版 GeekFanController 和 ThinkBook Toolkit。
2. 第一次安装建议加 `-DryRun`，先用演练模式运行：

   ```powershell
   pwsh -File scripts\Install.ps1 -DryRun
   ```

3. 打开 GeekFan，切到极客模式，确认以下几点：
   - 状态显示"演练模式运行中"；
   - 温度、功耗和风扇转速都有读数；
   - "曲线目标"的数值合理。
4. 确认没问题后，把概览页右上角的 **风扇曲线** 切到 **接管**，自定义曲线就会开始真正写入风扇。这里有三个选项：关闭（由联想固件控制）、演练（只计算、不写入）、接管。

更新版本时，重新运行 `Build.ps1` 和 `Install.ps1` 即可，配置会保留。

卸载：`pwsh -File scripts\Uninstall.ps1`，加 `-RemoveData` 会同时删除配置和日志。

另外，也可以不安装服务，在管理员终端里前台试运行：`dist\GeekFan\GeekFan.Service.exe --dry-run`。日志会直接打印出来，按 Ctrl+C 退出时会交还固件控制。

## 显卡页和独显独占

顶部的"显卡"标签页会同时监控独显和核显：
- 占用率、独显专用显存、溢出到内存的部分、核显使用的系统内存，以及最近 5 分钟的曲线；
- 下方分**两列**列出程序：左列"独显"，右列"核显"。每个程序放在哪一列，按它的显存实际在哪块显卡上决定，显示显存、占用率和进程数；
- Windows 偶尔会报出不可能的数值（实测 dwm 重启后报 136 GB，任务管理器里也一样），超过显卡容量的读数会被丢掉。

数据来源和任务管理器相同：显卡列表来自 DXGI，占用和显存来自"GPU Engine / GPU Adapter Memory / GPU Process Memory"性能计数器。监控过程中不会唤醒正在休眠的独显，只在窗口打开时每 2 秒刷新一次。

### 独显独占：拖动切换显卡

- **独显独占**只是一个开关（托盘菜单和"显卡"页顶部都有）。打开后，才能把程序拖到另一列，或点它的箭头（"→ 核显" / "← 独显"），把它切到那块显卡上。关闭时，两列只用来查看。
- **全部是临时的**：关掉独显独占，或者重启电脑，所有程序都恢复原来的显卡设置。重启后的恢复由 GeekFan 启动时完成；即使 GeekFan 没设开机启动，也会在开关打开期间登记一次性的 RunOnce 启动项，下次登录时恢复。
- **切换不用关程序**：Edge、Chrome、Steam、Claude、ChatGPT、1Password、QQ、KOOK 这类 Chromium/Electron 程序，会只结束它们的 `--type=gpu-process` 子进程。程序会自己拉起一个新的显卡子进程，并按新设置选择显卡，窗口、标签页和登录状态都保留（2026-11-20 用临时 Edge 实测：独显切到了核显，浏览器主进程一直在）。其他程序（比如微信主程序）会标"重新打开后生效"。
- 短时间内反复重启显卡子进程，Chromium 会退回软件渲染，所以同一个程序两分钟内最多切两次。
- 正在大量使用独显的程序（显存 ≥ 1 GB 或占用 ≥ 20%，多半是游戏）切到核显前会先确认。系统进程、`dwm`、`explorer`、WebView2 运行时和 GeekFan 自身不能切换，也不能结束。
- 每个程序都有"结束"按钮，确认后结束这个程序的全部进程。
- 原理和 Windows 设置 → 屏幕 → 显示卡里的"节能 / 高性能"选项相同，修改的是当前用户的 `HKCU\Software\Microsoft\DirectX\UserGpuPreferences`，不需要管理员权限，也不经过后台服务。改之前会记录原值，恢复时原样写回。
- 普通程序按程序路径登记；微软商店安装的应用（比如 Claude、ChatGPT）Windows 只认应用 ID（如 `Claude_pzs8sxrjxfjjc!Claude`），所以按应用 ID 登记。2026-11-20 实测：只按路径登记时，商店应用重启后仍然用独显。
- 核显较弱，浏览器这类画面经常变化的程序放到核显上，在 4K 外屏上可能会卡，拖回独显即可。

## 数据位置

- 配置：`%ProgramData%\GeekFan\config.json`（只有服务会写这个文件，修改请通过界面）
- 日志：`%ProgramData%\GeekFan\logs\`
  - `service.log`：事件记录
  - `watchdog.log`：看门狗记录
  - `telemetry-YYYYMMDD.csv`：每秒一行运行数据，默认保留 7 天
- 独显独占的开关状态和被改动程序的原始设置：`%LocalAppData%\GeekFan\gpu-exclusive.json`

## 界面预览（不需要硬件）

```powershell
node scripts\serve-ui.mjs
```

然后打开 <http://127.0.0.1:5179/>，界面会用实测日志回放驱动。可以在网址后面加 `?state=firmware|conflict|bios|offline|dryrun|emergency`，查看各种状态下的界面。

## 第三方组件

LibreHardwareMonitorLib 及其依赖（MPL-2.0）和 InpOutx64.dll 来自本机安装的 ThinkBook Toolkit。InpOutx64.dll 按 SHA-256 固定版本，哈希不符就拒绝加载。EC 协议参考了 Toolkit 中仅限个人研究使用的风扇后端。本项目仅供个人使用，不要分发。
