/*
 * SIFA Wireless - authenticated 2.4 GHz (ESB) link frames.
 *
 * Frame (all little endian), see protocol/PROTOCOL.md "ESB link":
 *   0   u8   version (1)
 *   1   u8   type (bit7 set = plaintext, only pairing)
 *   2   u32  pedal device id (identifies the link in both directions)
 *   6   u32  session  (pedal session; downlink frames echo the pedal session)
 *   10  u32  seq      (sender's sequence number inside the session)
 *   14  u8   payload length n
 *   15  n    payload (AES-128-CCM ciphertext for encrypted types)
 *   15+n 8   CCM tag (encrypted types only)
 * AAD = bytes 0..14. Nonce (13) = dev_id | session | seq | direction.
 */
#ifndef SIFA_LINK_H
#define SIFA_LINK_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_LINK_VERSION   1
#define SIFA_LINK_HDR       15
#define SIFA_LINK_TAG       8
#define SIFA_LINK_MAX_FRAME 96 /* must match CONFIG_ESB_MAX_PAYLOAD_LENGTH */
#define SIFA_LINK_MAX_PLAIN (SIFA_LINK_MAX_FRAME - SIFA_LINK_HDR - SIFA_LINK_TAG)
#define SIFA_LINK_KEY_LEN   16
#define SIFA_LINK_NONCE_LEN 13

#define SIFA_DIR_UP     0 /* pedal -> receiver */
#define SIFA_DIR_DOWN   1 /* receiver -> pedal */
#define SIFA_DIR_RESYNC 2 /* receiver -> pedal resync notice */

/* uplink, encrypted */
#define SIFA_MSG_TAP         0x01 /* mods u8, usage u8, pulse_ms u16 */
#define SIFA_MSG_STATE       0x02 /* mods u8, keys[6] ; also heartbeat while held */
#define SIFA_MSG_POLL        0x03 /* status, see sifa_poll_t */
#define SIFA_MSG_CP_UP       0x04 /* config protocol fragment pedal -> receiver */
#define SIFA_MSG_RELEASE_ALL 0x05
#define SIFA_MSG_PAIR_CONFIRM 0x06
/* downlink (ESB ACK payload), encrypted */
#define SIFA_MSG_CP_DOWN     0x41 /* config protocol fragment receiver -> pedal */
#define SIFA_MSG_CTRL        0x42 /* flags u8 */
#define SIFA_MSG_PAIR_DONE   0x43
#define SIFA_MSG_RESYNC      0x44 /* rx_stored_session u32 ; nonce uses DIR_RESYNC */
/* plaintext, pairing only */
#define SIFA_MSG_PAIR_REQ    0x81 /* pubkey[65] */
#define SIFA_MSG_PAIR_RESP   0x82 /* pubkey[65], rx_id u32, channel u8, addr[4] */

#define SIFA_CTRL_CONFIG_WINDOW 0x01 /* pedal should poll fast: config pending */

typedef struct {
	uint8_t type;
	uint32_t dev_id;
	uint32_t session;
	uint32_t seq;
	uint8_t len;
	uint8_t payload[SIFA_LINK_MAX_FRAME];
} sifa_link_msg_t;

typedef enum {
	SIFA_LINK_OK = 0,
	SIFA_LINK_ERR_SHORT,
	SIFA_LINK_ERR_VERSION,
	SIFA_LINK_ERR_LEN,
	SIFA_LINK_ERR_AUTH,
	SIFA_LINK_ERR_CRYPTO,
} sifa_link_err_t;

/* Provided by the platform (PSA Crypto on device, a mock in host tests). Returns 0 on
 * success. decrypt must return non-zero on tag mismatch and must not leak plaintext. */
int sifa_aead_encrypt(const uint8_t key[SIFA_LINK_KEY_LEN], const uint8_t nonce[SIFA_LINK_NONCE_LEN],
		      const uint8_t *aad, size_t aad_len, const uint8_t *pt, size_t len,
		      uint8_t *ct, uint8_t tag[SIFA_LINK_TAG]);
int sifa_aead_decrypt(const uint8_t key[SIFA_LINK_KEY_LEN], const uint8_t nonce[SIFA_LINK_NONCE_LEN],
		      const uint8_t *aad, size_t aad_len, const uint8_t *ct, size_t len,
		      const uint8_t tag[SIFA_LINK_TAG], uint8_t *pt);

static inline bool sifa_link_type_plain(uint8_t type)
{
	return (type & 0x80) != 0;
}

void sifa_link_nonce(uint8_t nonce[SIFA_LINK_NONCE_LEN], uint32_t dev_id, uint32_t session,
		     uint32_t seq, uint8_t dir);
/* key may be NULL for plaintext types. Returns frame length, 0 on error. */
size_t sifa_link_seal(const uint8_t *key, uint8_t dir, const sifa_link_msg_t *m, uint8_t *out,
		      size_t cap);
/* Parses header only (no authentication). */
sifa_link_err_t sifa_link_peek(const uint8_t *in, size_t len, sifa_link_msg_t *hdr);
/* Full parse + authentication for encrypted types. */
sifa_link_err_t sifa_link_open(const uint8_t *key, uint8_t dir, const uint8_t *in, size_t len,
			       sifa_link_msg_t *m);

/* ---- replay / session tracking on the receiving side ------------------------- */
typedef enum {
	SIFA_RP_ACCEPT = 0,       /* fresh message in the live session */
	SIFA_RP_ACCEPT_NEW,       /* fresh message that starts a newer session: persist it */
	SIFA_RP_DUPLICATE,        /* already seen (retransmission): do not execute again */
	SIFA_RP_NEED_RESYNC,      /* no live session yet (e.g. after reboot): ask for a new one */
	SIFA_RP_STALE,            /* older session: drop */
} sifa_replay_verdict_t;

typedef struct {
	uint32_t floor_session; /* persisted: highest session ever accepted */
	uint32_t live_session;
	uint32_t last_seq;
	bool live;
} sifa_replay_t;

void sifa_replay_init(sifa_replay_t *r, uint32_t persisted_session);
/* Classify an authenticated message. Does not modify state. */
sifa_replay_verdict_t sifa_replay_check(const sifa_replay_t *r, uint32_t session, uint32_t seq);
/* Commit an accepted message (call only after ACCEPT/ACCEPT_NEW). */
void sifa_replay_commit(sifa_replay_t *r, uint32_t session, uint32_t seq);

#ifdef __cplusplus
}
#endif
#endif
