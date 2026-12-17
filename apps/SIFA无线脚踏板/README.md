# SIFA Wireless

单键无线脚踏板：**2.4G 私有协议（ESB）/ 蓝牙 BLE HID / USB 有线**三模，nRF52840。电脑上识别为标准 USB 键盘，按键设置保存在踏板里，网页配置一次后不需要任何后台软件。

> 状态：固件已编译、主机测试和网页测试通过；**没有在任何真实硬件上运行过**（全部实物验收项是"未测试"）。

## 目录
| 路径 | 内容 |
|---|---|
| `firmware/common` | 平台无关核心（消抖、按键合成、配置、链路、配对、CP 协议）+ Zephyr 适配（PSA 加密、存储、USB） |
| `firmware/transmitter` | 踏板固件（XIAO nRF52840 / ProMicro nRF52840） |
| `firmware/receiver` | 接收器固件（nRF52840 Dongle / XIAO / ProMicro） |
| `tests/host` | 主机单元测试与丢包仿真（Zig cc 编译），并生成协议测试向量 |
| `protocol` | `PROTOCOL.md` 协议规范、`test-vectors.json` 共享测试向量 |
| `web` | 网页配置器（Vue3 + TS + WebHID，含醒目标注的模拟设备） |
| `hardware` | 接线图、BOM、嘉立创免焊底板（KiCad + Gerber/BOM/CPL）、参数化外壳与 STL |
| `docs` | ADR、构建烧录、硬件、使用说明、测试验收、安全审查、功耗预算、嘉立创下单指南 |
| `scripts` | `env.ps1`、`build-firmware.ps1`、`build-pcb.ps1`、`test-host.ps1`、`package.ps1` |
| `release` | 编译产物（UF2 / DFU zip / hex）、日志、校验和 |

## 快速开始
1. **不会焊接（推荐）**：走嘉立创全贴片底板 + 3D 打印小盒 + 现成工业脚踏开关，见 [`docs/08-嘉立创下单指南.md`](docs/08-嘉立创下单指南.md)。
   **自己焊接**：按 `hardware/BOM.md` 买件，按 `hardware/WIRING.md` 接线。
2. 刷固件：`docs/02-构建与烧录.md`（已编译好的文件在 `release/firmware/`；若贴装 XIAO Sense 用 `SIFA-pedal-xiao-sense.uf2`）。
3. 配对与使用：`docs/04-使用说明.md`。
4. 改键：用 Chrome/Edge 打开网页配置器（`web/README.md`）。

## 自己构建
```powershell
. .\scripts\env.ps1                  # NCS v3.4.3 工具链（D:\Agent\Apps\ncs）
.\scripts\build-firmware.ps1         # 6 个目标（含 XIAO Sense）→ release/firmware
pwsh .\scripts\test-host.ps1         # 主机测试 + 重新生成测试向量
cd web; npm ci; npm test; npm run build
```

## 许可
见 `LICENSE`。
