/*
 * SIFA Wireless - configuration protocol command handler of the pedal.
 *
 * Used for requests coming over the pedal's own USB vendor HID and for requests
 * tunnelled by the receiver over ESB. Platform work (flash, status, reboot) is done
 * through callbacks so the transaction logic is host testable.
 *
 * SET_CONFIG is optimistic-concurrency controlled: the request carries the revision
 * the editor started from; if the device has moved on, the answer is E_CONFLICT with
 * the current revision. A retransmitted SET_CONFIG (same txn id, same body) gets the
 * original answer and is not written twice.
 */
#ifndef SIFA_PEDAL_CP_H
#define SIFA_PEDAL_CP_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "sifa/config.h"
#include "sifa/cp.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
	/* persist cfg atomically; 0 on success. Called before cfg becomes active. */
	int (*save)(void *ctx, const sifa_config_t *cfg);
	/* new config is active (engine must restart from a released state) */
	void (*applied)(void *ctx);
	void (*hello)(void *ctx, uint8_t out[SIFA_CP_HELLO_LEN]);
	void (*status)(void *ctx, uint8_t *out); /* SIFA_PST_LEN bytes */
	/* fills up to max counters, returns count */
	uint8_t (*diag)(void *ctx, uint32_t *out, uint8_t max);
	void (*release_all)(void *ctx);
	void (*reboot)(void *ctx); /* must be deferred until the response is sent */
	int (*pair_start)(void *ctx);
	int (*unpair)(void *ctx);
	void *ctx;
} sifa_pcp_cb_t;

typedef struct {
	sifa_config_t *cfg; /* active configuration (owned by the application) */
	sifa_pcp_cb_t cb;
	bool last_valid;
	uint16_t last_txn;
	uint32_t last_crc;
	uint8_t last_status;
	uint32_t last_rev;
	uint32_t saves;
} sifa_pcp_t;

void sifa_pcp_init(sifa_pcp_t *p, sifa_config_t *cfg, const sifa_pcp_cb_t *cb);
/* via_link: request arrived through the receiver (some commands are refused).
 * Returns response length (0 = no response, e.g. unparseable garbage). */
size_t sifa_pcp_handle(sifa_pcp_t *p, bool via_link, const uint8_t *req, size_t len, uint8_t *resp,
		       size_t cap);

#ifdef __cplusplus
}
#endif
#endif
