/*
 * SIFA Wireless - pedal (transmitter) firmware.
 *
 * One event-driven main thread owns all state: GPIO edges, radio completions, USB
 * configuration reports and BLE state changes arrive as events; timers are deadlines
 * computed by the pure-C modules (debounce, engine, composer, pedal_link).
 *
 * Output mode is read from the mode switch at boot (2.4G / BLE / USB). Changing the
 * switch releases all keys on the current path and reboots into the new mode, so only
 * one output path is ever active and the new path starts from "all keys up".
 */
#include <string.h>

#include <zephyr/device.h>
#include <zephyr/drivers/gpio.h>
#include <zephyr/drivers/hwinfo.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>
#include <zephyr/sys/reboot.h>

#include "app.h"
#include "sifa/composer.h"
#include "sifa/config.h"
#include "sifa/cp.h"
#include "sifa/cp_payload.h"
#include "sifa/debounce.h"
#include "sifa/engine.h"
#include "sifa/pedal_cp.h"
#include "sifa/util.h"
#include "sifa_store.h"
#include "sifa_usb.h"

LOG_MODULE_REGISTER(pedal, LOG_LEVEL_INF);

#define USER_NODE DT_PATH(zephyr_user)

static const struct gpio_dt_spec pin_pedal = GPIO_DT_SPEC_GET(USER_NODE, pedal_gpios);
static const struct gpio_dt_spec pin_pair = GPIO_DT_SPEC_GET(USER_NODE, pair_gpios);
static const struct gpio_dt_spec pin_mode_a = GPIO_DT_SPEC_GET(USER_NODE, mode_a_gpios);
static const struct gpio_dt_spec pin_mode_b = GPIO_DT_SPEC_GET(USER_NODE, mode_b_gpios);

#if defined(CONFIG_BOARD_XIAO_BLE)
#define BOARD_ID SIFA_BOARD_XIAO
#elif defined(CONFIG_BOARD_PROMICRO_NRF52840)
#define BOARD_ID SIFA_BOARD_PROMICRO
#else
#define BOARD_ID SIFA_BOARD_UNKNOWN
#endif

#define KEY_CFG   "sifa/cfg"
#define KEY_EPOCH "sifa/epoch"
#define KEY_PAIR  "sifa/pair"

#define PAIR_HOLD_MS      3000
#define RESET_HOLD_MS     10000
#define MODE_SETTLE_MS    50
#define SWITCH_FLUSH_MS   150
#define BATTERY_PERIOD_MS 60000
#define BATT_CUTOFF_MV    3300
#define BATT_RESUME_MV    3450
#define BATT_LOW_MV       3500

K_MSGQ_DEFINE(evq, sizeof(struct app_event), 16, 4);

/* ---- state ----------------------------------------------------------------------- */
static uint8_t mode;
static uint32_t dev_id;
static uint32_t epoch;
static sifa_config_t cfg;
static sifa_debounce_t db;
static bool db_has_next;
static uint32_t db_next;
static bool armed; /* false while a pedal held at boot/mode change has not been released */
static sifa_engine_t engine;
static sifa_composer_t comp;
static sifa_pedal_link_t plink;
static sifa_pp_t ppair;
static bool paired;
static sifa_pairing_t pairing;
static sifa_pcp_t pcp;
static sifa_reasm_t usb_reasm;
static bool batt_cutoff;

static uint32_t presses, dropped_not_ready;
static bool pair_down;
static uint32_t pair_down_at;
static uint8_t pair_stage;
static bool mode_check_pending;
static uint32_t mode_check_at;
static bool switching;
static uint32_t switch_at;
static bool reboot_pending;
static uint32_t reboot_at;
static uint32_t next_batt;

/* ---- events ---------------------------------------------------------------------- */
uint32_t app_now(void)
{
	return k_uptime_get_32();
}

void app_post(const struct app_event *ev)
{
	if (k_msgq_put(&evq, ev, K_NO_WAIT) != 0) {
		/* queue full: the main loop is behind; edges are re-sampled anyway */
	}
}

void app_post_simple(uint8_t type)
{
	struct app_event ev = {.type = type};
	app_post(&ev);
}

static struct gpio_callback cb_pedal, cb_pair, cb_mode;

static void gpio_isr(const struct device *port, struct gpio_callback *cb, uint32_t pins)
{
	if (cb == &cb_pedal) {
		app_post_simple(EV_PEDAL_EDGE);
	} else if (cb == &cb_pair) {
		app_post_simple(EV_PAIR_EDGE);
	} else {
		app_post_simple(EV_MODE_EDGE);
	}
}

static int setup_input(const struct gpio_dt_spec *s, struct gpio_callback *cb)
{
	if (!gpio_is_ready_dt(s)) {
		return -ENODEV;
	}
	int e = gpio_pin_configure_dt(s, GPIO_INPUT);
	e = e ? e : gpio_pin_interrupt_configure_dt(s, GPIO_INT_EDGE_BOTH);
	if (e) {
		return e;
	}
	gpio_init_callback(cb, gpio_isr, BIT(s->pin));
	return gpio_add_callback(s->port, cb);
}

static uint8_t read_mode(void)
{
	/* pins are active low with pull-ups: "active" = switch closes to GND */
	bool a = gpio_pin_get_dt(&pin_mode_a) == 1;
	bool b = gpio_pin_get_dt(&pin_mode_b) == 1;
	if (a && b) {
		return SIFA_MODE_INVALID;
	}
	if (a) {
		return SIFA_MODE_BLE;
	}
	if (b) {
		return SIFA_MODE_USB;
	}
	return SIFA_MODE_ESB; /* no switch fitted = 2.4G */
}

/* ---- output paths ---------------------------------------------------------------- */
static bool path_ready(void)
{
	if (batt_cutoff || switching) {
		return false;
	}
	switch (mode) {
	case SIFA_MODE_ESB:
		return paired && !esb_link_pairing();
	case SIFA_MODE_BLE:
		return ble_hid_ready();
	case SIFA_MODE_USB:
		return sifa_usb_kbd_ready();
	default:
		return false;
	}
}

static void comp_emit(void *ctx, const sifa_kbd_report_t *r)
{
	uint8_t boot[8];
	sifa_report_to_boot(r, boot);
	if (mode == SIFA_MODE_USB) {
		(void)sifa_usb_kbd_send(boot);
	} else if (mode == SIFA_MODE_BLE) {
		(void)ble_hid_send(r);
	}
}

static void sink_tap(void *ctx, uint8_t mods, uint8_t usage, uint16_t pulse)
{
	uint32_t now = app_now();
	if (!path_ready()) {
		dropped_not_ready++;
		return; /* never buffered for later: a late SIFA acknowledge is worse than none */
	}
	if (mode == SIFA_MODE_ESB) {
		sifa_pl_tap(&plink, now, mods, usage, pulse);
	} else {
		(void)sifa_composer_tap(&comp, now, mods, usage, pulse);
	}
}

static void sink_state(void *ctx, const sifa_kbd_report_t *held)
{
	uint32_t now = app_now();
	if (!path_ready() && !sifa_report_is_empty(held)) {
		dropped_not_ready++;
		return;
	}
	if (mode == SIFA_MODE_ESB) {
		if (paired) {
			sifa_pl_state(&plink, now, held);
		}
	} else {
		sifa_composer_set_state(&comp, now, held);
	}
}

static void sink_release_all(void *ctx)
{
	uint32_t now = app_now();
	if (mode == SIFA_MODE_ESB) {
		if (paired) {
			sifa_pl_release_all(&plink, now);
		}
	} else {
		sifa_composer_release_all(&comp);
	}
}

static void restart_engine(void)
{
	sifa_engine_abort(&engine); /* releases everything on the active path */
	sifa_sink_t sink = {sink_tap, sink_state, sink_release_all, NULL};
	sifa_engine_init(&engine, &cfg, &sink);
	bool raw = gpio_pin_get_dt(&pin_pedal) == 1;
	sifa_debounce_init(&db, cfg.debounce_ms, (cfg.flags & SIFA_CFG_FLAG_STRICT_DEBOUNCE) != 0,
			   raw, app_now());
	db_has_next = false;
	armed = !raw; /* a held pedal must be released before it can trigger again */
	sifa_pl_set_power_profile(&plink, cfg.power_profile);
}

/* ---- persistence ------------------------------------------------------------------- */
static int save_config(void *ctx, const sifa_config_t *c)
{
	uint8_t buf[SIFA_CFG_MAX_SIZE];
	size_t n = sifa_config_encode(c, buf, sizeof(buf));
	if (n == 0) {
		return -EINVAL;
	}
	return sifa_store_save(KEY_CFG, buf, n);
}

static void load_config(void)
{
	uint8_t buf[SIFA_CFG_MAX_SIZE];
	int n = sifa_store_load(KEY_CFG, buf, sizeof(buf));
	if (n <= 0 || sifa_config_decode(buf, (size_t)n, &cfg) != SIFA_CFG_OK) {
		/* first boot or unreadable: factory default (tap Q) */
		sifa_config_default(&cfg);
		if (n > 0) {
			LOG_WRN("stored config invalid, using defaults");
		}
	}
}

#define PAIR_BLOB_VER 1
#define PAIR_BLOB_LEN (1 + 16 + 4 + 4 + 1 + 4 + 4)

static int save_pairing(const sifa_pairing_t *p)
{
	uint8_t b[PAIR_BLOB_LEN];
	b[0] = PAIR_BLOB_VER;
	memcpy(&b[1], p->key, 16);
	sifa_put_le32(&b[17], p->pedal_id);
	sifa_put_le32(&b[21], p->rx_id);
	b[25] = p->channel;
	memcpy(&b[26], p->addr, 4);
	sifa_put_le32(&b[30], sifa_crc32(b, 30));
	return sifa_store_save(KEY_PAIR, b, sizeof(b));
}

static bool load_pairing(sifa_pairing_t *p)
{
	uint8_t b[PAIR_BLOB_LEN];
	if (sifa_store_load(KEY_PAIR, b, sizeof(b)) != PAIR_BLOB_LEN || b[0] != PAIR_BLOB_VER ||
	    sifa_get_le32(&b[30]) != sifa_crc32(b, 30)) {
		return false;
	}
	memcpy(p->key, &b[1], 16);
	p->pedal_id = sifa_get_le32(&b[17]);
	p->rx_id = sifa_get_le32(&b[21]);
	p->channel = b[25];
	memcpy(p->addr, &b[26], 4);
	return p->pedal_id == dev_id && p->channel <= 100;
}

static void persist_epoch(void *ctx, uint32_t e)
{
	epoch = e;
	(void)sifa_store_save(KEY_EPOCH, &e, sizeof(e));
}

/* ---- ESB link callbacks ------------------------------------------------------------- */
static void link_cp_request(void *ctx, const uint8_t *frame, size_t len)
{
	static uint8_t resp[SIFA_CP_MAX_FRAME];
	size_t n = sifa_pcp_handle(&pcp, true, frame, len, resp, sizeof(resp));
	if (n) {
		(void)sifa_pl_send_cp(&plink, resp, n);
	}
}

static void link_poll_info(void *ctx, sifa_poll_info_t *info)
{
	const batt_state_t *b = battery_get();
	info->battery_mv = b->mv;
	info->battery_pct = b->pct;
	info->flags = (b->charging ? 1 : 0) | (b->usb_power ? 2 : 0);
	info->config_revision = cfg.revision;
	info->press_count = presses;
}

static void start_esb_data(void)
{
	sifa_pl_cb_t cb = {link_cp_request, persist_epoch, link_poll_info, NULL};
	static const uint8_t zero[16];
	sifa_pl_init(&plink, &cb, paired ? pairing.key : zero, dev_id, epoch, app_now());
	sifa_pl_set_power_profile(&plink, cfg.power_profile);
	esb_link_start(paired ? &pairing : NULL, &plink);
}

static int start_esb_pairing(void)
{
	if (mode != SIFA_MODE_ESB) {
		return -ENOTSUP;
	}
	sifa_engine_abort(&engine);
	if (sifa_pp_start(&ppair, dev_id, app_now()) != 0) {
		return -EIO;
	}
	esb_link_start_pairing(&ppair);
	leds_pattern(LED_BLUE, 100, 400);
	return 0;
}

static void check_pairing_result(void)
{
	if (!esb_link_pairing()) {
		return;
	}
	if (ppair.state == SIFA_PP_DONE) {
		pairing = ppair.res;
		memset(ppair.res.key, 0, sizeof(ppair.res.key));
		ppair.state = SIFA_PP_IDLE;
		if (save_pairing(&pairing) == 0) {
			paired = true;
			leds_pattern(LED_OFF, 0, 0);
			leds_flash(LED_GREEN, 1000);
		} else {
			leds_pattern(LED_OFF, 0, 0);
			leds_flash(LED_RED, 1000);
		}
		start_esb_data();
		restart_engine();
	} else if (ppair.state == SIFA_PP_FAILED || ppair.state == SIFA_PP_IDLE) {
		ppair.state = SIFA_PP_IDLE;
		leds_pattern(LED_OFF, 0, 0);
		leds_flash(LED_RED, 1000);
		start_esb_data(); /* back to the previous pairing, if any */
		restart_engine();
	}
}

/* ---- configuration protocol callbacks --------------------------------------------- */
static void cp_applied(void *ctx)
{
	restart_engine();
	leds_flash(LED_GREEN, 150);
}

static void cp_hello(void *ctx, uint8_t out[SIFA_CP_HELLO_LEN])
{
	out[SIFA_HELLO_CP_VERSION] = SIFA_CP_VERSION;
	out[SIFA_HELLO_ROLE] = SIFA_ROLE_PEDAL;
	sifa_put_le16(&out[SIFA_HELLO_CAPS],
		      SIFA_CAP_ESB | SIFA_CAP_BLE | SIFA_CAP_USB_HID | SIFA_CAP_BATTERY | SIFA_CAP_MACRO);
	out[SIFA_HELLO_FW] = SIFA_FW_MAJOR;
	out[SIFA_HELLO_FW + 1] = SIFA_FW_MINOR;
	out[SIFA_HELLO_FW + 2] = SIFA_FW_PATCH;
	out[SIFA_HELLO_BOARD] = BOARD_ID;
	sifa_put_le32(&out[SIFA_HELLO_DEV_ID], dev_id);
	out[SIFA_HELLO_CFG_SCHEMA] = SIFA_CFG_SCHEMA_VERSION;
	out[SIFA_HELLO_MODE] = mode;
	sifa_put_le16(&out[SIFA_HELLO_MAX_PAYLOAD], SIFA_CP_MAX_PAYLOAD);
	out[SIFA_HELLO_LINK_VER] = SIFA_LINK_VERSION;
}

static uint8_t link_state(void)
{
	switch (mode) {
	case SIFA_MODE_ESB:
		return paired ? SIFA_LINK_ST_READY : SIFA_LINK_ST_DOWN;
	case SIFA_MODE_BLE:
		return ble_hid_link_state();
	case SIFA_MODE_USB:
		return sifa_usb_kbd_ready() ? SIFA_LINK_ST_READY : SIFA_LINK_ST_DOWN;
	default:
		return SIFA_LINK_ST_DOWN;
	}
}

static void cp_status(void *ctx, uint8_t *o)
{
	battery_sample();
	const batt_state_t *b = battery_get();
	uint32_t now = app_now();
	sifa_put_le16(&o[SIFA_PST_BATT_MV], b->mv);
	o[SIFA_PST_BATT_PCT] = b->pct;
	o[SIFA_PST_POWER] = (b->charging ? 1 : 0) | (b->usb_power ? 2 : 0);
	o[SIFA_PST_MODE] = mode;
	o[SIFA_PST_LINK] = link_state();
	o[SIFA_PST_PEDAL] = db.stable ? 1 : 0;
	o[SIFA_PST_FLAGS] = (sifa_pl_in_config(&plink, now) ? SIFA_PST_F_CONFIG_WINDOW : 0) |
			    (esb_link_pairing() ? SIFA_PST_F_PAIRING : 0) |
			    ((b->valid && b->mv < BATT_LOW_MV) ? SIFA_PST_F_LOW_BATTERY : 0);
	sifa_put_le32(&o[SIFA_PST_CFG_REV], cfg.revision);
	sifa_put_le32(&o[SIFA_PST_PRESSES], presses);
	sifa_put_le32(&o[SIFA_PST_UPTIME], now / 1000);
}

static uint8_t cp_diag(void *ctx, uint32_t *o, uint8_t max)
{
	uint32_t v[SIFA_PDIAG_COUNT] = {
		[SIFA_PDIAG_PRESSES] = presses,
		[SIFA_PDIAG_ACTIONS] = engine.actions,
		[SIFA_PDIAG_TX_OK] = plink.st.tx_ok,
		[SIFA_PDIAG_TX_FAIL] = plink.st.tx_fail,
		[SIFA_PDIAG_EXPIRED] = plink.st.expired,
		[SIFA_PDIAG_RESYNC] = plink.st.resync,
		[SIFA_PDIAG_DL_AUTH_FAIL] = plink.st.dl_auth_fail,
		[SIFA_PDIAG_DL_DUP] = plink.st.dl_dup,
		[SIFA_PDIAG_DROPPED_NOT_READY] = dropped_not_ready,
		[SIFA_PDIAG_EPOCH] = epoch,
		[SIFA_PDIAG_CFG_SAVES] = pcp.saves,
	};
	uint8_t n = MIN(max, SIFA_PDIAG_COUNT);
	memcpy(o, v, n * sizeof(uint32_t));
	return n;
}

static void cp_release_all(void *ctx)
{
	sifa_engine_abort(&engine);
}

static void cp_reboot(void *ctx)
{
	sifa_engine_abort(&engine);
	reboot_pending = true;
	reboot_at = app_now() + 300;
}

static int cp_pair_start(void *ctx)
{
	if (mode == SIFA_MODE_ESB) {
		return start_esb_pairing();
	}
	if (mode == SIFA_MODE_BLE) {
		return ble_hid_pair_new();
	}
	return -ENOTSUP;
}

static int cp_unpair(void *ctx)
{
	if (mode == SIFA_MODE_BLE) {
		return ble_hid_pair_new();
	}
	sifa_engine_abort(&engine);
	int e = sifa_store_delete(KEY_PAIR);
	paired = false;
	memset(&pairing, 0, sizeof(pairing));
	if (mode == SIFA_MODE_ESB) {
		start_esb_data();
	}
	return e;
}

/* USB vendor HID: reassemble request chunks, answer in 64 byte reports */
static void usb_cfg_report(const uint8_t *d, size_t len)
{
	sifa_reasm_result_t r = sifa_reasm_push(&usb_reasm, d, len);
	if (r != SIFA_REASM_DONE) {
		return;
	}
	static uint8_t resp[SIFA_CP_MAX_FRAME];
	size_t n = sifa_pcp_handle(&pcp, false, usb_reasm.buf, usb_reasm.len, resp, sizeof(resp));
	for (unsigned i = 0; n; i++) {
		uint8_t rep[SIFA_USB_CFG_REPORT] = {0};
		if (sifa_chunk_make(resp, n, sizeof(rep), i, rep) == 0) {
			break;
		}
		(void)sifa_usb_cfg_send(rep);
	}
}

/* USB callbacks run in the USB stack thread: forward to the main loop */
static void usb_cfg_out(const uint8_t *data, size_t len)
{
	struct app_event ev = {.type = EV_USB_CFG};
	ev.len = (uint8_t)MIN(len, (size_t)SIFA_USB_CFG_REPORT);
	memcpy(ev.data, data, ev.len);
	app_post(&ev);
}

static void usb_kbd_ready(bool ready)
{
	app_post_simple(EV_USB_KBD);
}

static void usb_vbus(bool present)
{
	app_post_simple(EV_WAKE);
}

/* ---- inputs ------------------------------------------------------------------------- */
static void pedal_update(uint32_t now)
{
	bool raw = gpio_pin_get_dt(&pin_pedal) == 1;
	sifa_db_event_t ev = sifa_debounce_update(&db, now, raw, &db_has_next, &db_next);
	if (ev == SIFA_DB_NONE) {
		return;
	}
	bool pressed = (ev == SIFA_DB_PRESS);
	if (!armed) {
		if (!pressed) {
			armed = true; /* released: from now on presses count */
		}
		return;
	}
	if (pressed) {
		presses++;
		if (!path_ready()) {
			/* 2.4G unpaired / BLE not connected / USB not enumerated: show it */
			leds_flash(LED_RED, 80);
		}
	}
	sifa_engine_on_pedal(&engine, now, pressed);
}

static void factory_reset_config(void)
{
	sifa_config_t def;
	sifa_config_default(&def);
	def.revision = cfg.revision + 1;
	if (save_config(NULL, &def) == 0) {
		cfg = def;
		restart_engine();
		leds_flash(LED_WHITE, 1500);
	} else {
		leds_flash(LED_RED, 1500);
	}
}

static void pair_update(uint32_t now)
{
	bool down = gpio_pin_get_dt(&pin_pair) == 1;
	if (down && !pair_down) {
		pair_down = true;
		pair_down_at = now;
		pair_stage = 0;
	} else if (!down && pair_down) {
		pair_down = false;
		uint32_t held = now - pair_down_at;
		leds_set(LED_OFF);
		if (held >= RESET_HOLD_MS) {
			factory_reset_config(); /* pairing is kept; re-pair is a separate action */
		} else if (held >= PAIR_HOLD_MS) {
			if (mode == SIFA_MODE_ESB) {
				start_esb_pairing();
			} else if (mode == SIFA_MODE_BLE) {
				ble_hid_pair_new();
				leds_flash(LED_BLUE, 1000);
			}
		} else if (held >= 30) {
			/* short press: report status now and show the battery level */
			if (mode == SIFA_MODE_ESB && paired) {
				sifa_pl_poll_soon(&plink);
			}
			battery_sample();
			const batt_state_t *b = battery_get();
			uint8_t c = !b->valid ? LED_BLUE : (b->pct > 50 ? LED_GREEN : (b->pct > 15 ? (LED_RED | LED_GREEN) : LED_RED));
			leds_flash(c, 500);
		}
	}
}

static void pair_hold_feedback(uint32_t now)
{
	if (!pair_down) {
		return;
	}
	uint32_t held = now - pair_down_at;
	if (pair_stage < 2 && held >= RESET_HOLD_MS) {
		pair_stage = 2;
		leds_set(LED_RED); /* release now = reset key configuration */
	} else if (pair_stage < 1 && held >= PAIR_HOLD_MS) {
		pair_stage = 1;
		leds_set(LED_BLUE); /* release now = pair */
	}
}

static void battery_policy(void)
{
	const batt_state_t *b = battery_get();
	if (!b->valid || b->usb_power) {
		batt_cutoff = false;
		return;
	}
	if (!batt_cutoff && b->mv < BATT_CUTOFF_MV) {
		batt_cutoff = true;
		sifa_engine_abort(&engine);
		leds_pattern(LED_RED, 50, 5000);
	} else if (batt_cutoff && b->mv > BATT_RESUME_MV) {
		batt_cutoff = false;
		leds_pattern(LED_OFF, 0, 0);
	}
	if (mode == SIFA_MODE_BLE) {
		ble_hid_battery(b->pct);
	}
}

/* ---- main loop ---------------------------------------------------------------------- */
static void consider(uint32_t now, uint32_t *best, bool *any, uint32_t t)
{
	if (!*any || (int32_t)(t - *best) < 0) {
		*best = t;
		*any = true;
	}
	(void)now;
}

int main(void)
{
	uint8_t idb[8] = {0};
	leds_init();
	(void)hwinfo_get_device_id(idb, sizeof(idb));
	dev_id = sifa_get_le32(idb);
	if (dev_id == 0) {
		dev_id = 1;
	}

	int e = sifa_store_init();
	if (e) {
		LOG_ERR("settings init %d", e);
	}
	load_config();
	uint32_t stored_epoch = 0;
	(void)sifa_store_load(KEY_EPOCH, &stored_epoch, sizeof(stored_epoch));
	epoch = stored_epoch + 1; /* new session space every boot, never reused */
	persist_epoch(NULL, epoch);
	paired = load_pairing(&pairing);

	if (setup_input(&pin_pedal, &cb_pedal) || setup_input(&pin_pair, &cb_pair) ||
	    gpio_pin_configure_dt(&pin_mode_a, GPIO_INPUT) ||
	    gpio_pin_configure_dt(&pin_mode_b, GPIO_INPUT)) {
		LOG_ERR("gpio setup failed");
	}
	gpio_pin_interrupt_configure_dt(&pin_mode_a, GPIO_INT_EDGE_BOTH);
	gpio_pin_interrupt_configure_dt(&pin_mode_b, GPIO_INT_EDGE_BOTH);
	gpio_init_callback(&cb_mode, gpio_isr, BIT(pin_mode_a.pin) | BIT(pin_mode_b.pin));
	gpio_add_callback(pin_mode_a.port, &cb_mode);

	(void)battery_init();
	battery_sample();
	mode = read_mode();

	sifa_composer_init(&comp, comp_emit, NULL);
	sifa_pcp_cb_t pcb = {save_config,  cp_applied, cp_hello,      cp_status, cp_diag,
			     cp_release_all, cp_reboot, cp_pair_start, cp_unpair, NULL};
	sifa_pcp_init(&pcp, &cfg, &pcb);
	sifa_reasm_reset(&usb_reasm);

	sifa_usb_cb_t ucb = {usb_cfg_out, usb_kbd_ready, usb_vbus};
	e = sifa_usb_init(SIFA_USB_PID_PEDAL, "SIFA Pedal", &ucb);
	if (e) {
		LOG_ERR("usb init %d", e);
	}

	switch (mode) {
	case SIFA_MODE_ESB:
		esb_link_init();
		start_esb_data();
		leds_flash(paired ? LED_GREEN : (LED_GREEN | LED_RED), 400);
		break;
	case SIFA_MODE_BLE:
		e = ble_hid_init();
		if (e) {
			LOG_ERR("ble init %d", e);
		}
		leds_flash(LED_BLUE, 400);
		break;
	case SIFA_MODE_USB:
		leds_flash(LED_WHITE, 400);
		break;
	default:
		/* both switch contacts closed: no output at all, configuration still works */
		leds_pattern(LED_RED, 100, 2000);
		break;
	}
	restart_engine();
	next_batt = app_now() + BATTERY_PERIOD_MS;
	battery_policy();
	LOG_INF("pedal %08x mode %u paired %d epoch %u", dev_id, mode, paired, epoch);

	for (;;) {
		uint32_t now = app_now();
		uint32_t best = now + 60000;
		bool any = true;
		uint32_t t;
		if (db_has_next) {
			consider(now, &best, &any, db_next);
		}
		if (sifa_engine_tick(&engine, now, &t)) {
			consider(now, &best, &any, t);
		}
		if (mode != SIFA_MODE_ESB && sifa_composer_tick(&comp, now, &t)) {
			consider(now, &best, &any, t);
		}
		if (mode == SIFA_MODE_ESB) {
			esb_link_service(now);
			consider(now, &best, &any, esb_link_next_deadline(now));
		}
		if (pair_down) {
			consider(now, &best, &any,
				 pair_down_at + (pair_stage == 0 ? PAIR_HOLD_MS : RESET_HOLD_MS));
		}
		if (mode_check_pending) {
			consider(now, &best, &any, mode_check_at);
		}
		if (switching) {
			consider(now, &best, &any, switch_at);
		}
		if (reboot_pending) {
			consider(now, &best, &any, reboot_at);
		}
		consider(now, &best, &any, next_batt);

		int32_t wait = (int32_t)(best - now);
		struct app_event ev;
		k_timeout_t to = wait <= 0 ? K_NO_WAIT : K_MSEC(wait);
		bool got = k_msgq_get(&evq, &ev, to) == 0;
		now = app_now();

		if (got) {
			switch (ev.type) {
			case EV_PEDAL_EDGE:
				break; /* sampled below */
			case EV_PAIR_EDGE:
				k_msleep(20); /* crude debounce for the service button */
				pair_update(app_now());
				break;
			case EV_MODE_EDGE:
				mode_check_pending = true;
				mode_check_at = now + MODE_SETTLE_MS;
				break;
			case EV_ESB_DONE:
				esb_link_on_done(now, ev.ok, ev.data, ev.len);
				check_pairing_result();
				break;
			case EV_USB_CFG:
				usb_cfg_report(ev.data, ev.len);
				break;
			case EV_USB_KBD:
			case EV_BLE_STATE:
				if (!path_ready()) {
					/* path lost while keys may be held: start from released */
					sifa_engine_abort(&engine);
				}
				break;
			default:
				break;
			}
		}

		pedal_update(now);
		pair_hold_feedback(now);
		if (mode == SIFA_MODE_ESB && esb_link_pairing()) {
			check_pairing_result(); /* timeout is detected inside next_frame */
		}
		if (mode_check_pending && sifa_time_reached(now, mode_check_at)) {
			mode_check_pending = false;
			if (read_mode() != mode && !switching) {
				/* release on the old path, give it time to go out, then reboot */
				sifa_engine_abort(&engine);
				switching = true;
				switch_at = now + SWITCH_FLUSH_MS;
				leds_flash(LED_WHITE, 100);
			}
		}
		if ((switching && sifa_time_reached(now, switch_at)) ||
		    (reboot_pending && sifa_time_reached(now, reboot_at))) {
			sys_reboot(SYS_REBOOT_COLD);
		}
		if (sifa_time_reached(now, next_batt)) {
			next_batt = now + BATTERY_PERIOD_MS;
			battery_sample();
			battery_policy();
		}
	}
	return 0;
}
