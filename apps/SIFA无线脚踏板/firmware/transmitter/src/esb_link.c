/*
 * 2.4 GHz mode of the pedal: ESB PTX (over MPSL timeslot) driving the radio
 * independent link logic (pedal_link) or the pairing state machine (pair).
 *
 * Exactly one frame is handed to ESB at a time. The ESB event handler (interrupt
 * context) only copies the result and any ACK payload into an app event; everything
 * else runs in the main thread.
 */
#include <string.h>

#include <esb.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>

#include "app.h"
#include "sifa/util.h"

LOG_MODULE_REGISTER(esb_link, LOG_LEVEL_INF);

#define DATA_PREFIX 0x3C

static enum { L_OFF, L_DATA, L_PAIR } lmode;
static sifa_pedal_link_t *plink;
static sifa_pp_t *ppair;
static bool busy;
static uint32_t busy_since;
static struct esb_payload txp;
static uint32_t next_pair_at;

static void esb_handler(struct esb_evt const *evt)
{
	struct app_event ev = {.type = EV_ESB_DONE};
	struct esb_payload rx;
	switch (evt->evt_id) {
	case ESB_EVENT_TX_SUCCESS:
		ev.ok = true;
		if (esb_read_rx_payload(&rx) == 0 && rx.length <= sizeof(ev.data)) {
			ev.len = rx.length;
			memcpy(ev.data, rx.data, rx.length);
		}
		/* drain anything else (should not happen with one frame in flight) */
		while (esb_read_rx_payload(&rx) == 0) {
		}
		app_post(&ev);
		break;
	case ESB_EVENT_TX_FAILED:
		esb_flush_tx();
		ev.ok = false;
		app_post(&ev);
		break;
	case ESB_EVENT_RX_RECEIVED:
		/* ACK payloads are read together with TX_SUCCESS */
		break;
	default:
		break;
	}
}

static int radio_setup(const uint8_t base[4], uint8_t prefix, uint8_t channel)
{
	struct esb_config cfg = ESB_DEFAULT_CONFIG;
	cfg.protocol = ESB_PROTOCOL_ESB_DPL;
	cfg.mode = ESB_MODE_PTX;
	cfg.bitrate = ESB_BITRATE_2MBPS;
	cfg.event_handler = esb_handler;
	cfg.retransmit_delay = 400;
	cfg.retransmit_count = 8;
	cfg.tx_output_power = 4; /* dBm; desk range, robust against body shadowing */
	cfg.selective_auto_ack = false;
	cfg.tx_mode = ESB_TXMODE_AUTO;

	esb_disable();
	int e = esb_init(&cfg);
	if (e) {
		return e;
	}
	uint8_t prefixes[1] = {prefix};
	e = esb_set_base_address_0(base);
	e = e ? e : esb_set_prefixes(prefixes, 1);
	e = e ? e : esb_set_rf_channel(channel);
	e = e ? e : esb_enable_pipes(BIT(0));
	busy = false;
	return e;
}

int esb_link_init(void)
{
	lmode = L_OFF;
	return 0;
}

int esb_link_start(const sifa_pairing_t *pairing, sifa_pedal_link_t *pl)
{
	plink = pl;
	ppair = NULL;
	if (pairing == NULL) {
		lmode = L_OFF;
		esb_disable();
		return 0;
	}
	int e = radio_setup(pairing->addr, DATA_PREFIX, pairing->channel);
	lmode = e ? L_OFF : L_DATA;
	if (e) {
		LOG_ERR("esb setup %d", e);
	}
	return e;
}

int esb_link_start_pairing(sifa_pp_t *pp)
{
	static const uint8_t pa[4] = SIFA_PAIR_ADDR;
	ppair = pp;
	int e = radio_setup(pa, SIFA_PAIR_PREFIX, SIFA_PAIR_CHANNEL);
	lmode = e ? L_OFF : L_PAIR;
	return e;
}

bool esb_link_pairing(void)
{
	return lmode == L_PAIR;
}

bool esb_link_idle(void)
{
	return !busy;
}

void esb_link_service(uint32_t now)
{
	if (busy) {
		/* safety net: never wedge if an ESB event got lost */
		if ((uint32_t)(now - busy_since) > 500) {
			LOG_WRN("esb event timeout");
			esb_flush_tx();
			busy = false;
			if (lmode == L_DATA && plink) {
				sifa_pl_tx_done(plink, now, false, NULL, 0);
			} else if (lmode == L_PAIR && ppair) {
				sifa_pp_tx_done(ppair, now, false, NULL, 0);
			}
		}
		return;
	}
	size_t len = 0;
	bool have = false;
	if (lmode == L_DATA && plink) {
		have = sifa_pl_next_frame(plink, now, txp.data, &len);
	} else if (lmode == L_PAIR && ppair) {
		if (!sifa_time_reached(now, next_pair_at)) {
			return;
		}
		next_pair_at = now + 20;
		have = sifa_pp_next_frame(ppair, now, txp.data, &len);
	}
	if (!have) {
		return;
	}
	txp.length = (uint8_t)len;
	txp.pipe = 0;
	txp.noack = false;
	busy = true;
	busy_since = now;
	int e = esb_write_payload(&txp);
	if (e) {
		LOG_WRN("esb write %d", e);
		esb_flush_tx();
		busy = false;
		if (lmode == L_DATA) {
			sifa_pl_tx_done(plink, now, false, NULL, 0);
		} else {
			sifa_pp_tx_done(ppair, now, false, NULL, 0);
		}
	}
}

void esb_link_on_done(uint32_t now, bool ok, const uint8_t *ack, size_t len)
{
	if (!busy) {
		return;
	}
	busy = false;
	if (lmode == L_DATA && plink) {
		sifa_pl_tx_done(plink, now, ok, len ? ack : NULL, len);
	} else if (lmode == L_PAIR && ppair) {
		sifa_pp_tx_done(ppair, now, ok, len ? ack : NULL, len);
	}
}

uint32_t esb_link_next_deadline(uint32_t now)
{
	if (busy) {
		return busy_since + 501;
	}
	if (lmode == L_DATA && plink) {
		return sifa_pl_next_deadline(plink, now);
	}
	if (lmode == L_PAIR && ppair) {
		/* pairing requests every 20 ms while the window is open */
		return (ppair->state == SIFA_PP_REQ || ppair->state == SIFA_PP_CONFIRM)
			       ? (sifa_time_reached(now, next_pair_at) ? now : next_pair_at)
			       : now + 60000;
	}
	return now + 60000;
}
