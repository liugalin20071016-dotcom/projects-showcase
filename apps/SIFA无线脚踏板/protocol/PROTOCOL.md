# SIFA Wireless 协议规范 v1

本文件是规范性文档。C 实现在 `firmware/common`，网页实现在 `web/src/protocol`，两边都用
`protocol/test-vectors.json`（由 `tests/host/gen_vectors.c` 从固件代码生成，`scripts/test-host.ps1` 每次重新生成）核对字节。

所有多字节整数一律 **小端**，逐字段编解码，不直接拷贝 C 结构体。

---

## 1. 总体

| 层 | 用途 | 载体 |
|---|---|---|
| CP（配置协议） | 网页 ↔ 设备的请求/应答 | USB 厂商 HID 64 字节报告；或经接收器 ESB 隧道转给踏板 |
| ESB 链路帧 | 踏板 ↔ 接收器的按键动作、状态、轮询、配置隧道 | ESB DPL，2 Mbps，AES-128-CCM |
| 配对 | 首次建立链路密钥和射频参数 | ESB，固定配对地址/信道 |

角色：`1 = 踏板 (pedal)`，`2 = 接收器 (receiver)`。

---

## 2. USB 标识与 WebHID

| 项 | 值 |
|---|---|
| VID | `0x1209`（pid.codes） |
| PID | 踏板 `0x0001`，接收器 `0x0002`（pid.codes 的**测试 PID**，仅限原型；正式分发需申请自己的 PID，见 docs/ADR） |
| 接口 0 | 启动协议键盘（8 字节输入报告），浏览器视为受保护 collection，WebHID 不可访问 |
| 接口 1 | 厂商 HID：Usage Page `0xFF00`，Usage `0x01`，**无 Report ID**，输入/输出报告各 64 字节 |

WebHID 过滤器：`{ vendorId: 0x1209, usagePage: 0xFF00 }`。发送用 `device.sendReport(0, data64)`，接收监听 `inputreport`（`reportId == 0`）。

---

## 3. 分片（chunk）

一个 CP 帧被切成若干块，每块放进一个 64 字节报告（不足补 0）：

```
byte 0  flags   bit7 FIRST（第 0 块），bit6 LAST（最后一块），bit0-5 块序号 idx（0..63）
byte 1  n       本块数据长度（64 字节报告里最多 62）
byte 2.. data   n 字节
```

接收方规则（`sifa_reasm_push`）：FIRST 块（idx 必须为 0）开始新帧并丢弃未完成的旧帧；
后续块 idx 必须连续；与上一块 idx 相同视为重复，忽略；其它乱序 → 丢弃整帧；LAST 块完成。
ESB 隧道里同样格式，只是每块数据最多 56 字节。

---

## 4. CP 帧

```
0   u8   magic 0xC5
1   u8   version 1
2   u8   cmd（应答 = cmd | 0x80）
3   u8   target  0 = 直连设备本身，1 = 经接收器转给已配对踏板
4   u16  txn     事务号（应答原样带回）
6   u8   status  请求中为 0；应答见 §4.2
7   u16  n       payload 长度（≤ 256）
9   n    payload
9+n u16  CRC-16/CCITT-FALSE（poly 0x1021，init 0xFFFF，不反射，无异或），覆盖字节 0..8+n
```

校验值：CRC-16("123456789") = `0x29B1`，CRC-32("123456789") = `0xCBF43926`。

收到 CRC 错 / 长度不符但头部可读的帧：设备回 `status = 1 (E_FRAME)`，带原 txn、payload 为空。
版本不符回 `11 (E_VERSION)`。cmd 带 0x80 的帧永远不会被当成请求执行。

### 4.1 命令

| cmd | 名称 | 请求 payload | 成功应答 payload | 说明 |
|---|---|---|---|---|
| 0x01 | HELLO | — | 32 字节，§5.1 | |
| 0x02 | GET_CONFIG | — | 配置块，§6 | 仅踏板 |
| 0x03 | SET_CONFIG | u32 base_revision + 配置块 | u32 new_revision | 仅踏板，见 §4.3 |
| 0x04 | GET_STATUS | — | 踏板 24 字节 §5.2 / 接收器 32 字节 §5.3 | |
| 0x05 | GET_DIAG | — | u8 count + count×u32，§5.4 | |
| 0x06 | RESET_CONFIG | u32 `0x54455352`（"RSET"） | u32 new_revision | 仅踏板，恢复默认（单击 Q） |
| 0x07 | PAIR_START | — | u8 窗口秒数（30） | 接收器：打开 2.4G 配对窗口；踏板（仅 USB 直连）：ESB 模式开始配对，BLE 模式清除绑定重新广播 |
| 0x08 | UNPAIR | u32 "RSET" | — | 清除配对 |
| 0x09 | RELEASE_ALL | — | — | 立即释放所有键、中止宏 |
| 0x0A | REBOOT | u32 "RSET" | — | 应答发出约 300 ms 后重启 |

### 4.2 status 错误码

| 值 | 名称 | 含义 |
|---|---|---|
| 0 | OK | |
| 1 | E_FRAME | 帧损坏（CRC/长度） |
| 2 | E_UNKNOWN_CMD | 未知命令 |
| 3 | E_PARAM | 参数非法；SET_CONFIG 时 payload = u8 配置错误码（§6.3） |
| 4 | E_CONFLICT | 配置已被别处修改；payload = u32 当前 revision |
| 5 | E_BUSY | 设备忙（接收器正在转发上一个请求 / 已在配对） |
| 6 | E_NOT_PAIRED | 接收器尚未配对踏板 |
| 7 | E_PEDAL_TIMEOUT | 接收器 30 s 内没等到踏板应答（踏板关机/离开范围） |
| 8 | E_STORAGE | Flash 写入失败（旧配置仍有效）；payload = u32 当前 revision |
| 9 | E_CONFIRM | 缺少确认字 "RSET" |
| 10 | E_TOO_LARGE | payload 超长 |
| 11 | E_VERSION | 协议版本不符 |
| 12 | E_UNSUPPORTED | 此设备/此通道不支持该命令（如经 2.4G 隧道发 PAIR_START，或对接收器发 GET_CONFIG） |

### 4.3 SET_CONFIG 事务语义

- 配置归属：**踏板**是唯一持久化配置的一方；接收器不存配置，只执行收到的 tap/state 原语。宏只在踏板上执行，不会在两端重复执行。
- 乐观并发：请求带编辑起点 `base_revision`。若 ≠ 设备当前 revision → `E_CONFLICT` + 当前 revision，网页应提示"设备上的配置已被修改，请重新读取"。
- 设备忽略配置块里的 revision 字段，成功时把 revision 设为 `当前 + 1`，**先写 Flash 成功**后才生效，并回 new_revision。写失败回 `E_STORAGE`，旧配置继续生效。
- 重发去重：与上一次成功 SET_CONFIG 的 txn 相同且 payload 完全相同 → 不再写 Flash，直接回原结果。网页重试时必须复用 txn。
- RESET_CONFIG 也使 revision +1，所以其它窗口里的旧编辑会冲突。
- **无线 ACK 不代表写入成功**：只有收到 SET_CONFIG 的 OK 应答才算"已保存"。

### 4.4 经接收器访问踏板（target = 1）

- 网页把 target=1 的请求发给接收器。接收器：未配对 → 立即 `E_NOT_PAIRED`；正在转发上一个请求 → `E_BUSY`；否则排队，置"配置窗口"标志，等踏板下一次上行（ESB 接收器无法主动唤醒踏板）时把请求分片放进 ACK 载荷。
- 踏板平时每 1 s（游戏优先）或 5 s（省电）轮询一次；收到配置窗口标志或下行数据后 60 s 内改为每 100 ms 轮询。踩一下踏板或短按 PAIR 也会立即上行。
- 踏板的应答（target=1）由接收器**原样**转发给网页。30 s 无应答 → 接收器自己回 `E_PEDAL_TIMEOUT`。
- 网页 UI 状态：发出后 >1.5 s 未答显示"等待踏板唤醒（踩一下踏板或短按 PAIR 键）"；有应答显示结果；超时显示"踏板未响应"。
- 每个接收器同一时间只处理一个转发请求，网页需串行发送。

---

## 5. 应答 payload 布局

### 5.1 HELLO（32 字节）

| 偏移 | 类型 | 字段 |
|---|---|---|
| 0 | u8 | CP 版本（1） |
| 1 | u8 | 角色 1 踏板 / 2 接收器 |
| 2 | u16 | 能力位：0x01 ESB，0x02 BLE，0x04 USB HID，0x08 电池，0x10 宏，0x20 可转发踏板 |
| 4 | u8×3 | 固件版本 major, minor, patch |
| 7 | u8 | 板卡 0 未知 / 1 XIAO nRF52840 / 2 ProMicro nRF52840 / 3 nRF52840 Dongle |
| 8 | u32 | 设备 ID（FICR DEVICEID 低 32 位） |
| 12 | u8 | 配置 schema 版本（1） |
| 13 | u8 | 当前输出模式 0 2.4G / 1 BLE / 2 USB / 3 开关非法 / 0xFF 不适用（接收器） |
| 14 | u16 | 最大 CP payload（256） |
| 16 | u8 | ESB 链路协议版本（1） |
| 17..31 | | 保留，0 |

### 5.2 GET_STATUS 踏板（24 字节）

| 偏移 | 类型 | 字段 |
|---|---|---|
| 0 | u16 | 电池电压 mV，`0xFFFF` = 未知 |
| 2 | u8 | 电量估算 %，`0xFF` = 未知（按通用锂电曲线估算，非精确） |
| 3 | u8 | bit0 充电中，bit1 USB 供电 |
| 4 | u8 | 输出模式（同 HELLO） |
| 5 | u8 | 链路状态 0 未就绪（未配对/广播中/USB 未枚举）/ 1 就绪 / 2 BLE 已加密 |
| 6 | u8 | 踏板当前是否踩下（消抖后） |
| 7 | u8 | bit0 配置窗口中，bit1 正在配对，bit2 电量低 |
| 8 | u32 | 配置 revision |
| 12 | u32 | 本次开机踩踏次数 |
| 16 | u32 | 开机秒数 |
| 20 | u32 | 保留 |

### 5.3 GET_STATUS 接收器（32 字节）

| 偏移 | 类型 | 字段 |
|---|---|---|
| 0 | u8 | 已配对 |
| 1 | u8 | 本次开机是否收到过踏板状态 |
| 2 | u8 | bit0 配对窗口开着，bit1 正在转发，bit2 USB 键盘就绪 |
| 3 | u8 | RF 信道（2400+n MHz） |
| 4 | u32 | 踏板 ID |
| 8 | u32 | 距最后一个认证帧的 ms，`0xFFFFFFFF` = 从未 |
| 12 | u16 | 踏板最近上报的电池 mV（0xFFFF 未知） |
| 14 | u8 | 踏板电量 %（0xFF 未知） |
| 15 | u8 | 踏板供电标志（同 5.2 偏移 3） |
| 16 | u32 | 踏板配置 revision |
| 20 | u32 | 踏板踩踏次数 |
| 24 | u32 | 接收器开机秒数 |
| 28 | u32 | 距最后一次踏板状态上报的 ms，`0xFFFFFFFF` = 从未 |

网页须用偏移 1/28 判断踏板数据是否过期：过期或从未上报时显示"未知 / 上次更新时间"，不得显示伪造的读数。

### 5.4 GET_DIAG 计数器顺序

踏板：presses, actions, tx_ok, tx_fail, expired（过期丢弃的动作）, resync, dl_auth_fail, dl_dup, dropped_not_ready（输出路径未就绪时丢弃的输入）, epoch, cfg_saves。

接收器：rx_ok, auth_fail, foreign, dup, stale, resync_sent, hold_timeouts, taps, tap_overflow, usb_drops, fwd_timeouts。

---

## 6. 配置块（schema 1）

```
0   u32  magic 0x31434653 ("SFC1")
4   u8   schema 1
5   u8   flags      bit0 严格消抖（按下沿也要求稳定，增加延迟）
6   u32  revision
10  u8   trigger_mode  0 按下单击(默认) 1 按住跟随 2 松开单击 3 宏
11  u8   debounce_ms   2..30，默认 10
12  u16  pulse_ms      20..200，默认 50（单击按下时长，也用于宏里的 TAP）
14  u8   key_mods      修饰键位：01 LCtrl 02 LShift 04 LAlt 08 LGui 10 RCtrl 20 RShift 40 RAlt 80 RGui
15  u8   key_usage     HID Keyboard 页 usage 0x04..0xA4（Q = 0x14），0 = 仅修饰键
16  u8   power_profile 0 游戏优先（1 s 轮询） 1 省电（5 s）
17  u8   macro_repeat  1..5
18  u8   macro_len     0..32
19  4×n  步骤：u8 op, u8 mods, u16 value
19+4n u32 CRC-32/ISO-HDLC（zlib）覆盖之前所有字节
```

宏步骤 op：1 PRESS（按住 mods+usage），2 RELEASE，3 TAP（按 pulse_ms 后松开，再间隔 10 ms），4 WAIT（value = 1..5000 ms，mods 必须 0），5 RELEASE_ALL（mods/value 必须 0）。键操作的 value 高字节必须 0。

### 6.1 校验规则

- 非宏模式：`key_usage` ∈ 0x04..0xA4，或 `key_usage == 0 且 key_mods != 0`。
- 宏模式：macro_len ≥ 1；单次执行时长 =Σ(WAIT) + Σ(TAP)×(pulse_ms+10)，乘以 macro_repeat 后 ≤ 10000 ms；任何时刻同时按住的普通键 ≤ 6。
- 宏只能由一次物理踩下触发，执行中再次踩下被忽略；无循环、无定时触发。宏结束、中止、切换模式、断线时一律释放全部按键。

### 6.2 JSON 导入导出格式（网页用）

```json
{ "format": "sifa-wireless-config", "schema": 1,
  "config": { "flags":0, "triggerMode":0, "debounceMs":10, "pulseMs":50, "keyMods":0,
              "keyUsage":20, "powerProfile":0, "macroRepeat":1, "macro":[{"op":3,"mods":0,"value":20}] } }
```
导入时按 §6.1 完整校验，revision 不导入（由设备决定）。

### 6.3 配置错误码（E_PARAM 的 payload）

0 ok, 1 size, 2 magic, 3 schema, 4 crc, 5 flags, 6 trigger, 7 debounce, 8 pulse, 9 key, 10 power, 11 repeat, 12 macro_len, 13 macro_step, 14 macro_time, 15 macro_keys。

---

## 7. ESB 链路帧（踏板 ↔ 接收器）

射频：ESB DPL，2 Mbps，CRC16，地址 4 字节 base + 1 字节 prefix（数据 prefix 0x3C），信道由接收器配对时从 {24,25,49,50,75,77,79} 随机选（避开 Wi-Fi 1/6/11 主瓣），每次配对生成随机 base 地址。踏板 +4 dBm，最多重传 8 次，间隔 400 µs。PRX 只能在 ACK 里捎带下行数据。

```
0    u8   version 1
1    u8   type（bit7 = 明文，仅配对）
2    u32  pedal device id
6    u32  session（下行帧回显踏板的 session）
10   u32  seq（发送方在该 session 内的序号，严格递增）
14   u8   payload 长度 n（加密帧 ≤ 73）
15   n    payload（AES-128-CCM 密文）
15+n 8    CCM tag（加密帧）
```
AAD = 字节 0..14；nonce(13) = dev_id ‖ session ‖ seq ‖ dir（dir 0 上行 / 1 下行 / 2 RESYNC）。

| type | 方向 | payload |
|---|---|---|
| 0x01 TAP | 上 | mods, usage, u16 pulse_ms — 接收器本地生成按下/松开，无线丢包不会卡键 |
| 0x02 STATE | 上 | mods, keys[6] — 按住模式的完整状态；按住期间每 150 ms 重发（心跳） |
| 0x03 POLL | 上 | u32 已收到的下行 seq, u16 mV, u8 %, u8 供电标志, u32 配置 revision, u32 踩踏次数 |
| 0x04 CP_UP | 上 | u32 已收到的下行 seq + 分片 |
| 0x05 RELEASE_ALL | 上 | — |
| 0x06 PAIR_CONFIRM | 上 | u32 rx_id, u32 pedal_id（配对密钥加密，session 0） |
| 0x41 CP_DOWN | 下 | 分片 |
| 0x42 CTRL | 下 | u8 flags（bit0 进入配置窗口） |
| 0x43 PAIR_DONE | 下 | u32 rx_id（session 0） |
| 0x44 RESYNC | 下 | u32 接收器持久化的 session 下限（dir 2） |
| 0x81 PAIR_REQ | 上，明文 | 踏板 P-256 公钥（65 字节非压缩） |
| 0x82 PAIR_RESP | 下，明文 | 接收器公钥 65 + u32 rx_id + u8 信道 + 地址[4] |

### 7.1 新鲜度、去重、防重放

- 踏板每次开机 epoch+1 并写 Flash，session = epoch<<16 | sub，同一密钥下 (session, seq) 永不重复 → nonce 唯一。
- 接收器只接受当前 live session 中 seq 更大的帧；重传（seq 不变）只 ACK 不执行；更新的 session 视为踏板重启：先释放所有键，并持久化 session 下限。接收器重启后没有 live session，对任何帧回认证过的 RESYNC，踏板换一个高于下限的新 session 重新封装 → 重放旧录音无效。
- 动作有效期：TAP 300 ms、RELEASE_ALL 2 s 内送不到就丢弃，**绝不迟到补发**。
- 按住模式：接收器 600 ms 收不到有效 STATE 心跳就释放全部键。
- 应用层"已执行"由 seq/session 去重保证；ESB 硬件 ACK 只表示收到。

### 7.2 配对

见 `firmware/common/include/sifa/pair.h` 顶部注释。配对地址 "SIFA"、prefix 0x50、信道 80。
链路密钥 = HKDF-SHA256(IKM = ECDH 共享 x 坐标, salt = "SIFA-PAIR-v1", info = 踏板公钥 ‖ 接收器公钥 ‖ pedal_id ‖ rx_id) 的前 16 字节。
接收器验证 PAIR_CONFIRM 后提交（写 Flash），踏板收到 PAIR_DONE 后提交。一个配对窗口内只接受第一个踏板。
