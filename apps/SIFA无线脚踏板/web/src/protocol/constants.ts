/**
 * SIFA Wireless 配置协议与配置模型常量定义
 * 严格对齐 protocol/PROTOCOL.md 与 firmware/common/include/sifa/{cp.h,cp_payload.h,config.h,hid.h}
 */

export const USB_VENDOR_ID = 0x1209;
export const USB_USAGE_PAGE = 0xff00;
export const USB_REPORT_SIZE = 64;

export const CP_MAGIC = 0xc5;
export const CP_VERSION = 1;
export const CP_HEADER_SIZE = 9;
export const CP_MAX_PAYLOAD = 256;
export const CP_MAX_FRAME = CP_HEADER_SIZE + CP_MAX_PAYLOAD + 2; // 267
export const CP_RESP_FLAG = 0x80;

export const CP_TARGET_SELF = 0;
export const CP_TARGET_PEDAL = 1;

/** 确认字 "RSET"（小端 uint32: 0x54455352） */
export const CP_CONFIRM_MAGIC = 0x54455352;

export const CpCmd = {
  HELLO: 0x01,
  GET_CONFIG: 0x02,
  SET_CONFIG: 0x03,
  GET_STATUS: 0x04,
  GET_DIAG: 0x05,
  RESET_CONFIG: 0x06,
  PAIR_START: 0x07,
  UNPAIR: 0x08,
  RELEASE_ALL: 0x09,
  REBOOT: 0x0a,
} as const;
export type CpCmdCode = (typeof CpCmd)[keyof typeof CpCmd];

export const CpStatus = {
  OK: 0,
  E_FRAME: 1,
  E_UNKNOWN_CMD: 2,
  E_PARAM: 3,
  E_CONFLICT: 4,
  E_BUSY: 5,
  E_NOT_PAIRED: 6,
  E_PEDAL_TIMEOUT: 7,
  E_STORAGE: 8,
  E_CONFIRM: 9,
  E_TOO_LARGE: 10,
  E_VERSION: 11,
  E_UNSUPPORTED: 12,
} as const;
export type CpStatusCode = (typeof CpStatus)[keyof typeof CpStatus];

export const CP_STATUS_MESSAGES: Record<number, string> = {
  [CpStatus.OK]: '成功',
  [CpStatus.E_FRAME]: '帧格式或 CRC 校验错误',
  [CpStatus.E_UNKNOWN_CMD]: '设备不支持该命令',
  [CpStatus.E_PARAM]: '参数非法',
  [CpStatus.E_CONFLICT]: '设备上的配置已被修改，请重新读取',
  [CpStatus.E_BUSY]: '设备忙，请稍后重试',
  [CpStatus.E_NOT_PAIRED]: '接收器尚未配对踏板',
  [CpStatus.E_PEDAL_TIMEOUT]: '踏板未响应（可能已休眠、关机或离开范围）',
  [CpStatus.E_STORAGE]: '设备存储写入失败（旧配置仍有效）',
  [CpStatus.E_CONFIRM]: '缺少危险操作确认字',
  [CpStatus.E_TOO_LARGE]: '数据载荷超长',
  [CpStatus.E_VERSION]: '协议版本不匹配',
  [CpStatus.E_UNSUPPORTED]: '当前设备或当前通道不支持此操作',
};

export const DeviceRole = {
  PEDAL: 1,
  RECEIVER: 2,
} as const;
export type DeviceRoleCode = (typeof DeviceRole)[keyof typeof DeviceRole];

export const CapBits = {
  ESB: 0x0001,
  BLE: 0x0002,
  USB_HID: 0x0004,
  BATTERY: 0x0008,
  MACRO: 0x0010,
  FORWARD: 0x0020,
} as const;

export const BoardId = {
  UNKNOWN: 0,
  XIAO: 1,
  PROMICRO: 2,
  DONGLE: 3,
} as const;

export const BOARD_NAMES: Record<number, string> = {
  [BoardId.UNKNOWN]: '未知板卡',
  [BoardId.XIAO]: 'Seeed XIAO nRF52840',
  [BoardId.PROMICRO]: 'ProMicro nRF52840',
  [BoardId.DONGLE]: 'nRF52840 Dongle',
};

export const OutputMode = {
  ESB: 0,
  BLE: 1,
  USB: 2,
  INVALID: 3,
  NA: 0xff,
} as const;

export const OUTPUT_MODE_NAMES: Record<number, string> = {
  [OutputMode.ESB]: '2.4G (ESB)',
  [OutputMode.BLE]: '蓝牙 (BLE)',
  [OutputMode.USB]: 'USB 有线',
  [OutputMode.INVALID]: '开关档位非法',
  [OutputMode.NA]: '不适用（接收器）',
};

export const LinkState = {
  DOWN: 0,
  READY: 1,
  SECURE: 2,
} as const;

export const LINK_STATE_NAMES: Record<number, string> = {
  [LinkState.DOWN]: '未就绪',
  [LinkState.READY]: '已就绪',
  [LinkState.SECURE]: '已加密连接',
};

export const HELLO_PAYLOAD_LEN = 32;
export const PEDAL_STATUS_LEN = 24;
export const RECEIVER_STATUS_LEN = 32;
export const DIAG_MAX_COUNTERS = 16;

export const CHUNK_FIRST = 0x80;
export const CHUNK_LAST = 0x40;
export const CHUNK_IDX_MASK = 0x3f;

export const PEDAL_STATUS_FLAGS = {
  CONFIG_WINDOW: 0x01,
  PAIRING: 0x02,
  LOW_BATTERY: 0x04,
} as const;

export const RECEIVER_STATUS_FLAGS = {
  PAIRING: 0x01,
  FWD_BUSY: 0x02,
  USB_READY: 0x04,
} as const;

export const POWER_FLAGS = {
  CHARGING: 0x01,
  USB_PRESENT: 0x02,
} as const;

/* ---- 配置块常量（schema 1）---- */
export const CFG_MAGIC = 0x31434653; // "SFC1" 小端
export const CFG_SCHEMA_VERSION = 1;
export const CFG_HEADER_SIZE = 19;
export const CFG_STEP_SIZE = 4;
export const MACRO_MAX_STEPS = 32;
export const CFG_MAX_SIZE = CFG_HEADER_SIZE + MACRO_MAX_STEPS * CFG_STEP_SIZE + 4; // 151

export const DEBOUNCE_MIN_MS = 2;
export const DEBOUNCE_MAX_MS = 30;
export const DEBOUNCE_DEF_MS = 10;

export const PULSE_MIN_MS = 20;
export const PULSE_MAX_MS = 200;
export const PULSE_DEF_MS = 50;

export const MACRO_MAX_REPEAT = 5;
export const MACRO_MAX_WAIT_MS = 5000;
export const MACRO_MAX_TOTAL_MS = 10000;
export const TAP_GAP_MS = 10;

export const CFG_FLAG_STRICT_DEBOUNCE = 0x01;
export const CFG_FLAGS_MASK = 0x01;

export const TriggerMode = {
  TAP_ON_PRESS: 0,
  HOLD: 1,
  TAP_ON_RELEASE: 2,
  MACRO: 3,
} as const;
export type TriggerModeCode = (typeof TriggerMode)[keyof typeof TriggerMode];

export const TRIGGER_MODE_LABELS: Record<number, string> = {
  [TriggerMode.TAP_ON_PRESS]: '按下单击',
  [TriggerMode.HOLD]: '按住跟随',
  [TriggerMode.TAP_ON_RELEASE]: '松开单击',
  [TriggerMode.MACRO]: '多步骤宏',
};

export const PowerProfile = {
  GAME: 0,
  ECO: 1,
} as const;
export type PowerProfileCode = (typeof PowerProfile)[keyof typeof PowerProfile];

export const POWER_PROFILE_LABELS: Record<number, string> = {
  [PowerProfile.GAME]: '游戏优先（1 秒轮询）',
  [PowerProfile.ECO]: '省电模式（5 秒轮询）',
};

export const MacroStepOp = {
  PRESS: 1,
  RELEASE: 2,
  TAP: 3,
  WAIT: 4,
  RELEASE_ALL: 5,
} as const;
export type MacroStepOpCode = (typeof MacroStepOp)[keyof typeof MacroStepOp];

export const MACRO_STEP_LABELS: Record<number, string> = {
  [MacroStepOp.PRESS]: '按住按键',
  [MacroStepOp.RELEASE]: '松开按键',
  [MacroStepOp.TAP]: '短按按键',
  [MacroStepOp.WAIT]: '等待延时',
  [MacroStepOp.RELEASE_ALL]: '释放全部键',
};

/** 配置错误码（与 C 端 sifa_cfg_err_t 严格一致） */
export const CfgErr = {
  OK: 0,
  SIZE: 1,
  MAGIC: 2,
  SCHEMA: 3,
  CRC: 4,
  FLAGS: 5,
  TRIGGER: 6,
  DEBOUNCE: 7,
  PULSE: 8,
  KEY: 9,
  POWER: 10,
  REPEAT: 11,
  MACRO_LEN: 12,
  MACRO_STEP: 13,
  MACRO_TIME: 14,
  MACRO_KEYS: 15,
} as const;
export type CfgErrCode = (typeof CfgErr)[keyof typeof CfgErr];

export const CFG_ERR_NAMES: readonly string[] = [
  'ok',
  'size',
  'magic',
  'schema',
  'crc',
  'flags',
  'trigger',
  'debounce',
  'pulse',
  'key',
  'power',
  'repeat',
  'macro_len',
  'macro_step',
  'macro_time',
  'macro_keys',
];

export const CFG_ERR_MESSAGES: Record<number, string> = {
  [CfgErr.OK]: '校验通过',
  [CfgErr.SIZE]: '配置数据长度非法',
  [CfgErr.MAGIC]: '配置魔数不匹配',
  [CfgErr.SCHEMA]: '不支持的配置版本（schema）',
  [CfgErr.CRC]: '配置 CRC32 校验失败',
  [CfgErr.FLAGS]: '配置标志位包含不支持的位',
  [CfgErr.TRIGGER]: '触发模式非法',
  [CfgErr.DEBOUNCE]: `消抖时间必须在 ${DEBOUNCE_MIN_MS}–${DEBOUNCE_MAX_MS} ms 之间`,
  [CfgErr.PULSE]: `脉冲时间必须在 ${PULSE_MIN_MS}–${PULSE_MAX_MS} ms 之间`,
  [CfgErr.KEY]: '必须设置有效的 HID 按键（0x04–0xA4）或至少一个修饰键',
  [CfgErr.POWER]: '省电策略非法',
  [CfgErr.REPEAT]: `宏重复次数必须在 1–${MACRO_MAX_REPEAT} 之间`,
  [CfgErr.MACRO_LEN]: `宏模式至少需要 1 个步骤，且最多 ${MACRO_MAX_STEPS} 步`,
  [CfgErr.MACRO_STEP]: '宏步骤参数非法（请检查操作类型、按键和等待时间 1–5000 ms）',
  [CfgErr.MACRO_TIME]: `宏单次与重复总时长不得超过 ${MACRO_MAX_TOTAL_MS} ms（10 秒）`,
  [CfgErr.MACRO_KEYS]: '任意时刻同时按住的普通键不得超过 6 个',
};

export interface DiagCounterMeta {
  key: string;
  label: string;
  description: string;
}

/** 踏板诊断计数器顺序（PROTOCOL.md §5.4） */
export const PEDAL_DIAG_COUNTERS: readonly DiagCounterMeta[] = [
  { key: 'presses', label: 'presses（有效踩踏）', description: '消抖后确认的踩踏次数' },
  { key: 'actions', label: 'actions（生成动作）', description: '生成的触发/状态动作总数' },
  { key: 'tx_ok', label: 'tx_ok（发送成功）', description: '无线/链路发送成功计数' },
  { key: 'tx_fail', label: 'tx_fail（发送失败）', description: '无线发送失败或超限重传计数' },
  { key: 'expired', label: 'expired（过期丢弃）', description: '超时过期被丢弃的动作（不补发）' },
  { key: 'resync', label: 'resync（会话重同步）', description: '收到 RESYNC 切换会话次数' },
  { key: 'dl_auth_fail', label: 'dl_auth_fail（下行认证失败）', description: '下行帧认证校验失败次数' },
  { key: 'dl_dup', label: 'dl_dup（下行重复）', description: '下行重复帧被丢弃次数' },
  { key: 'dropped_not_ready', label: 'dropped_not_ready（未就绪丢弃）', description: '输出路径未就绪时丢弃的输入次数' },
  { key: 'epoch', label: 'epoch（重启纪元）', description: '踏板累计持久化开机纪元号' },
  { key: 'cfg_saves', label: 'cfg_saves（配置写入）', description: 'Flash 配置写入成功次数' },
];

/** 接收器诊断计数器顺序（PROTOCOL.md §5.4） */
export const RECEIVER_DIAG_COUNTERS: readonly DiagCounterMeta[] = [
  { key: 'rx_ok', label: 'rx_ok（接收认证成功）', description: '通过认证的新鲜无线帧总数' },
  { key: 'auth_fail', label: 'auth_fail（认证失败）', description: 'AES-CCM 认证标签校验失败次数' },
  { key: 'foreign', label: 'foreign（非配对设备）', description: '来自非本机配对设备 ID 的帧数' },
  { key: 'dup', label: 'dup（重复帧）', description: '同 session 内重复序号帧数' },
  { key: 'stale', label: 'stale（陈旧重放）', description: '低于有效 session/seq 下限的陈旧帧数' },
  { key: 'resync_sent', label: 'resync_sent（发送重同步）', description: '向踏板回复 RESYNC 控制帧次数' },
  { key: 'hold_timeouts', label: 'hold_timeouts（按住心跳超时）', description: '按住模式超时自动释放全部键次数' },
  { key: 'taps', label: 'taps（本地短按生成）', description: '接收器本地生成的 TAP 脉冲次数' },
  { key: 'tap_overflow', label: 'tap_overflow（短按队列溢出）', description: 'TAP 执行队列满导致的丢弃次数' },
  { key: 'usb_drops', label: 'usb_drops（USB 报告丢弃）', description: 'USB HID 报告未能入队/未就绪丢弃次数' },
  { key: 'fwd_timeouts', label: 'fwd_timeouts（转发踏板超时）', description: '等待踏板应答超过 30 秒的转发次数' },
];
