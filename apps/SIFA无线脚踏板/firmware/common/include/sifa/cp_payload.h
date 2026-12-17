/*
 * SIFA Wireless - configuration protocol payload layouts (little endian, byte offsets).
 * Normative description: protocol/PROTOCOL.md section 4. Keep web/src/protocol in sync.
 */
#ifndef SIFA_CP_PAYLOAD_H
#define SIFA_CP_PAYLOAD_H

#include <stdint.h>

/* firmware version (single source for both firmwares, also in HELLO) */
#define SIFA_FW_MAJOR 0
#define SIFA_FW_MINOR 9
#define SIFA_FW_PATCH 0

/* board ids reported in HELLO */
#define SIFA_BOARD_UNKNOWN  0
#define SIFA_BOARD_XIAO     1
#define SIFA_BOARD_PROMICRO 2
#define SIFA_BOARD_DONGLE   3

/* output modes (pedal) */
#define SIFA_MODE_ESB     0
#define SIFA_MODE_BLE     1
#define SIFA_MODE_USB     2
#define SIFA_MODE_INVALID 3
#define SIFA_MODE_NA      0xFF /* receiver */

/* HELLO response (SIFA_CP_HELLO_LEN = 32 bytes) */
#define SIFA_HELLO_CP_VERSION 0  /* u8 */
#define SIFA_HELLO_ROLE       1  /* u8 SIFA_ROLE_* */
#define SIFA_HELLO_CAPS       2  /* u16 SIFA_CAP_* */
#define SIFA_HELLO_FW         4  /* u8 major, minor, patch */
#define SIFA_HELLO_BOARD      7  /* u8 SIFA_BOARD_* */
#define SIFA_HELLO_DEV_ID     8  /* u32 */
#define SIFA_HELLO_CFG_SCHEMA 12 /* u8 */
#define SIFA_HELLO_MODE       13 /* u8 SIFA_MODE_* */
#define SIFA_HELLO_MAX_PAYLOAD 14 /* u16 */
#define SIFA_HELLO_LINK_VER   16 /* u8 */

/* GET_STATUS response, pedal (24 bytes) */
#define SIFA_PST_LEN          24
#define SIFA_PST_BATT_MV      0  /* u16, 0xFFFF unknown */
#define SIFA_PST_BATT_PCT     2  /* u8, 0xFF unknown */
#define SIFA_PST_POWER        3  /* u8 bit0 charging, bit1 usb power present */
#define SIFA_PST_MODE         4  /* u8 SIFA_MODE_* */
#define SIFA_PST_LINK         5  /* u8 SIFA_LINK_ST_* */
#define SIFA_PST_PEDAL        6  /* u8 1 = pedal pressed (debounced) */
#define SIFA_PST_FLAGS        7  /* u8 SIFA_PST_F_* */
#define SIFA_PST_CFG_REV      8  /* u32 */
#define SIFA_PST_PRESSES      12 /* u32 */
#define SIFA_PST_UPTIME       16 /* u32 seconds */

#define SIFA_PST_F_CONFIG_WINDOW 0x01
#define SIFA_PST_F_PAIRING       0x02
#define SIFA_PST_F_LOW_BATTERY   0x04

#define SIFA_LINK_ST_DOWN   0 /* ESB unpaired / BLE advertising / USB not configured */
#define SIFA_LINK_ST_READY  1 /* ESB paired / BLE connected / USB configured */
#define SIFA_LINK_ST_SECURE 2 /* BLE encrypted + notifications on */

/* GET_STATUS response, receiver (32 bytes) */
#define SIFA_RST_LEN          32
#define SIFA_RST_PAIRED       0  /* u8 */
#define SIFA_RST_PEDAL_SEEN   1  /* u8 1 = at least one authenticated status since boot */
#define SIFA_RST_FLAGS        2  /* u8 SIFA_RST_F_* */
#define SIFA_RST_CHANNEL      3  /* u8 RF channel (2400 + n MHz) */
#define SIFA_RST_PEDAL_ID     4  /* u32 */
#define SIFA_RST_AGE_MS       8  /* u32 ms since last authenticated frame, 0xFFFFFFFF never */
#define SIFA_RST_BATT_MV      12 /* u16 last reported by pedal */
#define SIFA_RST_BATT_PCT     14 /* u8 */
#define SIFA_RST_POWER        15 /* u8 */
#define SIFA_RST_CFG_REV      16 /* u32 */
#define SIFA_RST_PRESSES      20 /* u32 */
#define SIFA_RST_UPTIME       24 /* u32 seconds */
#define SIFA_RST_STATUS_AGE   28 /* u32 ms since last pedal status poll, 0xFFFFFFFF never */

#define SIFA_RST_F_PAIRING     0x01
#define SIFA_RST_F_FWD_BUSY    0x02
#define SIFA_RST_F_USB_READY   0x04

/* GET_DIAG response: u8 count, then count x u32. Index meaning per role: */
enum {
	SIFA_PDIAG_PRESSES = 0,
	SIFA_PDIAG_ACTIONS,
	SIFA_PDIAG_TX_OK,
	SIFA_PDIAG_TX_FAIL,
	SIFA_PDIAG_EXPIRED,
	SIFA_PDIAG_RESYNC,
	SIFA_PDIAG_DL_AUTH_FAIL,
	SIFA_PDIAG_DL_DUP,
	SIFA_PDIAG_DROPPED_NOT_READY, /* inputs dropped because the output path was not ready */
	SIFA_PDIAG_EPOCH,
	SIFA_PDIAG_CFG_SAVES,
	SIFA_PDIAG_COUNT
};
enum {
	SIFA_RDIAG_RX_OK = 0,
	SIFA_RDIAG_AUTH_FAIL,
	SIFA_RDIAG_FOREIGN,
	SIFA_RDIAG_DUP,
	SIFA_RDIAG_STALE,
	SIFA_RDIAG_RESYNC_SENT,
	SIFA_RDIAG_HOLD_TIMEOUTS,
	SIFA_RDIAG_TAPS,
	SIFA_RDIAG_TAP_OVERFLOW,
	SIFA_RDIAG_USB_DROPS,
	SIFA_RDIAG_FWD_TIMEOUTS,
	SIFA_RDIAG_COUNT
};
#define SIFA_DIAG_MAX 16

/* windows */
#define SIFA_PAIR_WINDOW_S 30

#endif
