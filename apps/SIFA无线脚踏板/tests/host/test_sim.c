/*
 * End-to-end simulation: pedal engine -> pedal_link -> lossy "ESB" -> rx_link -> composer.
 *
 * The radio model follows Enhanced ShockBurst PTX/PRX behaviour that matters here:
 *  - PTX sends, PRX answers with an ACK that carries the payload queued *before* the
 *    packet arrived (PRX cannot initiate); both packet and ACK can be lost.
 *  - PTX retries up to RETRIES times; ESB drops retransmissions with the same PID at
 *    PRX, but our layers must cope even if a duplicate is delivered, so the model
 *    delivers duplicates to the application.
 * This verifies protocol logic only. It says nothing about real RF behaviour, power
 * or timing on hardware (those are hardware tests in docs/05-测试与验收.md).
 */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "sifa/composer.h"
#include "sifa/config.h"
#include "sifa/cp.h"
#include "sifa/engine.h"
#include "sifa/pedal_link.h"
#include "sifa/rx_link.h"
#include "sifa/util.h"
#include "test.h"

#define RETRIES 6

static uint32_t rng = 1;
static uint32_t rnd(void)
{
	rng ^= rng << 13;
	rng ^= rng >> 17;
	rng ^= rng << 5;
	return rng;
}
static bool chance(int pct)
{
	return (int)(rnd() % 100) < pct;
}

static const uint8_t KEY[16] = {0x10, 0x32, 0x54, 0x76, 0x98, 0xBA, 0xDC, 0xFE,
				0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF};
#define PEDAL_ID 0xA1B2C3D4u

typedef struct {
	/* host side */
	sifa_kbd_report_t host;
	int downs[8192]; /* id of each key-down transition observed by the PC */
	int ndowns;
	uint32_t press_time_max; /* longest continuous non-empty report */
	uint32_t pressed_since;
	bool pressed;
	uint32_t now;
} host_t;

typedef struct {
	sifa_pedal_link_t pl;
	sifa_rx_link_t rx;
	sifa_composer_t comp;
	host_t host;
	uint8_t ack_slot[SIFA_LINK_MAX_FRAME];
	size_t ack_len;
	uint32_t floor_store;
	uint32_t epoch_store;
	int loss_pct, ack_loss_pct;
	bool dead;
	/* config tunnel */
	uint8_t cp_req[SIFA_CP_MAX_FRAME];
	size_t cp_req_len;
	int cp_requests_at_pedal;
	uint8_t cp_resp[SIFA_CP_MAX_FRAME];
	size_t cp_resp_len;
	int cp_responses;
	/* recorded frames for replay attack */
	uint8_t rec[64][SIFA_LINK_MAX_FRAME];
	size_t rec_len[64];
	int nrec;
	bool recording;
} sim_t;

static sim_t S;

static int report_id(const sifa_kbd_report_t *r)
{
	/* taps in this test use usage 4..29 and mods as high part */
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (r->keys[i]) {
			return (r->mods << 8) | r->keys[i];
		}
	}
	return r->mods << 8;
}

static void host_emit(void *ctx, const sifa_kbd_report_t *r)
{
	host_t *h = ctx;
	bool was = !sifa_report_is_empty(&h->host);
	bool is = !sifa_report_is_empty(r);
	if (is && (!was || !sifa_report_equal(r, &h->host))) {
		if (h->ndowns < 8192) {
			h->downs[h->ndowns++] = report_id(r);
		}
	}
	if (is && !was) {
		h->pressed_since = h->now;
	}
	if (!is && was) {
		uint32_t d = h->now - h->pressed_since;
		if (d > h->press_time_max) {
			h->press_time_max = d;
		}
	}
	h->host = *r;
}

static void persist_floor(void *ctx, uint32_t s)
{
	(void)ctx;
	S.floor_store = s;
}
static void persist_epoch(void *ctx, uint32_t e)
{
	(void)ctx;
	S.epoch_store = e;
}
static void pedal_cp_request(void *ctx, const uint8_t *f, size_t n)
{
	(void)ctx;
	S.cp_requests_at_pedal++;
	/* echo the request back as a response with cmd|0x80 */
	sifa_cp_frame_t fr;
	if (sifa_cp_decode(f, n, &fr) != SIFA_CP_OK) {
		return;
	}
	fr.cmd |= SIFA_CP_RESP;
	uint8_t out[SIFA_CP_MAX_FRAME];
	size_t m = sifa_cp_encode(&fr, out, sizeof(out));
	sifa_pl_send_cp(&S.pl, out, m);
}
static void rx_cp_response(void *ctx, const uint8_t *f, size_t n)
{
	(void)ctx;
	memcpy(S.cp_resp, f, n);
	S.cp_resp_len = n;
	S.cp_responses++;
}
static void poll_info(void *ctx, sifa_poll_info_t *i)
{
	(void)ctx;
	i->battery_mv = 3900;
	i->battery_pct = 80;
	i->flags = 0;
	i->config_revision = 3;
	i->press_count = 0;
}

static void rx_refill(void)
{
	/* model of esb_flush_tx + esb_write_payload after each received packet */
	size_t n = 0;
	if (sifa_rx_ack_payload(&S.rx, S.host.now, S.ack_slot, &n)) {
		S.ack_len = n;
	} else {
		S.ack_len = 0;
	}
}

static void rx_boot(void)
{
	sifa_rx_cb_t cb = {persist_floor, rx_cp_response, NULL};
	sifa_composer_init(&S.comp, host_emit, &S.host);
	sifa_rx_init(&S.rx, &cb, &S.comp);
	sifa_rx_set_pairing(&S.rx, KEY, PEDAL_ID, S.floor_store);
	rx_refill();
}

static void pedal_boot(void)
{
	S.epoch_store++;
	sifa_pl_cb_t cb = {pedal_cp_request, persist_epoch, poll_info, NULL};
	sifa_pl_init(&S.pl, &cb, KEY, PEDAL_ID, S.epoch_store, S.host.now);
}

/* one radio exchange; returns true if the PTX saw an ACK */
static bool radio_tx(const uint8_t *f, size_t n, uint8_t *ack, size_t *ack_len)
{
	*ack_len = 0;
	if (S.recording && S.nrec < 64) {
		memcpy(S.rec[S.nrec], f, n);
		S.rec_len[S.nrec++] = n;
	}
	for (int attempt = 0; attempt <= RETRIES; attempt++) {
		if (S.dead || chance(S.loss_pct)) {
			continue;
		}
		/* PRX received: the ACK carries what was queued before */
		uint8_t a[SIFA_LINK_MAX_FRAME];
		size_t al = S.ack_len;
		memcpy(a, S.ack_slot, al);
		S.ack_len = 0;
		sifa_rx_on_frame(&S.rx, S.host.now, f, n);
		rx_refill();
		if (chance(S.ack_loss_pct)) {
			continue; /* PTX retries; PRX sees a duplicate next time */
		}
		memcpy(ack, a, al);
		*ack_len = al;
		return true;
	}
	return false;
}

static void step(uint32_t now)
{
	S.host.now = now;
	uint8_t f[SIFA_LINK_MAX_FRAME];
	size_t n;
	for (int guard = 0; guard < 16; guard++) {
		if (!sifa_time_reached(now, sifa_pl_next_deadline(&S.pl, now))) {
			break;
		}
		if (!sifa_pl_next_frame(&S.pl, now, f, &n)) {
			break;
		}
		uint8_t ack[SIFA_LINK_MAX_FRAME];
		size_t al;
		bool ok = radio_tx(f, n, ack, &al);
		sifa_pl_tx_done(&S.pl, now, ok, ack, al);
	}
	uint32_t nx;
	(void)sifa_composer_tick(&S.comp, now, &nx);
	(void)sifa_rx_tick(&S.rx, now, &nx);
}

static void run_until(uint32_t *now, uint32_t until)
{
	while (*now < until) {
		step(*now);
		(*now)++;
	}
}

static void sim_reset(int loss, int ack_loss, uint32_t seed)
{
	memset(&S, 0, sizeof(S));
	rng = seed;
	S.loss_pct = loss;
	S.ack_loss_pct = ack_loss;
	rx_boot();
	pedal_boot();
}

/* T01/T02/T04: 1000 taps over a lossy link: never duplicated, never reordered, no
 * key left pressed. */
static void t_sim_taps_lossy(void)
{
	sim_reset(30, 30, 12345);
	uint32_t now = 0;
	run_until(&now, 2000); /* session establishment */
	for (int i = 0; i < 1000; i++) {
		uint8_t usage = (uint8_t)(4 + i % 26);
		uint8_t mods = (uint8_t)(i / 26);
		sifa_pl_tap(&S.pl, now, mods, usage, 50);
		run_until(&now, now + 120 + rnd() % 400);
	}
	run_until(&now, now + 2000);
	int last = -1;
	int dups = 0, order = 0;
	for (int i = 0; i < S.host.ndowns; i++) {
		int id = S.host.downs[i];
		int idx = (id >> 8) * 26 + ((id & 0xFF) - 4);
		if (idx == last) {
			dups++;
		} else if (idx < last) {
			order++;
		}
		last = idx;
	}
	printf("  lossy 30%%/30%%: delivered %d/1000, expired %u, tx_fail %u, rx dup %u\n",
	       S.host.ndowns, S.pl.st.expired, S.pl.st.tx_fail, S.rx.st.dup);
	CHECK_EQ(dups, 0);
	CHECK_EQ(order, 0);
	CHECK(S.host.ndowns > 950); /* with 6 retries nearly all arrive */
	CHECK(sifa_report_is_empty(&S.host.host));
	CHECK(S.host.press_time_max <= SIFA_PULSE_MAX_MS);
}

/* T05: key held via HOLD state, link dies: receiver releases within timeout; after
 * the link returns the pedal is already released so nothing is replayed. */
static void t_sim_hold_disconnect(void)
{
	sim_reset(0, 0, 99);
	uint32_t now = 0;
	run_until(&now, 1500);
	sifa_kbd_report_t r;
	sifa_report_clear(&r);
	sifa_report_add(&r, 0, 0x14);
	sifa_pl_state(&S.pl, now, &r);
	run_until(&now, now + 1000);
	CHECK_EQ(S.host.host.keys[0], 0x14); /* heartbeats keep it held */
	S.dead = true;
	uint32_t died = now;
	while (!sifa_report_is_empty(&S.host.host) && now < died + 5000) {
		step(now++);
	}
	CHECK(sifa_report_is_empty(&S.host.host));
	CHECK(now - died <= SIFA_RX_HOLD_TIMEOUT_MS + SIFA_PL_HEARTBEAT_MS + 2);
	CHECK_EQ(S.rx.st.hold_timeouts, 1);
	/* user releases the pedal while the link is down */
	sifa_report_clear(&r);
	sifa_pl_state(&S.pl, now, &r);
	run_until(&now, now + 3000);
	S.dead = false;
	int downs = S.host.ndowns;
	run_until(&now, now + 3000);
	CHECK_EQ(S.host.ndowns, downs); /* no late key press */
	CHECK(sifa_report_is_empty(&S.host.host));
}

/* T05 b: link dies while held and comes back while still held: the current state is
 * applied again (it is the live state, not a stale action). */
static void t_sim_hold_resume(void)
{
	sim_reset(0, 0, 7);
	uint32_t now = 0;
	run_until(&now, 1500);
	sifa_kbd_report_t r;
	sifa_report_clear(&r);
	sifa_report_add(&r, 0, 0x14);
	sifa_pl_state(&S.pl, now, &r);
	run_until(&now, now + 300);
	S.dead = true;
	run_until(&now, now + 1500);
	CHECK(sifa_report_is_empty(&S.host.host));
	S.dead = false;
	run_until(&now, now + 400);
	CHECK_EQ(S.host.host.keys[0], 0x14);
	sifa_report_clear(&r);
	sifa_pl_state(&S.pl, now, &r);
	run_until(&now, now + 100);
	CHECK(sifa_report_is_empty(&S.host.host));
}

/* Taps that cannot be delivered within SIFA_PL_TAP_FRESH_MS are dropped, never late. */
static void t_sim_no_late_taps(void)
{
	sim_reset(0, 0, 5);
	uint32_t now = 0;
	run_until(&now, 1500);
	S.dead = true;
	sifa_pl_tap(&S.pl, now, 0, 0x14, 50);
	run_until(&now, now + 2000);
	S.dead = false;
	run_until(&now, now + 3000);
	CHECK_EQ(S.host.ndowns, 0);
	CHECK_EQ(S.pl.st.expired, 1);
}

/* T10: receiver reboot forces a new session; frames recorded before are replayed by an
 * attacker after the reboot and must not trigger anything. */
static void t_sim_rx_reboot_and_replay(void)
{
	sim_reset(0, 0, 3);
	uint32_t now = 0;
	run_until(&now, 1500);
	S.recording = true;
	for (int i = 0; i < 5; i++) {
		sifa_pl_tap(&S.pl, now, 0, (uint8_t)(0x04 + i), 50);
		run_until(&now, now + 200);
	}
	S.recording = false;
	CHECK_EQ(S.host.ndowns, 5);
	uint32_t old_session = S.pl.session;
	/* receiver unplugged and plugged again */
	rx_boot();
	int before = S.host.ndowns;
	/* attacker replays everything recorded (straight into the receiver) */
	for (int i = 0; i < S.nrec; i++) {
		sifa_rx_on_frame(&S.rx, now, S.rec[i], S.rec_len[i]);
		rx_refill();
	}
	run_until(&now, now + 200);
	CHECK_EQ(S.host.ndowns, before);
	/* the very first tap after the reboot is still delivered (resync + resend) */
	sifa_pl_tap(&S.pl, now, 0, 0x1D, 50);
	run_until(&now, now + 300);
	CHECK_EQ(S.host.ndowns, before + 1);
	CHECK(S.pl.session > old_session);
	CHECK(S.pl.st.resync >= 1);
	/* replay again into the live session: still nothing */
	for (int i = 0; i < S.nrec; i++) {
		sifa_rx_on_frame(&S.rx, now, S.rec[i], S.rec_len[i]);
	}
	run_until(&now, now + 300);
	CHECK_EQ(S.host.ndowns, before + 1);
	/* pedal reboot: new epoch, accepted without resync */
	pedal_boot();
	run_until(&now, now + 1500);
	sifa_pl_tap(&S.pl, now, 0, 0x1C, 50);
	run_until(&now, now + 300);
	CHECK_EQ(S.host.ndowns, before + 2);
}

/* T10: frames from a device with another key, or tampered, never reach the host. */
static void t_sim_foreign(void)
{
	sim_reset(0, 0, 11);
	uint32_t now = 0;
	run_until(&now, 1500);
	sifa_link_msg_t m = {0};
	m.type = SIFA_MSG_TAP;
	m.dev_id = PEDAL_ID;
	m.session = S.pl.session + 100;
	m.seq = 1;
	m.len = 4;
	m.payload[1] = 0x14;
	m.payload[2] = 50;
	uint8_t bad[16] = {0};
	uint8_t f[SIFA_LINK_MAX_FRAME];
	size_t n = sifa_link_seal(bad, SIFA_DIR_UP, &m, f, sizeof(f));
	sifa_rx_on_frame(&S.rx, now, f, n);
	m.dev_id = 0x12345678; /* other pedal id */
	n = sifa_link_seal(KEY, SIFA_DIR_UP, &m, f, sizeof(f));
	sifa_rx_on_frame(&S.rx, now, f, n);
	run_until(&now, now + 200);
	CHECK_EQ(S.host.ndowns, 0);
	CHECK_EQ(S.rx.st.auth_fail, 1);
	CHECK_EQ(S.rx.st.foreign, 1);
}

/* T08 (protocol part): a configuration frame of maximum size crosses the ESB tunnel in
 * both directions over a lossy link. */
static void t_sim_config_tunnel(void)
{
	sim_reset(20, 20, 2024);
	uint32_t now = 0;
	run_until(&now, 1500);
	sifa_cp_frame_t req = {0};
	req.cmd = SIFA_CP_SET_CONFIG;
	req.target = SIFA_CP_TARGET_PEDAL;
	req.txn = 42;
	req.len = SIFA_CP_MAX_PAYLOAD;
	for (int i = 0; i < req.len; i++) {
		req.payload[i] = (uint8_t)(i ^ 0x5A);
	}
	S.cp_req_len = sifa_cp_encode(&req, S.cp_req, sizeof(S.cp_req));
	CHECK(sifa_rx_forward_cp(&S.rx, S.cp_req, S.cp_req_len));
	S.rx.want_config_window = true;
	uint32_t start = now;
	/* receiver can only talk when the pedal polls: game profile polls every 1 s */
	while (S.cp_responses == 0 && now < start + 20000) {
		step(now++);
	}
	CHECK_EQ(S.cp_requests_at_pedal, 1);
	CHECK_EQ(S.cp_responses, 1);
	sifa_cp_frame_t resp;
	CHECK_EQ(sifa_cp_decode(S.cp_resp, S.cp_resp_len, &resp), SIFA_CP_OK);
	CHECK_EQ(resp.cmd, SIFA_CP_SET_CONFIG | SIFA_CP_RESP);
	CHECK_EQ(resp.txn, 42);
	CHECK(memcmp(resp.payload, req.payload, req.len) == 0);
	printf("  config tunnel 267 B each way with 20%% loss: %u ms\n", now - start);
	/* pedal now polls fast for a while */
	CHECK(sifa_pl_in_config(&S.pl, now));
	/* second request goes much faster inside the config window */
	S.cp_responses = 0;
	CHECK(sifa_rx_forward_cp(&S.rx, S.cp_req, S.cp_req_len));
	start = now;
	while (S.cp_responses == 0 && now < start + 20000) {
		step(now++);
	}
	CHECK_EQ(S.cp_responses, 1);
	printf("  second request inside config window: %u ms\n", now - start);
	CHECK(now - start < 3000);
}

/* Engine + link: macro executes exactly once at the receiver, even with ACK loss. */
static sifa_pedal_link_t *g_pl;
static uint32_t *g_now;
static void ps_tap(void *c, uint8_t m, uint8_t u, uint16_t p)
{
	(void)c;
	sifa_pl_tap(g_pl, *g_now, m, u, p);
}
static void ps_state(void *c, const sifa_kbd_report_t *r)
{
	(void)c;
	sifa_pl_state(g_pl, *g_now, r);
}
static void ps_rel(void *c)
{
	(void)c;
	sifa_pl_release_all(g_pl, *g_now);
}

static void t_sim_macro_once(void)
{
	sim_reset(10, 40, 77);
	uint32_t now = 0;
	run_until(&now, 1500);
	sifa_config_t cfg;
	sifa_config_default(&cfg);
	cfg.trigger_mode = SIFA_TRIG_MACRO;
	cfg.macro_len = 3;
	cfg.macro[0] = (sifa_macro_step_t){SIFA_STEP_TAP, 0, 0x04};
	cfg.macro[1] = (sifa_macro_step_t){SIFA_STEP_WAIT, 0, 100};
	cfg.macro[2] = (sifa_macro_step_t){SIFA_STEP_TAP, 0, 0x05};
	cfg.macro_repeat = 3;
	CHECK_EQ(sifa_config_validate(&cfg), SIFA_CFG_OK);
	g_pl = &S.pl;
	g_now = &now;
	sifa_sink_t sink = {ps_tap, ps_state, ps_rel, NULL};
	sifa_engine_t e;
	sifa_engine_init(&e, &cfg, &sink);
	sifa_engine_on_pedal(&e, now, true);
	for (uint32_t end = now + 3000; now < end; now++) {
		uint32_t nx;
		sifa_engine_tick(&e, now, &nx);
		step(now);
	}
	CHECK_EQ(S.host.ndowns, 6);
	CHECK(sifa_report_is_empty(&S.host.host));
}

void run_sim_tests(void)
{
	RUN(t_sim_taps_lossy);
	RUN(t_sim_hold_disconnect);
	RUN(t_sim_hold_resume);
	RUN(t_sim_no_late_taps);
	RUN(t_sim_rx_reboot_and_replay);
	RUN(t_sim_foreign);
	RUN(t_sim_config_tunnel);
	RUN(t_sim_macro_once);
}
