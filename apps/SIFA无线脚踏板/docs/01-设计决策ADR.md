# 设计决策记录（ADR）

状态说明：以下决策均已落实到代码并完成**编译**验证；凡涉及射频、功耗、实物兼容性的部分**未经实机验证**，见 `05-测试与验收.md`。

---

## ADR-01 芯片与 SDK：nRF52840 + nRF Connect SDK v3.4.3（固定版本）

- **决定**：两端都用 Nordic nRF52840，统一使用 NCS **v3.4.3**（Zephyr 内核、ESB、MPSL、BLE、USB、NVS 同一套）。不混用 Arduino/Bluefruit。
- **理由**：同一颗芯片同时支持专有 2.4G（ESB）、BLE、原生 USB；NCS 提供官方 ESB 库与 MPSL timeslot、`bt_hids`、USBD next 栈、PSA Crypto。
- **版本固定**：`firmware/west.yml` 锁定 `sdk-nrf v3.4.3`；`scripts/env.ps1` 默认找 v3.4.3 工具链。升级 NCS 需重新编译 + 回归 T 用例。
- **备选**：ZMK Dongle（底层 BLE，非专有 ESB，宏/网页定制受限）——只在 ESB 路线受阻时启用；ESP32 + ESP-NOW（功耗、USB 待核）——仅成本/供货受阻时评估。

## ADR-02 板卡与 Bootloader

| 角色 | 板卡目标 | Bootloader / 烧录 | 应用起始 | 产物 |
|---|---|---|---|---|
| 踏板 | `xiao_ble/nrf52840`（Seeed XIAO nRF52840，非 Sense） | Adafruit nRF52 UF2（出厂） | 0x27000 | `SIFA-pedal-xiao.uf2` |
| 踏板 | `promicro_nrf52840/nrf52840/uf2`（SuperMini / nice!nano 克隆） | Adafruit nRF52 UF2（克隆出厂，**须核实**） | 0x26000 | `SIFA-pedal-promicro.uf2` |
| 接收器 | `nrf52840dongle/nrf52840`（PCA10059） | Nordic Open USB DFU bootloader（出厂） | 0x1000（MBR 之后） | `SIFA-receiver-dongle.zip`（nrfutil DFU 包） |
| 接收器（备选） | XIAO / ProMicro 同上 | UF2 | 同上 | `SIFA-receiver-xiao.uf2` / `-promicro.uf2` |

- 产物由 `west build` 生成的 `.uf2`/`.hex`，dongle 由 `nrfutil nrf5sdk-tools pkg generate` 打包，**不是改扩展名**。起始地址已在构建日志中确认（`release/logs/build-*.log`）。
- 所有方式都**不覆盖 Bootloader/MBR/UICR**，刷坏应用后可再次进入 Bootloader 恢复（见 `02-构建与烧录.md` §恢复）。
- NCS 3.4 中 Partition Manager 已弃用：`Kconfig.sysbuild` 设 `PARTITION_MANAGER=n`，分区来自板卡 DTS（UF2/Open bootloader 布局），配置存储使用 DTS 的 `storage_partition`。

## ADR-03 2.4G 链路：ESB，踏板端跑在 MPSL Timeslot 上

- **决定**：踏板用 `CONFIG_ESB_MPSL_TIMESLOT`（NCS 标为实验性），接收器用普通 ESB + `ESB_CLOCK_INIT`（接收器不带蓝牙）。
- **理由**：同一份踏板固件同时包含 BLE 与 ESB。nRF52 上 MPSL 管理时钟（`nrfx_clock_mpsl.c`），`mpsl_lib_uninit` 之后时钟控制不可用，"卸载蓝牙再跑裸 ESB"的路线不可靠；用 timeslot 让 ESB 通过 MPSL 申请射频时间，与官方 `esb_ptx_ble` 示例同一配置。
- **互斥**：虽然 timeslot 允许并发，产品上**一次只运行一种输出路径**（任务书要求），BLE 模式下不初始化 ESB，ESB 模式下不调用 `bt_enable`。
- **风险**：实验性特性；Nordic 文档说明 timeslot 可能增加重传、降低送达率、使重传延时抖动。对策：应用层重传与新鲜度控制（ADR-05），T04/T13 实测。若实测不可接受，替代方案是踏板做两份固件（纯 ESB 版 / BLE 版）分别刷写，代价是切模式要重刷。

## ADR-04 模式切换＝释放后重启

- 模式开关在开机时读取。运行中开关变化（50 ms 稳定后）：中止宏 → 在**旧路径**发送释放全部键（ESB 发 RELEASE_ALL，USB/BLE 发空报告）→ 150 ms 后冷重启进入新模式。
- 新模式里，若踏板处于踩下状态，必须先松开才接受下一次输入（`armed` 标志），不补发切换前的任何输入。
- 真值表（上拉，低有效）：A=1,B=1 → 2.4G（不装开关也是 2.4G）；A=0 → BLE；B=0 → USB；A=0,B=0 → 非法，不输出任何按键（红灯慢闪），USB 配置口仍可用。

## ADR-05 防卡键与不迟到确认

| 机制 | 位置 |
|---|---|
| 默认"按下单击"由**接收器本地**生成 down→50 ms→up；无线只传一次认证过的 TAP 动作，松开包丢失不可能卡键 | `rx_link` + `composer` |
| 按住模式发送完整键状态，按住期间每 150 ms 心跳；接收器 600 ms 无心跳释放全部键 | `pedal_link` / `rx_link` |
| 动作有效期：TAP 300 ms、RELEASE_ALL 2 s，过期丢弃，**绝不迟到补发** | `pedal_link` |
| 应用层 session/seq 去重，ESB 硬件 ACK 丢失导致的重传不会重复执行 | `link.c` replay |
| 踏板重启 → 新 session → 接收器先释放全部键；接收器重启 → RESYNC，旧帧作废 | `rx_link` |
| 输出路径未就绪（2.4G 未配对、BLE 未连接/未加密、USB 未枚举/挂起）时的输入直接丢弃并计数，LED 红闪提示 | 踏板 `main.c` |
| USB 键盘接口每次恢复可用先发空报告 | `sifa_usb.c` |
| 宏只在踏板执行（唯一执行方），只由物理踩下触发，有步数/时长/重复上限，结束/中止必释放 | `engine` + `config` 校验 |

主机测试覆盖：30% 丢包下 1000 次踩踏不重复不乱序、接收器重启 + 重放攻击、按住时断线释放、配置隧道（`tests/host`）。

## ADR-06 配对与密钥

- PAIR 长按 3 s（踏板）/ SW1 长按 3 s 或网页按钮（接收器）打开 30 s 窗口，固定配对地址/信道交换 P-256 公钥，HKDF-SHA256 派生 AES-128-CCM（8 字节 tag）链路密钥；接收器随机选信道和地址。每对设备密钥唯一，无硬编码共享密钥。
- PSA Crypto（nrf_security / CC310）。主机测试用 mock 加密（已在源码注明"不是密码学"），只验证状态机。
- 威胁与残余风险见 `06-安全审查.md`（配对窗口内的主动 MITM、无频率跳变等）。

## ADR-07 配置归属与存储

- **踏板**是唯一持久化配置的一方；接收器只存配对信息和防重放下限，只执行 TAP/STATE 原语。
- 配置块：magic + schema + revision + 字段 + CRC-32；Zephyr Settings（NVS 后端，单条记录原子写入），先写成功再生效；读出校验失败回落默认（单击 Q，0x14）。只在用户保存时写 Flash，不在每次踩踏时写。
- 乐观并发：SET_CONFIG 带 base_revision，冲突返回 `E_CONFLICT`；同 txn 重发不重复写。
- 每次开机写一次 epoch（nonce 唯一性需要），接收器每遇到踏板新 session 写一次下限——都是每次开机量级，远低于 Flash 寿命。

## ADR-08 USB 与 WebHID

- USBD next 栈，两个 HID 接口：启动键盘（受浏览器保护）+ 厂商 HID（Usage Page 0xFF00，64 字节 in/out，WebHID 访问）。板卡默认的 CDC ACM 控制台关闭（避免多出 COM 口、省电）；调试用 `debug.conf` 走硬件 UART。
- 浏览器不能访问受保护的键盘 collection，所以配置走独立接口；网页不参与实时输入。
- **VID/PID**：原型用 pid.codes 的测试 ID `0x1209:0x0001`（踏板）/`0x0002`（接收器）。pid.codes 明确规定测试 PID 不得用于分发的产品；正式发布需向 pid.codes 申请（开源硬件可免费）或使用自有 VID。不得借用他人 VID/PID。
- Web Serial 未采用（少一个 CDC 接口，统一走 Vendor HID）。

## ADR-09 BLE

- NCS `bt_hids`（键盘报告 + 启动协议）+ BAS 电量；Just Works 绑定（踏板无显示/键盘），HID 特征要求加密。连接参数 7.5–15 ms 间隔、peripheral latency 30（空闲省电，按下时下一个间隔即可发送）。
- PAIR 长按 3 s：清除绑定并重新广播。
- BLE 模式下网页配置走 USB 线（踏板 USB 口始终提供配置接口）；**Web Bluetooth 自定义 GATT 配置未实现**，作为后续项（需独立加密服务，与 HID 共存测试 Windows/Chrome 兼容性）。

## ADR-10 电源

- XIAO：P0.14 固定输出低（P0.31 分压采样，若 P0.14 不为低，P0.31 会承受电池全电压）；P0.13 低 = 100 mA 充电（500 mAh 电池约 0.2C）；P0.17 读充电状态。ProMicro：VDDH/5 测电池（克隆板待核实）。
- 低电量：<3.5 V 标记低电量；<3.3 V 且无 USB 供电时停止输出并释放全部键（>3.45 V 恢复），保护电池。
- 关闭未用外设（UART/I2C/SPI/PWM），LED 默认全灭只做短闪。续航数字**均未实测**，见 `07-功耗预算.md`。
