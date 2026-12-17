# TSW 路书

Train Sim World 7 的本地 EBuLa（德国铁路电子运行时刻表）显示器。开着游戏时放在旁边，它通过游戏自带的 HTTP 接口读取列车位置、速度和前方限速，在时刻表上实时标出当前位置。

> 非官方工具，与 Dovetail Games（Train Sim World）及 Deutsche Bahn 无关。

## 功能

- **多路融合定位**：融合 GPS、速度积分、限速变化点、前方信号机距离和停站，模拟测试中全线平均误差约 2 m（只按 GPS 位移累计约 39 m）。
- **临时限速（La）**：前方有临时限速时在预告行和限速阶梯上提前标出。
- 限速阶梯、坡度、隧道、LZB/GNT 标志、到发时刻，中文界面可切换德文原文。
- 三种外观：经典、窄边框、现代数字（网页显示，几乎不占显存）。
- 车次号直接输入搜索（可跨全部线路）、方向键按住连续滚动、滚轮一格一行、时钟页点选时/分/秒用滚轮调。
- 设置里可检查 Steam 启动项是否带 `-HTTPAPI`，没带可一键写入（会先备份），或只这一次带参数启动游戏。

## 线路数据不随程序分发

程序只是显示器，**不包含任何线路数据**。你需要自备与 online-EBuLa 兼容的线路数据（`EBuLa-Daten` 格式），放在 exe 旁边的 `数据\EBuLa-Daten`、或桌面上的 `EBuLa-Daten`，或在设置里指定目录。请遵守你的数据来源的使用条款，不要把数据提交到本仓库或随程序转发。

## 运行环境

- Windows 10 / 11（x64）
- [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 运行时（Windows 11 自带）
- Train Sim World 7，Steam 启动选项加 `-HTTPAPI`。第一次带参数启动后，游戏会生成 `文档\My Games\TrainSimWorld7\Saved\Config\CommAPIKey.txt`，程序会自动读取。

## 编译

```powershell
dotnet build src/TswEbula -c Release
# 打包成单个 exe（约 1.6 MB，依赖上面的运行时）
./打包单文件.ps1
```

调试参数：`--sim 线路/时刻表/车次 [倍速]` 用模拟数据跑一趟；`--simtest [输出文件]` 跑全部线路的定位误差测试；`--probe` 记录游戏接口原始数据；`--version` 输出版本信息。

## 下载与校验

正式版由 GitHub Actions 在打 `v*` 标签时自动编译发布，附带 `SHA256SUMS.txt` 和 GitHub 构建来源证明（build provenance attestation）。下载后可以这样确认 exe 确实是本仓库源码编译出来的、没有被改过：

```powershell
gh attestation verify TSW-Ebula.exe --repo Galin/<仓库名>
```

exe 暂时没有 Authenticode 代码签名，第一次运行时 Windows SmartScreen 可能提示「Windows 已保护你的电脑」，点「更多信息 → 仍要运行」即可。

## 许可证

Copyright (C) 2026 Galin

本程序是自由软件，按 GNU 通用公共许可证第 3 版或（由你选择）任何更新版本（GPL-3.0-or-later）发布，详见 [`LICENSE`](LICENSE)。第三方组件见 [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md)。

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. It is distributed WITHOUT ANY WARRANTY.
