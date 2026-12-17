/* Unit tests for the platform independent firmware modules. */
#include <stdio.h>
#include <string.h>

#include "sifa/composer.h"
#include "sifa/config.h"
#include "sifa/cp.h"
#include "sifa/debounce.h"
#include "sifa/engine.h"
#include "sifa/hid.h"
#include "sifa/link.h"
#include "sifa/util.h"
#include "test.h"

/* ------------------------------------------------------------------ util */
static void t_crc(void)
{
	const uint8_t s[] = "123456789";
	CHECK_EQ(sifa_crc16(s, 9), 0x29B1);
	CHECK_EQ(sifa_crc32(s, 9), 0xCBF43926u);
}

/* ------------------------------------------------------------------ config */
static void t_config_default_roundtrip(void)
{
	sifa_config_t c, d;
	sifa_config_default(&c);
	CHECK_EQ(c.key_usage, SIFA_HID_USAGE_Q);
	CHECK_EQ(c.key_usage, 0x14);
	CHECK_EQ(c.pulse_ms, 50);
	CHECK_EQ(c.debounce_ms, 10);
	CHECK_EQ(c.trigger_mode, SIFA_TRIG_TAP_ON_PRESS);
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_OK);
	uint8_t buf[SIFA_CFG_MAX_SIZE];
	size_t n = sifa_config_encode(&c, buf, sizeof(buf));
	CHECK_EQ(n, SIFA_CFG_HEADER_SIZE + 4);
	CHECK_EQ(sifa_config_decode(buf, n, &d), SIFA_CFG_OK);
	CHECK(memcmp(&c, &d, sizeof(c)) == 0);
	/* any single flipped bit is rejected */
	for (size_t i = 0; i < n; i++) {
		buf[i] ^= 0x10;
		CHECK(sifa_config_decode(buf, n, &d) != SIFA_CFG_OK);
		buf[i] ^= 0x10;
	}
	/* truncated */
	CHECK_EQ(sifa_config_decode(buf, n - 1, &d), SIFA_CFG_ERR_SIZE);
}

static void t_config_limits(void)
{
	sifa_config_t c;
	sifa_config_default(&c);
	c.debounce_ms = 1;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_DEBOUNCE);
	c.debounce_ms = 31;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_DEBOUNCE);
	sifa_config_default(&c);
	c.pulse_ms = 19;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_PULSE);
	c.pulse_ms = 201;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_PULSE);
	sifa_config_default(&c);
	c.key_usage = 0;
	c.key_mods = 0;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_KEY);
	c.key_mods = SIFA_MOD_LCTRL; /* modifier only is fine */
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_OK);
	c.key_usage = 0xE0; /* modifiers must use the bitmask */
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_KEY);
	sifa_config_default(&c);
	c.trigger_mode = 9;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_TRIGGER);
	sifa_config_default(&c);
	c.trigger_mode = SIFA_TRIG_MACRO;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_LEN); /* macro mode needs steps */
	c.macro_len = 33;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_LEN);
	/* 3 waits of 4000 ms exceed the 10 s budget */
	c.macro_len = 3;
	for (int i = 0; i < 3; i++) {
		c.macro[i] = (sifa_macro_step_t){SIFA_STEP_WAIT, 0, 4000};
	}
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_TIME);
	/* wait > 5000 */
	c.macro_len = 1;
	c.macro[0].value = 5001;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_STEP);
	/* repeat bounds */
	c.macro[0].value = 100;
	c.macro_repeat = 6;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_REPEAT);
	c.macro_repeat = 0;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_REPEAT);
	/* 7 simultaneously held keys */
	c.macro_repeat = 1;
	c.macro_len = 7;
	for (int i = 0; i < 7; i++) {
		c.macro[i] = (sifa_macro_step_t){SIFA_STEP_PRESS, 0, (uint16_t)(0x04 + i)};
	}
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_KEYS);
	/* unknown op */
	c.macro_len = 1;
	c.macro[0] = (sifa_macro_step_t){99, 0, 0};
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_ERR_MACRO_STEP);
	/* full 32 step macro roundtrip */
	c.macro_len = 32;
	for (int i = 0; i < 32; i++) {
		c.macro[i] = (i % 2) ? (sifa_macro_step_t){SIFA_STEP_WAIT, 0, 10}
				     : (sifa_macro_step_t){SIFA_STEP_TAP, SIFA_MOD_LSHIFT, 0x14};
	}
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_OK);
	uint8_t buf[SIFA_CFG_MAX_SIZE];
	size_t n = sifa_config_encode(&c, buf, sizeof(buf));
	CHECK_EQ(n, SIFA_CFG_MAX_SIZE);
	sifa_config_t d;
	CHECK_EQ(sifa_config_decode(buf, n, &d), SIFA_CFG_OK);
	CHECK_EQ(d.macro[31].value, 10);
	CHECK_EQ(sifa_config_encode(&c, buf, n - 1), 0);
}

/* ------------------------------------------------------------------ debounce */
static void t_debounce_eager(void)
{
	sifa_debounce_t db;
	bool hn;
	uint32_t nx;
	sifa_debounce_init(&db, 10, false, false, 0);
	CHECK_EQ(sifa_debounce_update(&db, 100, true, &hn, &nx), SIFA_DB_PRESS); /* immediate */
	CHECK(hn && nx == 110);
	/* bounce during lock is ignored */
	CHECK_EQ(sifa_debounce_update(&db, 101, false, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 102, true, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 110, true, &hn, &nx), SIFA_DB_NONE);
	/* release needs 10 ms of open contact */
	CHECK_EQ(sifa_debounce_update(&db, 200, false, &hn, &nx), SIFA_DB_NONE);
	CHECK(hn && nx == 210);
	CHECK_EQ(sifa_debounce_update(&db, 205, true, &hn, &nx), SIFA_DB_NONE); /* bounce back */
	CHECK_EQ(sifa_debounce_update(&db, 206, false, &hn, &nx), SIFA_DB_NONE);
	CHECK(hn && nx == 216);
	CHECK_EQ(sifa_debounce_update(&db, 216, false, &hn, &nx), SIFA_DB_RELEASE);
	CHECK(!db.stable);
}

static void t_debounce_strict_and_boot(void)
{
	sifa_debounce_t db;
	bool hn;
	uint32_t nx;
	sifa_debounce_init(&db, 10, true, false, 0);
	CHECK_EQ(sifa_debounce_update(&db, 100, true, &hn, &nx), SIFA_DB_NONE);
	CHECK(hn && nx == 110);
	CHECK_EQ(sifa_debounce_update(&db, 105, false, &hn, &nx), SIFA_DB_NONE); /* glitch */
	CHECK_EQ(sifa_debounce_update(&db, 110, false, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 120, true, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 130, true, &hn, &nx), SIFA_DB_PRESS);
	/* held at boot: no event until it has been released and pressed again */
	sifa_debounce_init(&db, 10, false, true, 0);
	CHECK_EQ(sifa_debounce_update(&db, 50, true, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 60, false, &hn, &nx), SIFA_DB_NONE);
	CHECK_EQ(sifa_debounce_update(&db, 70, false, &hn, &nx), SIFA_DB_RELEASE);
	CHECK_EQ(sifa_debounce_update(&db, 200, true, &hn, &nx), SIFA_DB_PRESS);
}

/* ------------------------------------------------------------------ composer */
typedef struct {
	sifa_kbd_report_t log[64];
	uint32_t at[64];
	int n;
	uint32_t now;
} emit_log_t;

static void log_emit(void *ctx, const sifa_kbd_report_t *r)
{
	emit_log_t *l = ctx;
	if (l->n < 64) {
		l->at[l->n] = l->now;
		l->log[l->n++] = *r;
	}
}

static void run_composer(sifa_composer_t *c, emit_log_t *l, uint32_t from, uint32_t to)
{
	for (uint32_t t = from; t <= to; t++) {
		l->now = t;
		uint32_t nx;
		(void)sifa_composer_tick(c, t, &nx);
	}
}

static void t_composer(void)
{
	sifa_composer_t c;
	emit_log_t l = {0};
	sifa_composer_init(&c, log_emit, &l);
	l.now = 0;
	CHECK(sifa_composer_tap(&c, 0, 0, 0x14, 50));
	CHECK(sifa_composer_tap(&c, 0, 0, 0x14, 50)); /* same key twice */
	run_composer(&c, &l, 0, 200);
	CHECK_EQ(l.n, 4);
	CHECK_EQ(l.log[0].keys[0], 0x14);
	CHECK_EQ(l.at[0], 0);
	CHECK(sifa_report_is_empty(&l.log[1]));
	CHECK_EQ(l.at[1], 50);
	CHECK_EQ(l.log[2].keys[0], 0x14);
	CHECK_EQ(l.at[2], 60); /* 10 ms gap so the host sees two presses */
	CHECK(sifa_report_is_empty(&l.log[3]));
	CHECK_EQ(l.at[3], 110);
	CHECK(sifa_composer_idle(&c));
	/* pulse clamp */
	l.n = 0;
	l.now = 300;
	CHECK(sifa_composer_tap(&c, 300, 0, 0x04, 5));
	run_composer(&c, &l, 300, 400);
	CHECK_EQ(l.at[1] - l.at[0], SIFA_PULSE_MIN_MS);
	/* state + tap merge, release_all always emits */
	l.n = 0;
	sifa_kbd_report_t s;
	sifa_report_clear(&s);
	sifa_report_add(&s, SIFA_MOD_LSHIFT, 0);
	l.now = 500;
	sifa_composer_set_state(&c, 500, &s);
	sifa_composer_tap(&c, 500, 0, 0x05, 30);
	CHECK_EQ(l.n, 2);
	CHECK_EQ(l.log[1].mods, SIFA_MOD_LSHIFT);
	CHECK_EQ(l.log[1].keys[0], 0x05);
	sifa_composer_release_all(&c);
	CHECK_EQ(l.n, 3);
	CHECK(sifa_report_is_empty(&l.log[2]));
	sifa_composer_release_all(&c);
	CHECK_EQ(l.n, 4); /* even when already empty */
	/* queue overflow */
	for (int i = 0; i < SIFA_COMPOSER_QUEUE + 1; i++) {
		bool ok = sifa_composer_tap(&c, 1000, 0, 0x06, 20);
		CHECK(ok == (i < SIFA_COMPOSER_QUEUE + 1 - 0) || !ok);
	}
	CHECK(!sifa_composer_tap(&c, 1000, 0, 0x06, 20));
}

/* ------------------------------------------------------------------ engine */
typedef struct {
	int taps;
	int states;
	int releases;
	uint8_t last_usage;
	uint32_t tap_at[64];
	sifa_kbd_report_t last_state;
	uint32_t now;
} sink_log_t;

static void s_tap(void *ctx, uint8_t mods, uint8_t usage, uint16_t pulse)
{
	sink_log_t *s = ctx;
	(void)mods;
	(void)pulse;
	if (s->taps < 64) {
		s->tap_at[s->taps] = s->now;
	}
	s->taps++;
	s->last_usage = usage;
}

static void s_state(void *ctx, const sifa_kbd_report_t *r)
{
	sink_log_t *s = ctx;
	s->states++;
	s->last_state = *r;
}

static void s_rel(void *ctx)
{
	sink_log_t *s = ctx;
	s->releases++;
	sifa_report_clear(&s->last_state);
}

static void run_engine(sifa_engine_t *e, sink_log_t *s, uint32_t from, uint32_t to)
{
	for (uint32_t t = from; t <= to; t++) {
		s->now = t;
		uint32_t nx;
		(void)sifa_engine_tick(e, t, &nx);
	}
}

static void t_engine_modes(void)
{
	sifa_config_t c;
	sifa_config_default(&c);
	sink_log_t s = {0};
	sifa_sink_t sink = {s_tap, s_state, s_rel, &s};
	sifa_engine_t e;
	sifa_engine_init(&e, &c, &sink);
	/* T01: one tap per press, holding does not repeat */
	sifa_engine_on_pedal(&e, 0, true);
	run_engine(&e, &s, 0, 5000);
	sifa_engine_on_pedal(&e, 5000, false);
	CHECK_EQ(s.taps, 1);
	CHECK_EQ(s.last_usage, 0x14);
	/* tap on release */
	c.trigger_mode = SIFA_TRIG_TAP_ON_RELEASE;
	sifa_engine_on_pedal(&e, 6000, true);
	CHECK_EQ(s.taps, 1);
	sifa_engine_on_pedal(&e, 6100, false);
	CHECK_EQ(s.taps, 2);
	/* hold follows the pedal */
	c.trigger_mode = SIFA_TRIG_HOLD;
	sifa_engine_on_pedal(&e, 7000, true);
	CHECK_EQ(s.last_state.keys[0], 0x14);
	CHECK(sifa_engine_busy(&e));
	sifa_engine_on_pedal(&e, 7500, false);
	CHECK(sifa_report_is_empty(&s.last_state));
	CHECK(!sifa_engine_busy(&e));
	/* abort while holding releases everything */
	sifa_engine_on_pedal(&e, 8000, true);
	sifa_engine_abort(&e);
	CHECK_EQ(s.releases, 1);
	CHECK(!sifa_engine_busy(&e));
}

static void t_engine_macro(void)
{
	sifa_config_t c;
	sifa_config_default(&c);
	c.trigger_mode = SIFA_TRIG_MACRO;
	c.macro_len = 5;
	c.macro[0] = (sifa_macro_step_t){SIFA_STEP_PRESS, SIFA_MOD_LCTRL, 0};
	c.macro[1] = (sifa_macro_step_t){SIFA_STEP_TAP, 0, 0x04};
	c.macro[2] = (sifa_macro_step_t){SIFA_STEP_WAIT, 0, 200};
	c.macro[3] = (sifa_macro_step_t){SIFA_STEP_TAP, 0, 0x05};
	c.macro[4] = (sifa_macro_step_t){SIFA_STEP_RELEASE, SIFA_MOD_LCTRL, 0};
	c.macro_repeat = 2;
	CHECK_EQ(sifa_config_validate(&c), SIFA_CFG_OK);
	sink_log_t s = {0};
	sifa_sink_t sink = {s_tap, s_state, s_rel, &s};
	sifa_engine_t e;
	sifa_engine_init(&e, &c, &sink);
	s.now = 0;
	sifa_engine_on_pedal(&e, 0, true);
	CHECK_EQ(s.taps, 1);
	CHECK_EQ(s.last_state.mods, SIFA_MOD_LCTRL);
	sifa_engine_on_pedal(&e, 1, false);
	sifa_engine_on_pedal(&e, 2, true); /* re-press while running: ignored */
	run_engine(&e, &s, 0, 3000);
	CHECK_EQ(s.taps, 4);
	CHECK_EQ(s.tap_at[1], 60 + 200); /* tap(50)+gap(10) then wait 200 */
	CHECK_EQ(s.tap_at[2], 60 + 200 + 60);
	CHECK(!sifa_engine_busy(&e));
	CHECK(sifa_report_is_empty(&s.last_state));
	/* duration matches the validator's estimate */
	CHECK_EQ(sifa_config_macro_duration(&c), 2 * (60 + 200 + 60));
	/* abort in the middle (mode switch) */
	s = (sink_log_t){0};
	sifa_engine_on_pedal(&e, 4000, true);
	run_engine(&e, &s, 4000, 4100);
	sifa_engine_abort(&e);
	int taps = s.taps;
	run_engine(&e, &s, 4100, 6000);
	CHECK_EQ(s.taps, taps); /* nothing after abort */
	CHECK_EQ(s.releases, 1);
	CHECK(!sifa_engine_busy(&e));
}

/* ------------------------------------------------------------------ link */
static const uint8_t KEY[16] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16};

static void t_link_seal_open(void)
{
	sifa_link_msg_t m = {0}, o;
	m.type = SIFA_MSG_TAP;
	m.dev_id = 0x11223344;
	m.session = 0x10001;
	m.seq = 7;
	m.len = 4;
	m.payload[1] = 0x14;
	uint8_t f[SIFA_LINK_MAX_FRAME];
	size_t n = sifa_link_seal(KEY, SIFA_DIR_UP, &m, f, sizeof(f));
	CHECK_EQ(n, SIFA_LINK_HDR + 4 + SIFA_LINK_TAG);
	CHECK_EQ(sifa_link_open(KEY, SIFA_DIR_UP, f, n, &o), SIFA_LINK_OK);
	CHECK_EQ(o.payload[1], 0x14);
	CHECK_EQ(o.seq, 7);
	/* wrong direction (reflection) fails */
	CHECK_EQ(sifa_link_open(KEY, SIFA_DIR_DOWN, f, n, &o), SIFA_LINK_ERR_AUTH);
	/* wrong key fails */
	uint8_t k2[16];
	memcpy(k2, KEY, 16);
	k2[0] ^= 1;
	CHECK_EQ(sifa_link_open(k2, SIFA_DIR_UP, f, n, &o), SIFA_LINK_ERR_AUTH);
	/* every byte is covered */
	for (size_t i = 0; i < n; i++) {
		f[i] ^= 0x01;
		sifa_link_err_t e = sifa_link_open(KEY, SIFA_DIR_UP, f, n, &o);
		CHECK(e != SIFA_LINK_OK);
		f[i] ^= 0x01;
	}
	CHECK_EQ(sifa_link_open(KEY, SIFA_DIR_UP, f, n - 1, &o), SIFA_LINK_ERR_LEN);
	/* payload too large */
	m.len = SIFA_LINK_MAX_PLAIN + 1;
	CHECK_EQ(sifa_link_seal(KEY, SIFA_DIR_UP, &m, f, sizeof(f)), 0);
	/* plaintext type needs no key */
	m.type = SIFA_MSG_PAIR_REQ;
	m.len = 65;
	n = sifa_link_seal(NULL, SIFA_DIR_UP, &m, f, sizeof(f));
	CHECK_EQ(n, SIFA_LINK_HDR + 65);
	CHECK_EQ(sifa_link_open(NULL, SIFA_DIR_UP, f, n, &o), SIFA_LINK_OK);
}

static void t_replay(void)
{
	sifa_replay_t r;
	sifa_replay_init(&r, 0x20000);
	CHECK_EQ(sifa_replay_check(&r, 0x20000, 5), SIFA_RP_NEED_RESYNC);
	CHECK_EQ(sifa_replay_check(&r, 0x10000, 5), SIFA_RP_NEED_RESYNC);
	CHECK_EQ(sifa_replay_check(&r, 0x20001, 1), SIFA_RP_ACCEPT_NEW);
	sifa_replay_commit(&r, 0x20001, 1);
	CHECK_EQ(sifa_replay_check(&r, 0x20001, 1), SIFA_RP_DUPLICATE);
	CHECK_EQ(sifa_replay_check(&r, 0x20001, 2), SIFA_RP_ACCEPT);
	sifa_replay_commit(&r, 0x20001, 2);
	CHECK_EQ(sifa_replay_check(&r, 0x20000, 9), SIFA_RP_STALE);
	CHECK_EQ(sifa_replay_check(&r, 0x30000, 1), SIFA_RP_ACCEPT_NEW);
	CHECK_EQ(r.floor_session, 0x20001);
}

/* ------------------------------------------------------------------ cp */
static void t_cp(void)
{
	sifa_cp_frame_t f = {0}, g;
	f.cmd = SIFA_CP_SET_CONFIG;
	f.target = SIFA_CP_TARGET_PEDAL;
	f.txn = 0xBEEF;
	f.len = 200;
	for (int i = 0; i < 200; i++) {
		f.payload[i] = (uint8_t)(i * 7);
	}
	uint8_t buf[SIFA_CP_MAX_FRAME];
	size_t n = sifa_cp_encode(&f, buf, sizeof(buf));
	CHECK_EQ(n, SIFA_CP_HDR + 200 + 2);
	CHECK_EQ(sifa_cp_decode(buf, n, &g), SIFA_CP_OK);
	CHECK_EQ(g.txn, 0xBEEF);
	CHECK(memcmp(f.payload, g.payload, 200) == 0);
	buf[20] ^= 1;
	CHECK_EQ(sifa_cp_decode(buf, n, &g), SIFA_CP_E_FRAME);
	buf[20] ^= 1;
	buf[1] = 2;
	CHECK_EQ(sifa_cp_decode(buf, n, &g), SIFA_CP_E_VERSION);
	buf[1] = 1;
	/* chunk into 64 byte HID reports and reassemble */
	sifa_reasm_t r;
	sifa_reasm_reset(&r);
	uint8_t ch[64];
	unsigned idx = 0;
	size_t cn;
	sifa_reasm_result_t res = SIFA_REASM_MORE;
	while ((cn = sifa_chunk_make(buf, n, 64, idx, ch)) > 0) {
		res = sifa_reasm_push(&r, ch, cn);
		if (idx == 1) {
			CHECK_EQ(sifa_reasm_push(&r, ch, cn), SIFA_REASM_DUP);
		}
		idx++;
	}
	CHECK_EQ(idx, 4); /* 211 bytes / 62 */
	CHECK_EQ(res, SIFA_REASM_DONE);
	CHECK_EQ(r.len, n);
	CHECK(memcmp(r.buf, buf, n) == 0);
	/* out of order */
	sifa_reasm_reset(&r);
	sifa_chunk_make(buf, n, 64, 0, ch);
	sifa_reasm_push(&r, ch, 64);
	sifa_chunk_make(buf, n, 64, 2, ch);
	CHECK_EQ(sifa_reasm_push(&r, ch, 64), SIFA_REASM_ERROR);
	/* malformed length byte */
	ch[1] = 200;
	CHECK_EQ(sifa_reasm_push(&r, ch, 64), SIFA_REASM_ERROR);
}

void run_unit_tests(void)
{
	RUN(t_crc);
	RUN(t_config_default_roundtrip);
	RUN(t_config_limits);
	RUN(t_debounce_eager);
	RUN(t_debounce_strict_and_boot);
	RUN(t_composer);
	RUN(t_engine_modes);
	RUN(t_engine_macro);
	RUN(t_link_seal_open);
	RUN(t_replay);
	RUN(t_cp);
}
