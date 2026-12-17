/*
 * SIFA Wireless - pedal side of the ESB link (radio independent).
 *
 * The radio driver asks for the next frame to send (sifa_pl_next_frame) and reports
 * the outcome (sifa_pl_tx_done) together with any ACK payload. Everything else
 * (freshness of actions, heartbeats, polling, resync, config tunnelling) lives here,
 * so it can be tested on a PC with a simulated lossy radio.
 */
#ifndef SIFA_PEDAL_LINK_H
#define SIFA_PEDAL_LINK_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "sifa/cp.h"
#include "sifa/hid.h"
#include "sifa/link.h"

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_PL_ACT_QUEUE       4
#define SIFA_PL_TAP_FRESH_MS    300  /* a tap older than this is dropped, never sent late */
#define SIFA_PL_RELALL_FRESH_MS 2000
#define SIFA_PL_HEARTBEAT_MS    150  /* full state resent while a key is held */
#define SIFA_PL_POLL_GAME_MS    1000
#define SIFA_PL_POLL_ECO_MS     5000
#define SIFA_PL_POLL_CONFIG_MS  100
#define SIFA_PL_CONFIG_WINDOW_MS 60000
#define SIFA_PL_CHUNK_DATA      56   /* CP bytes per uplink fragment */

typedef struct {
	uint16_t battery_mv; /* 0xFFFF unknown */
	uint8_t battery_pct; /* 0xFF unknown */
	uint8_t flags;       /* bit0 charging, bit1 usb power present */
	uint32_t config_revision;
	uint32_t press_count;
} sifa_poll_info_t;

struct sifa_pedal_link;

typedef struct {
	/* a complete CP request arrived from the receiver; answer with sifa_pl_send_cp() */
	void (*cp_request)(void *ctx, const uint8_t *frame, size_t len);
	/* the session counter must be persisted so it never repeats (nonce uniqueness) */
	void (*persist_epoch)(void *ctx, uint32_t epoch);
	void (*get_poll_info)(void *ctx, sifa_poll_info_t *info);
	void *ctx;
} sifa_pl_cb_t;

typedef struct {
	uint32_t tx_ok;
	uint32_t tx_fail;
	uint32_t expired;   /* actions dropped because they became stale */
	uint32_t resync;
	uint32_t dl_auth_fail;
	uint32_t dl_dup;
} sifa_pl_stats_t;

typedef struct {
	uint32_t id;
	uint8_t type;
	uint32_t expire;
	bool sealed;
	uint32_t session;
	uint8_t frame[SIFA_LINK_MAX_FRAME];
	uint8_t frame_len;
	uint8_t plen;
	uint8_t payload[SIFA_LINK_MAX_PLAIN];
} sifa_pl_item_t;

typedef struct sifa_pedal_link {
	sifa_pl_cb_t cb;
	uint8_t key[SIFA_LINK_KEY_LEN];
	uint32_t dev_id;
	uint32_t session; /* (epoch << 16) | sub */
	uint32_t epoch;   /* persisted boot counter */
	uint32_t seq;
	uint32_t dl_last_seq;
	uint8_t power_profile;

	sifa_pl_item_t act[SIFA_PL_ACT_QUEUE];
	uint8_t act_head, act_count;

	sifa_kbd_report_t held;
	bool held_dirty;
	uint32_t next_heartbeat;

	uint8_t cp_up[SIFA_CP_MAX_FRAME];
	size_t cp_up_len;
	uint8_t cp_up_idx;
	bool cp_up_active;
	sifa_pl_item_t cp_item;
	bool cp_item_valid;

	sifa_reasm_t dl_reasm;
	bool poll_now;
	uint32_t next_poll;
	uint32_t config_until;
	bool in_config;

	/* frame handed to the radio and not yet reported */
	int inflight; /* -1 none, 0 action, 1 state, 2 cp, 3 poll */
	uint32_t inflight_id;
	uint32_t inflight_session;
	uint32_t next_id;
	sifa_pl_item_t scratch;
	sifa_pl_stats_t st;
} sifa_pedal_link_t;

/* epoch: persisted counter, incremented and persisted by the caller on every boot */
void sifa_pl_init(sifa_pedal_link_t *pl, const sifa_pl_cb_t *cb, const uint8_t key[16],
		  uint32_t dev_id, uint32_t epoch, uint32_t now);
void sifa_pl_set_power_profile(sifa_pedal_link_t *pl, uint8_t profile);

/* sink primitives from the engine */
void sifa_pl_tap(sifa_pedal_link_t *pl, uint32_t now, uint8_t mods, uint8_t usage, uint16_t pulse);
void sifa_pl_state(sifa_pedal_link_t *pl, uint32_t now, const sifa_kbd_report_t *held);
void sifa_pl_release_all(sifa_pedal_link_t *pl, uint32_t now);
/* answer to a tunnelled request */
bool sifa_pl_send_cp(sifa_pedal_link_t *pl, const uint8_t *frame, size_t len);
/* ask for a status poll as soon as possible (e.g. PAIR button short press) */
void sifa_pl_poll_soon(sifa_pedal_link_t *pl);

/* radio interface */
bool sifa_pl_next_frame(sifa_pedal_link_t *pl, uint32_t now, uint8_t *out, size_t *len);
void sifa_pl_tx_done(sifa_pedal_link_t *pl, uint32_t now, bool acked, const uint8_t *ack,
		     size_t ack_len);
/* when must the radio side call sifa_pl_next_frame() again (absolute ms) */
uint32_t sifa_pl_next_deadline(const sifa_pedal_link_t *pl, uint32_t now);
bool sifa_pl_in_config(const sifa_pedal_link_t *pl, uint32_t now);

#ifdef __cplusplus
}
#endif
#endif
