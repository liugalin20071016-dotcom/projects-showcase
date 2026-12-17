/*
 * SIFA Wireless - receiver side of the ESB link (radio independent).
 *
 * For every received ESB packet call sifa_rx_on_frame(); then ask
 * sifa_rx_ack_payload() for the payload to queue for the *next* ACK (ESB PRX can only
 * answer, never initiate). Taps are executed locally by the composer, so a lost
 * key-up can never keep a key pressed; held state needs heartbeats and is released
 * after SIFA_RX_HOLD_TIMEOUT_MS of silence.
 */
#ifndef SIFA_RX_LINK_H
#define SIFA_RX_LINK_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "sifa/composer.h"
#include "sifa/cp.h"
#include "sifa/link.h"

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_RX_HOLD_TIMEOUT_MS 600
#define SIFA_RX_CHUNK_DATA      56
#define SIFA_RX_FORWARD_TIMEOUT_MS 30000

typedef struct {
	void (*persist_floor)(void *ctx, uint32_t session); /* replay floor must survive reboot */
	void (*cp_response)(void *ctx, const uint8_t *frame, size_t len); /* from pedal */
	void *ctx;
} sifa_rx_cb_t;

typedef struct {
	uint32_t rx_ok;
	uint32_t auth_fail;
	uint32_t foreign;     /* frames from other devices */
	uint32_t dup;
	uint32_t stale;
	uint32_t resync_sent;
	uint32_t hold_timeouts;
	uint32_t taps;
	uint32_t tap_overflow;
} sifa_rx_stats_t;

typedef struct {
	bool valid;
	uint32_t at;          /* receiver time of last poll */
	uint16_t battery_mv;
	uint8_t battery_pct;
	uint8_t flags;
	uint32_t config_revision;
	uint32_t press_count;
} sifa_rx_pedal_status_t;

typedef struct {
	sifa_rx_cb_t cb;
	sifa_composer_t *comp;
	bool paired;
	uint8_t key[SIFA_LINK_KEY_LEN];
	uint32_t pedal_id;
	sifa_replay_t rp;

	uint32_t dl_seq;      /* last downlink seq used in the live session */
	/* downlink: one frame in flight until the pedal acknowledges its seq */
	uint8_t dl_frame[SIFA_CP_MAX_FRAME];
	size_t dl_len;
	uint8_t dl_idx;
	bool dl_active;
	bool dl_inflight;
	uint32_t dl_inflight_seq;
	uint8_t dl_sealed[SIFA_LINK_MAX_FRAME];
	uint8_t dl_sealed_len;
	bool want_config_window;
	bool ctrl_inflight;

	sifa_reasm_t up_reasm;
	bool held_nonempty;
	uint32_t last_state_at;
	uint32_t last_rx_at;
	bool seen;
	sifa_rx_pedal_status_t pedal;
	sifa_rx_stats_t st;
} sifa_rx_link_t;

void sifa_rx_init(sifa_rx_link_t *rx, const sifa_rx_cb_t *cb, sifa_composer_t *comp);
void sifa_rx_set_pairing(sifa_rx_link_t *rx, const uint8_t key[16], uint32_t pedal_id,
			 uint32_t persisted_floor);
void sifa_rx_clear_pairing(sifa_rx_link_t *rx);

void sifa_rx_on_frame(sifa_rx_link_t *rx, uint32_t now, const uint8_t *frame, size_t len);
/* Fills the next ACK payload. Returns false when nothing needs to be queued. */
bool sifa_rx_ack_payload(sifa_rx_link_t *rx, uint32_t now, uint8_t *out, size_t *len);
/* Hold timeout handling; returns true and sets *next when a deadline is pending. */
bool sifa_rx_tick(sifa_rx_link_t *rx, uint32_t now, uint32_t *next);

/* Queue a CP request for the pedal (from the web configurator). */
bool sifa_rx_forward_cp(sifa_rx_link_t *rx, const uint8_t *frame, size_t len);
bool sifa_rx_forward_busy(const sifa_rx_link_t *rx);
void sifa_rx_forward_cancel(sifa_rx_link_t *rx);

#ifdef __cplusplus
}
#endif
#endif
