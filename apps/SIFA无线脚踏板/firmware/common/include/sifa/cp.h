/*
 * SIFA Wireless - configuration protocol (CP).
 *
 * Request/response frames exchanged between the web configurator and a device
 * (receiver dongle or pedal), and tunnelled receiver <-> pedal over ESB.
 *
 *   0  u8  magic 0xC5
 *   1  u8  protocol version (1)
 *   2  u8  command (responses: command | 0x80)
 *   3  u8  target (0 = device directly connected, 1 = paired pedal via receiver)
 *   4  u16 transaction id
 *   6  u8  status (0 in requests)
 *   7  u16 payload length n (<= SIFA_CP_MAX_PAYLOAD)
 *   9  n   payload
 *   9+n u16 CRC-16/CCITT-FALSE over bytes 0..8+n
 *
 * Frames are split into chunks: chunk[0] = flags (bit7 first, bit6 last, bits0-5
 * index), chunk[1] = data length, then data.
 */
#ifndef SIFA_CP_H
#define SIFA_CP_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_CP_MAGIC        0xC5
#define SIFA_CP_VERSION      1
#define SIFA_CP_HDR          9
#define SIFA_CP_MAX_PAYLOAD  256
#define SIFA_CP_MAX_FRAME    (SIFA_CP_HDR + SIFA_CP_MAX_PAYLOAD + 2)
#define SIFA_CP_RESP         0x80

#define SIFA_CP_TARGET_SELF  0
#define SIFA_CP_TARGET_PEDAL 1

enum {
	SIFA_CP_HELLO = 0x01,
	SIFA_CP_GET_CONFIG = 0x02,
	SIFA_CP_SET_CONFIG = 0x03,
	SIFA_CP_GET_STATUS = 0x04,
	SIFA_CP_GET_DIAG = 0x05,
	SIFA_CP_RESET_CONFIG = 0x06,
	SIFA_CP_PAIR_START = 0x07,
	SIFA_CP_UNPAIR = 0x08,
	SIFA_CP_RELEASE_ALL = 0x09,
	SIFA_CP_REBOOT = 0x0A,
};

enum {
	SIFA_CP_OK = 0,
	SIFA_CP_E_FRAME = 1,
	SIFA_CP_E_UNKNOWN_CMD = 2,
	SIFA_CP_E_PARAM = 3,
	SIFA_CP_E_CONFLICT = 4,
	SIFA_CP_E_BUSY = 5,
	SIFA_CP_E_NOT_PAIRED = 6,
	SIFA_CP_E_PEDAL_TIMEOUT = 7,
	SIFA_CP_E_STORAGE = 8,
	SIFA_CP_E_CONFIRM = 9,
	SIFA_CP_E_TOO_LARGE = 10,
	SIFA_CP_E_VERSION = 11,
	SIFA_CP_E_UNSUPPORTED = 12,
};

#define SIFA_CP_CONFIRM_MAGIC 0x54455352u /* "RSET" */

/* HELLO response payload size and capability bits */
#define SIFA_CP_HELLO_LEN 32
#define SIFA_CAP_ESB      0x0001
#define SIFA_CAP_BLE      0x0002
#define SIFA_CAP_USB_HID  0x0004
#define SIFA_CAP_BATTERY  0x0008
#define SIFA_CAP_MACRO    0x0010
#define SIFA_CAP_FORWARD  0x0020 /* receiver can forward to pedal */

#define SIFA_ROLE_PEDAL    1
#define SIFA_ROLE_RECEIVER 2

typedef struct {
	uint8_t cmd;
	uint8_t target;
	uint16_t txn;
	uint8_t status;
	uint16_t len;
	uint8_t payload[SIFA_CP_MAX_PAYLOAD];
} sifa_cp_frame_t;

/* Returns encoded length or 0. */
size_t sifa_cp_encode(const sifa_cp_frame_t *f, uint8_t *out, size_t cap);
/* Returns SIFA_CP_OK or SIFA_CP_E_FRAME / SIFA_CP_E_VERSION / SIFA_CP_E_TOO_LARGE */
int sifa_cp_decode(const uint8_t *in, size_t len, sifa_cp_frame_t *f);

/* Builds the response to req (cmd | 0x80, same target and txn). Returns length or 0. */
size_t sifa_cp_reply(const sifa_cp_frame_t *req, uint8_t status, const uint8_t *payload,
		     uint16_t n, uint8_t *out, size_t cap);
/* Best effort error answer for a request that failed sifa_cp_decode(): needs at least
 * the 9 byte header with a valid magic. Returns 0 if not even that is available. */
size_t sifa_cp_error_for_raw(const uint8_t *in, size_t len, uint8_t status, uint8_t *out,
			     size_t cap);

/* ---- chunking ---------------------------------------------------------------- */
#define SIFA_CHUNK_FIRST 0x80
#define SIFA_CHUNK_LAST  0x40
#define SIFA_CHUNK_IDX   0x3F

/* Writes chunk number idx of frame (chunk_cap = total chunk buffer size incl. the 2
 * byte header). Returns bytes written into chunk (header+data), 0 when idx is past
 * the end. */
size_t sifa_chunk_make(const uint8_t *frame, size_t frame_len, size_t chunk_cap, unsigned idx,
		       uint8_t *chunk);

typedef struct {
	uint8_t buf[SIFA_CP_MAX_FRAME];
	size_t len;
	uint8_t next_idx;
	bool active;
} sifa_reasm_t;

typedef enum {
	SIFA_REASM_MORE = 0,
	SIFA_REASM_DONE,
	SIFA_REASM_ERROR, /* out of order / overflow: state reset */
	SIFA_REASM_DUP,   /* repeat of the previous chunk, ignored */
} sifa_reasm_result_t;

void sifa_reasm_reset(sifa_reasm_t *r);
sifa_reasm_result_t sifa_reasm_push(sifa_reasm_t *r, const uint8_t *chunk, size_t len);

#ifdef __cplusplus
}
#endif
#endif
