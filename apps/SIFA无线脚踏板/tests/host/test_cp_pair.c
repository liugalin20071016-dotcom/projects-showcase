/*
 * Host tests for the pedal configuration command handler (pedal_cp) and for the
 * 2.4 GHz pairing state machines (pair). Protocol logic only, mock crypto.
 */
#include <string.h>

#include "sifa/cp.h"
#include "sifa/cp_payload.h"
#include "sifa/hid.h"
#include "sifa/pair.h"
#include "sifa/pedal_cp.h"
#include "sifa/util.h"
#include "test.h"

void mock_crypto_seed(uint32_t s);

/* ---- pedal_cp ------------------------------------------------------------------ */

typedef struct {
	sifa_config_t stored;
	int saves;
	int fail_save;
	int applied;
	int released;
	int reboots;
	int pair_starts;
	int unpairs;
} pdev_t;

static int dev_save(void *ctx, const sifa_config_t *cfg)
{
	pdev_t *d = ctx;
	if (d->fail_save) {
		return -5;
	}
	d->stored = *cfg;
	d->saves++;
	return 0;
}
static void dev_applied(void *ctx) { ((pdev_t *)ctx)->applied++; }
static void dev_hello(void *ctx, uint8_t out[32])
{
	out[SIFA_HELLO_CP_VERSION] = SIFA_CP_VERSION;
	out[SIFA_HELLO_ROLE] = SIFA_ROLE_PEDAL;
}
static void dev_status(void *ctx, uint8_t *out) { out[SIFA_PST_MODE] = SIFA_MODE_USB; }
static uint8_t dev_diag(void *ctx, uint32_t *out, uint8_t max)
{
	for (uint8_t i = 0; i < 3 && i < max; i++) {
		out[i] = 100u + i;
	}
	return 3;
}
static void dev_release(void *ctx) { ((pdev_t *)ctx)->released++; }
static void dev_reboot(void *ctx) { ((pdev_t *)ctx)->reboots++; }
static int dev_pair(void *ctx) { ((pdev_t *)ctx)->pair_starts++; return 0; }
static int dev_unpair(void *ctx) { ((pdev_t *)ctx)->unpairs++; return 0; }

static sifa_cp_frame_t rsp;

static int call(sifa_pcp_t *p, bool via_link, uint8_t cmd, uint16_t txn, const uint8_t *pl,
		uint16_t n)
{
	static sifa_cp_frame_t f;
	uint8_t req[SIFA_CP_MAX_FRAME], out[SIFA_CP_MAX_FRAME];
	memset(&f, 0, sizeof(f));
	f.cmd = cmd;
	f.target = via_link ? SIFA_CP_TARGET_PEDAL : SIFA_CP_TARGET_SELF;
	f.txn = txn;
	f.len = n;
	if (n) {
		memcpy(f.payload, pl, n);
	}
	size_t rl = sifa_cp_encode(&f, req, sizeof(req));
	size_t ol = sifa_pcp_handle(p, via_link, req, rl, out, sizeof(out));
	if (ol == 0) {
		return -1;
	}
	if (sifa_cp_decode(out, ol, &rsp) != SIFA_CP_OK) {
		return -2;
	}
	CHECK_EQ(rsp.cmd, cmd | SIFA_CP_RESP);
	CHECK_EQ(rsp.txn, txn);
	CHECK_EQ(rsp.target, f.target);
	return rsp.status;
}

static uint16_t set_req(uint8_t *buf, uint32_t base, const sifa_config_t *c)
{
	sifa_put_le32(buf, base);
	return (uint16_t)(4 + sifa_config_encode(c, &buf[4], SIFA_CP_MAX_PAYLOAD - 4));
}

static void test_pcp_basic(void)
{
	pdev_t d;
	memset(&d, 0, sizeof(d));
	sifa_config_t cfg;
	sifa_config_default(&cfg);
	sifa_pcp_cb_t cb = {dev_save, dev_applied, dev_hello, dev_status, dev_diag, dev_release,
			    dev_reboot, dev_pair, dev_unpair, &d};
	sifa_pcp_t p;
	sifa_pcp_init(&p, &cfg, &cb);

	CHECK_EQ(call(&p, false, SIFA_CP_HELLO, 1, NULL, 0), SIFA_CP_OK);
	CHECK_EQ(rsp.len, SIFA_CP_HELLO_LEN);
	CHECK_EQ(rsp.payload[SIFA_HELLO_ROLE], SIFA_ROLE_PEDAL);

	CHECK_EQ(call(&p, false, SIFA_CP_GET_CONFIG, 2, NULL, 0), SIFA_CP_OK);
	sifa_config_t got;
	CHECK_EQ(sifa_config_decode(rsp.payload, rsp.len, &got), SIFA_CFG_OK);
	CHECK_EQ(got.key_usage, SIFA_HID_USAGE_Q);
	CHECK_EQ(got.revision, 0);

	/* edit: hold mode, key A + LSHIFT */
	sifa_config_t want = got;
	want.trigger_mode = SIFA_TRIG_HOLD;
	want.key_usage = SIFA_HID_USAGE_A;
	want.key_mods = SIFA_MOD_LSHIFT;
	want.revision = 777; /* ignored by the device */
	uint8_t pl[SIFA_CP_MAX_PAYLOAD];
	uint16_t n = set_req(pl, 0, &want);
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 3, pl, n), SIFA_CP_OK);
	CHECK_EQ(sifa_get_le32(rsp.payload), 1);
	CHECK_EQ(cfg.revision, 1);
	CHECK_EQ(cfg.key_usage, SIFA_HID_USAGE_A);
	CHECK_EQ(d.saves, 1);
	CHECK_EQ(d.stored.revision, 1);
	CHECK_EQ(d.applied, 1);

	/* retransmission of the same transaction: same answer, no second write */
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 3, pl, n), SIFA_CP_OK);
	CHECK_EQ(sifa_get_le32(rsp.payload), 1);
	CHECK_EQ(d.saves, 1);

	/* a second editor still based on revision 0 must get a conflict */
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 4, pl, n), SIFA_CP_E_CONFLICT);
	CHECK_EQ(sifa_get_le32(rsp.payload), 1);
	CHECK_EQ(d.saves, 1);

	/* invalid content is refused with the config error code, old config kept */
	sifa_config_t bad = want;
	bad.pulse_ms = 5;
	uint8_t raw[SIFA_CP_MAX_PAYLOAD];
	sifa_put_le32(raw, 1);
	/* encode bypasses validation, decode on the device must reject it */
	uint16_t bn = (uint16_t)(4 + sifa_config_encode(&bad, &raw[4], sizeof(raw) - 4));
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 5, raw, bn), SIFA_CP_E_PARAM);
	CHECK_EQ(rsp.len, 1);
	CHECK_EQ(rsp.payload[0], SIFA_CFG_ERR_PULSE);
	CHECK_EQ(cfg.pulse_ms, SIFA_PULSE_DEF_MS);

	/* corrupted blob (crc) */
	raw[10] ^= 0x01;
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 6, raw, bn), SIFA_CP_E_PARAM);

	/* storage failure keeps the old configuration active */
	d.fail_save = 1;
	sifa_config_t w2 = want;
	w2.key_usage = 0x05;
	n = set_req(pl, 1, &w2);
	CHECK_EQ(call(&p, false, SIFA_CP_SET_CONFIG, 7, pl, n), SIFA_CP_E_STORAGE);
	CHECK_EQ(cfg.key_usage, SIFA_HID_USAGE_A);
	CHECK_EQ(cfg.revision, 1);
	d.fail_save = 0;

	/* reset requires the confirmation word */
	CHECK_EQ(call(&p, false, SIFA_CP_RESET_CONFIG, 8, NULL, 0), SIFA_CP_E_CONFIRM);
	uint8_t magic[4];
	sifa_put_le32(magic, SIFA_CP_CONFIRM_MAGIC);
	CHECK_EQ(call(&p, false, SIFA_CP_RESET_CONFIG, 9, magic, 4), SIFA_CP_OK);
	CHECK_EQ(cfg.key_usage, SIFA_HID_USAGE_Q);
	CHECK_EQ(cfg.revision, 2); /* revision keeps increasing: stale editors conflict */

	CHECK_EQ(call(&p, false, SIFA_CP_GET_DIAG, 10, NULL, 0), SIFA_CP_OK);
	CHECK_EQ(rsp.payload[0], 3);
	CHECK_EQ(sifa_get_le32(&rsp.payload[1 + 4 * 2]), 102);

	CHECK_EQ(call(&p, false, SIFA_CP_RELEASE_ALL, 11, NULL, 0), SIFA_CP_OK);
	CHECK_EQ(d.released, 1);
	CHECK_EQ(call(&p, false, SIFA_CP_REBOOT, 12, NULL, 0), SIFA_CP_E_CONFIRM);
	CHECK_EQ(d.reboots, 0);
	CHECK_EQ(call(&p, false, SIFA_CP_REBOOT, 13, magic, 4), SIFA_CP_OK);
	CHECK_EQ(d.reboots, 1);

	/* pairing cannot be started through the link it would replace */
	CHECK_EQ(call(&p, true, SIFA_CP_PAIR_START, 14, NULL, 0), SIFA_CP_E_UNSUPPORTED);
	CHECK_EQ(d.pair_starts, 0);
	CHECK_EQ(call(&p, false, SIFA_CP_PAIR_START, 15, NULL, 0), SIFA_CP_OK);
	CHECK_EQ(d.pair_starts, 1);
	CHECK_EQ(call(&p, false, SIFA_CP_UNPAIR, 16, magic, 4), SIFA_CP_OK);
	CHECK_EQ(d.unpairs, 1);

	CHECK_EQ(call(&p, false, 0x55, 17, NULL, 0), SIFA_CP_E_UNKNOWN_CMD);
}

static void test_pcp_garbage(void)
{
	pdev_t d;
	memset(&d, 0, sizeof(d));
	sifa_config_t cfg;
	sifa_config_default(&cfg);
	sifa_pcp_cb_t cb = {dev_save, dev_applied, dev_hello, dev_status, dev_diag, dev_release,
			    dev_reboot, dev_pair, dev_unpair, &d};
	sifa_pcp_t p;
	sifa_pcp_init(&p, &cfg, &cb);
	uint8_t out[SIFA_CP_MAX_FRAME];
	uint8_t junk[5] = {1, 2, 3, 4, 5};
	CHECK_EQ(sifa_pcp_handle(&p, false, junk, sizeof(junk), out, sizeof(out)), 0);

	/* valid header but bad CRC: answered with E_FRAME and the request's txn */
	sifa_cp_frame_t f;
	memset(&f, 0, sizeof(f));
	f.cmd = SIFA_CP_GET_CONFIG;
	f.txn = 0xBEEF;
	uint8_t req[64];
	size_t n = sifa_cp_encode(&f, req, sizeof(req));
	req[n - 1] ^= 0xFF;
	size_t ol = sifa_pcp_handle(&p, false, req, n, out, sizeof(out));
	CHECK(ol > 0);
	sifa_cp_frame_t r;
	CHECK_EQ(sifa_cp_decode(out, ol, &r), SIFA_CP_OK);
	CHECK_EQ(r.status, SIFA_CP_E_FRAME);
	CHECK_EQ(r.txn, 0xBEEF);

	/* wrong version */
	n = sifa_cp_encode(&f, req, sizeof(req));
	req[1] = 9;
	ol = sifa_pcp_handle(&p, false, req, n, out, sizeof(out));
	CHECK_EQ(sifa_cp_decode(out, ol, &r), SIFA_CP_OK);
	CHECK_EQ(r.status, SIFA_CP_E_VERSION);
	/* responses are never executed as requests */
	f.cmd = SIFA_CP_RESET_CONFIG | SIFA_CP_RESP;
	n = sifa_cp_encode(&f, req, sizeof(req));
	CHECK_EQ(sifa_pcp_handle(&p, false, req, n, out, sizeof(out)), 0);
	CHECK_EQ(d.saves, 0);
}

/* ---- pairing ------------------------------------------------------------------- */

static uint32_t rng2 = 7;
static int lossy(int pct)
{
	rng2 ^= rng2 << 13;
	rng2 ^= rng2 >> 17;
	rng2 ^= rng2 << 5;
	return (int)(rng2 % 100) < pct;
}

/* ESB-like exchange: the ACK carries what the receiver queued before the packet */
static int run_pairing(sifa_pp_t *pp, sifa_rp_t *rp, int loss, uint32_t *now_io, int *commits)
{
	uint8_t f[SIFA_LINK_MAX_FRAME], ack[SIFA_LINK_MAX_FRAME];
	size_t fl, al;
	uint32_t now = *now_io;
	for (int i = 0; i < 2000 && (pp->state == SIFA_PP_REQ || pp->state == SIFA_PP_CONFIRM);
	     i++) {
		now += 5;
		sifa_rp_tick(rp, now);
		if (!sifa_pp_next_frame(pp, now, f, &fl)) {
			continue;
		}
		if (lossy(loss)) {
			sifa_pp_tx_done(pp, now, false, NULL, 0);
			continue;
		}
		bool have_ack = sifa_rp_ack_payload(rp, ack, &al);
		if (sifa_rp_on_frame(rp, now, f, fl)) {
			(*commits)++;
		}
		if (lossy(loss)) {
			sifa_pp_tx_done(pp, now, false, NULL, 0);
			continue;
		}
		sifa_pp_tx_done(pp, now, true, have_ack ? ack : NULL, have_ack ? al : 0);
	}
	*now_io = now;
	return pp->state;
}

static void test_pair_ok(void)
{
	mock_crypto_seed(99);
	static sifa_pp_t pp;
	static sifa_rp_t rp;
	memset(&pp, 0, sizeof(pp));
	memset(&rp, 0, sizeof(rp));
	uint32_t now = 1000;
	int commits = 0;
	CHECK_EQ(sifa_rp_start(&rp, 0x0D0D0001u, now), 0);
	CHECK_EQ(sifa_pp_start(&pp, 0xA1B2C3D4u, now), 0);
	CHECK_EQ(run_pairing(&pp, &rp, 30, &now, &commits), SIFA_PP_DONE);
	CHECK_EQ(commits, 1);
	CHECK(rp.committed);
	CHECK_EQ(memcmp(pp.res.key, rp.res.key, 16), 0);
	CHECK_EQ(pp.res.rx_id, 0x0D0D0001u);
	CHECK_EQ(rp.res.pedal_id, 0xA1B2C3D4u);
	CHECK_EQ(pp.res.channel, rp.res.channel);
	CHECK_EQ(memcmp(pp.res.addr, rp.res.addr, 4), 0);
	CHECK(pp.res.channel <= 100);
	/* window closes after linger */
	CHECK(sifa_rp_tick(&rp, now + 1));
	CHECK(!sifa_rp_tick(&rp, now + SIFA_PAIR_LINGER_MS + 10));
	CHECK_EQ(rp.state, SIFA_RP_CLOSED);
}

static void test_pair_timeout_and_intruder(void)
{
	mock_crypto_seed(5);
	static sifa_pp_t pp;
	static sifa_rp_t rp;
	memset(&pp, 0, sizeof(pp));
	memset(&rp, 0, sizeof(rp));
	uint32_t now = 0;
	int commits = 0;
	/* receiver not in pairing mode: pedal gives up after the window */
	CHECK_EQ(sifa_pp_start(&pp, 0x11111111u, now), 0);
	uint8_t f[SIFA_LINK_MAX_FRAME];
	size_t fl;
	while (sifa_pp_next_frame(&pp, now, f, &fl)) {
		sifa_pp_tx_done(&pp, now, true, NULL, 0);
		now += 50;
	}
	CHECK_EQ(pp.state, SIFA_PP_FAILED);
	CHECK(now >= SIFA_PAIR_WINDOW_MS);

	/* a forged PAIR_CONFIRM (wrong key) never commits */
	CHECK_EQ(sifa_rp_start(&rp, 0x22u, now), 0);
	CHECK_EQ(sifa_pp_start(&pp, 0x11111111u, now), 0);
	sifa_pp_next_frame(&pp, now, f, &fl);
	sifa_rp_on_frame(&rp, now, f, fl); /* rp RESPONDED */
	CHECK_EQ(rp.state, SIFA_RP_RESPONDED);
	sifa_link_msg_t m;
	memset(&m, 0, sizeof(m));
	m.type = SIFA_MSG_PAIR_CONFIRM;
	m.dev_id = 0x11111111u;
	m.session = 0;
	m.seq = 9;
	m.len = 8;
	sifa_put_le32(m.payload, 0x22u);
	sifa_put_le32(&m.payload[4], 0x11111111u);
	uint8_t wrong[16] = {1};
	fl = sifa_link_seal(wrong, SIFA_DIR_UP, &m, f, sizeof(f));
	CHECK(!sifa_rp_on_frame(&rp, now, f, fl));
	CHECK(!rp.committed);
	CHECK(rp.rejected >= 1);

	/* a second pedal inside the same window is ignored, first one completes */
	static sifa_pp_t other;
	memset(&other, 0, sizeof(other));
	sifa_pp_start(&other, 0x33333333u, now);
	sifa_pp_next_frame(&other, now, f, &fl);
	uint32_t rej = rp.rejected;
	sifa_rp_on_frame(&rp, now, f, fl);
	CHECK_EQ(rp.rejected, rej + 1);
	CHECK_EQ(rp.res.pedal_id, 0x11111111u);
	CHECK_EQ(run_pairing(&pp, &rp, 0, &now, &commits), SIFA_PP_DONE);
	CHECK_EQ(commits, 1);

	/* receiver window expiry without a pedal */
	CHECK_EQ(sifa_rp_start(&rp, 0x44u, 0), 0);
	CHECK(sifa_rp_tick(&rp, 100));
	CHECK(!sifa_rp_tick(&rp, SIFA_PAIR_WINDOW_MS + 1));
	CHECK(!rp.committed);
}

static void test_pair_radio_pick(void)
{
	for (uint32_t s = 1; s < 200; s++) {
		mock_crypto_seed(s);
		uint8_t ch, a[4];
		CHECK_EQ(sifa_pair_pick_radio(&ch, a), 0);
		CHECK(ch != SIFA_PAIR_CHANNEL && ch <= 100);
		for (int i = 0; i < 4; i++) {
			CHECK(a[i] != 0 && a[i] != 0xFF && a[i] != 0x55 && a[i] != 0xAA);
		}
	}
}

void run_cp_pair_tests(void)
{
	RUN(test_pcp_basic);
	RUN(test_pcp_garbage);
	RUN(test_pair_ok);
	RUN(test_pair_timeout_and_intruder);
	RUN(test_pair_radio_pick);
}
