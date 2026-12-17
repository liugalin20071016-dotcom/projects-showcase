/*
 * SIFA Wireless - 2.4 GHz pairing (radio independent, host testable).
 *
 * Both sides switch to the fixed pairing address/channel only while a pairing window
 * is open (pedal: PAIR held 3 s; receiver: button or web "pair"). Exchange:
 *
 *   pedal                                   receiver (PRX, answers in ACK payloads)
 *   PAIR_REQ  plain  {pedal_pub[65]}   -->  generates key pair, derives link key,
 *                                            queues PAIR_RESP for the next ACK
 *   PAIR_REQ  (repeat)                 <--  PAIR_RESP plain {rx_pub[65], rx_id u32,
 *                                                            channel u8, addr[4]}
 *   derive link key
 *   PAIR_CONFIRM enc {rx_id, pedal_id} -->  verifies -> pairing committed (persisted),
 *                                            queues PAIR_DONE
 *   PAIR_CONFIRM (repeat)              <--  PAIR_DONE enc {rx_id}
 *   pedal commits (persisted) and both use the new address/channel and key.
 *
 * link key = HKDF-SHA256(IKM = ECDH P-256 shared x, salt = "SIFA-PAIR-v1",
 *                        info = pedal_pub | rx_pub | pedal_id | rx_id)[0..15]
 * Pairing messages use session 0, which a data session never uses (epoch >= 1).
 * Unauthenticated ECDH: an active attacker present during the 30 s window could
 * MITM; see docs/安全审查.md.
 */
#ifndef SIFA_PAIR_H
#define SIFA_PAIR_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "sifa/link.h"

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_PUB_LEN            65 /* uncompressed P-256 point */
#define SIFA_PAIR_WINDOW_MS     30000
#define SIFA_PAIR_LINGER_MS     3000 /* receiver keeps answering PAIR_DONE */
#define SIFA_PAIR_CHANNEL       80
#define SIFA_PAIR_ADDR          {0x53, 0x49, 0x46, 0x41} /* "SIFA" */
#define SIFA_PAIR_PREFIX        0x50
#define SIFA_PAIR_RESP_LEN      (SIFA_PUB_LEN + 4 + 1 + 4)

/* ---- platform crypto (PSA on device, mock on host) ---------------------------- */
typedef struct {
	uint32_t handle;  /* PSA key id */
	uint8_t mock[32]; /* host mock only */
} sifa_ecdh_t;

int sifa_ecdh_generate(sifa_ecdh_t *k, uint8_t pub[SIFA_PUB_LEN]);
int sifa_ecdh_shared(sifa_ecdh_t *k, const uint8_t peer[SIFA_PUB_LEN], uint8_t secret[32]);
void sifa_ecdh_destroy(sifa_ecdh_t *k);
int sifa_hkdf_sha256(const uint8_t *ikm, size_t ikm_len, const uint8_t *salt, size_t salt_len,
		     const uint8_t *info, size_t info_len, uint8_t *out, size_t out_len);
int sifa_random(uint8_t *buf, size_t len);

typedef struct {
	uint8_t key[SIFA_LINK_KEY_LEN];
	uint32_t pedal_id;
	uint32_t rx_id;
	uint8_t channel;
	uint8_t addr[4];
} sifa_pairing_t;

/* derive the link key (exposed for tests) */
int sifa_pair_derive(const uint8_t secret[32], const uint8_t pedal_pub[SIFA_PUB_LEN],
		     const uint8_t rx_pub[SIFA_PUB_LEN], uint32_t pedal_id, uint32_t rx_id,
		     uint8_t key[SIFA_LINK_KEY_LEN]);
/* receiver: choose random channel/address for a new pairing */
int sifa_pair_pick_radio(uint8_t *channel, uint8_t addr[4]);

/* ---- pedal side --------------------------------------------------------------- */
typedef enum {
	SIFA_PP_IDLE = 0,
	SIFA_PP_REQ,
	SIFA_PP_CONFIRM,
	SIFA_PP_DONE,
	SIFA_PP_FAILED,
} sifa_pp_state_t;

typedef struct {
	sifa_pp_state_t state;
	uint32_t pedal_id;
	uint32_t deadline;
	uint32_t seq;
	sifa_ecdh_t ecdh;
	uint8_t pub[SIFA_PUB_LEN];
	sifa_pairing_t res;
} sifa_pp_t;

int sifa_pp_start(sifa_pp_t *p, uint32_t pedal_id, uint32_t now);
void sifa_pp_cancel(sifa_pp_t *p);
bool sifa_pp_next_frame(sifa_pp_t *p, uint32_t now, uint8_t *out, size_t *len);
void sifa_pp_tx_done(sifa_pp_t *p, uint32_t now, bool acked, const uint8_t *ack, size_t ack_len);

/* ---- receiver side ------------------------------------------------------------ */
typedef enum {
	SIFA_RP_IDLE = 0,
	SIFA_RP_LISTEN,
	SIFA_RP_RESPONDED,
	SIFA_RP_COMMITTED, /* result valid; keep answering until linger ends */
	SIFA_RP_CLOSED,    /* window over; firmware returns to normal operation */
} sifa_rp_state_t;

typedef struct {
	sifa_rp_state_t state;
	uint32_t deadline;
	sifa_ecdh_t ecdh;
	uint8_t pub[SIFA_PUB_LEN];
	uint8_t peer[SIFA_PUB_LEN];
	sifa_pairing_t res;
	bool committed;
	uint8_t ack[SIFA_LINK_MAX_FRAME];
	size_t ack_len;
	uint32_t rejected;
} sifa_rp_t;

int sifa_rp_start(sifa_rp_t *r, uint32_t rx_id, uint32_t now);
void sifa_rp_cancel(sifa_rp_t *r);
/* returns true when the pairing has just been committed (persist r->res now) */
bool sifa_rp_on_frame(sifa_rp_t *r, uint32_t now, const uint8_t *frame, size_t len);
bool sifa_rp_ack_payload(const sifa_rp_t *r, uint8_t *out, size_t *len);
/* advance timers; returns true while the window is open */
bool sifa_rp_tick(sifa_rp_t *r, uint32_t now);

#ifdef __cplusplus
}
#endif
#endif
