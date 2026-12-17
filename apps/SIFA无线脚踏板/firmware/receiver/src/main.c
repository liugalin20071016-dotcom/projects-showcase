/*
 * SIFA Wireless - USB receiver firmware (nRF52840 Dongle, or a XIAO/ProMicro board).
 *
 * ESB PRX -> rx_link (authentication, replay protection, dedup) -> composer -> USB
 * boot keyboard. Taps are executed here (down, pulse, up), so a lost radio packet can
 * never leave a key stuck; held keys need heartbeats and are released after 600 ms
 * without one. The vendor HID interface carries configuration requests from the web
 * configurator: commands for the receiver itself are answered here, commands for the
 * pedal are tunnelled over ESB ACK payloads.
 *
 * The receiver never stores pedal configuration. It stores only the pairing and the
 * replay floor (highest pedal session seen).
 */
#include <string.h>

#include <esb.h>
#include <zephyr/device.h>
#include <zephyr/drivers/gpio.h>
#include <zephyr/drivers/hwinfo.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>
#include <zephyr/sys/reboot.h>

#include "sifa/composer.h"
#include "sifa/cp.h"
#include "sifa/cp_payload.h"
#include "sifa/link.h"
#include "sifa/pair.h"
#include "sifa/rx_link.h"
#include "sifa/util.h"
#include "sifa_store.h"
#include "sifa_usb.h"

LOG_MODULE_REGISTER(receiver, LOG_LEVEL_INF);

#define USER_NODE DT_PATH(zephyr_user)

#if defined(CONFIG_BOARD_NRF52840DONGLE)
#define BOARD_ID SIFA_BOARD_DONGLE
#elif defined(CONFIG_BOARD_XIAO_BLE)
#define BOARD_ID SIFA_BOARD_XIAO
#elif defined(CONFIG_BOARD_PROMICRO_NRF52840)
#define BOARD_ID SIFA_BOARD_PROMICRO
#else
#define BOARD_ID SIFA_BOARD_UNKNOWN
#endif

static const struct gpio_dt_spec pin_pair = GPIO_DT_SPEC_GET(USER_NODE, pair_gpios);
static const struct gpio_dt_spec led_r = GPIO_DT_SPEC_GET_OR(USER_NODE, led_r_gpios, {0});
static const struct gpio_dt_spec led_g = GPIO_DT_SPEC_GET_OR(USER_NODE, led_g_gpios, {0});
static const struct gpio_dt_spec led_b = GPIO_DT_SPEC_GET_OR(USER_NODE, led_b_gpios, {0});

#define KEY_PAIR  "sifa/rxpair"
#define KEY_FLOOR "sifa/floor"
#define DATA_PREFIX 0x3C
#define PAIR_HOLD_MS 3000

/* ---- events ------------------------------------------------------------------------ */
enum { EV_RX = 1, EV_ACK_SENT, EV_TX_FAILED, EV_USB_CFG, EV_PAIR_EDGE, EV_WAKE };

struct rx_event {
	uint8_t type;
	uint8_t len;
	uint8_t data[SIFA_LINK_MAX_FRAME];
};

K_MSGQ_DEFINE(evq, sizeof(struct rx_event), 24, 4);

static void post(const struct rx_event *ev)
{
	(void)k_msgq_put(&evq, ev, K_NO_WAIT);
}

static void post_simple(uint8_t type)
{
	struct rx_event ev = {.type = type};
	post(&ev);
}

/* ---- state ------------------------------------------------------------------------- */
static uint32_t rx_id;
static sifa_rx_link_t rx;
static sifa_composer_t comp;
static sifa_rp_t rp;
static bool pairing_mode;
static bool paired;
static sifa_pairing_t pairing;
static bool radio_on;
static uint8_t ack_queued; /* ESB ACK payloads we placed in the TX FIFO (0 or 1) */
static sifa_reasm_t usb_reasm;
static bool fwd_active;
static uint32_t fwd_deadline;
static sifa_cp_frame_t fwd_req; /* header of the forwarded request, for timeouts */
static uint32_t fwd_timeouts;
static bool reboot_pending;
static uint32_t reboot_at;
static bool pair_down;
static uint32_t pair_down_at;
static bool pair_hold_fired;

static uint32_t now_ms(void)
{
	return k_uptime_get_32();
}

/* ---- LEDs (USB powered: brightness/power is not a concern) ---------------------------- */
static void led(uint8_t rgb)
{
	if (led_r.port == NULL && led_b.port == NULL && led_g.port) {
		gpio_pin_set_dt(&led_g, rgb != 0); /* single LED boards: any state = on */
		return;
	}
	if (led_r.port) {
		gpio_pin_set_dt(&led_r, (rgb & 1) != 0);
	}
	if (led_g.port) {
		gpio_pin_set_dt(&led_g, (rgb & 2) != 0);
	}
	if (led_b.port) {
		gpio_pin_set_dt(&led_b, (rgb & 4) != 0);
	}
}

static uint32_t led_flash_until;
static void led_update(uint32_t now)
{
	if (pairing_mode) {
		led(((now / 250) & 1) ? 4 : 0); /* blue blink: pairing window open */
	} else if (!sifa_time_reached(now, led_flash_until)) {
		led(2); /* green flash: key event from the pedal */
	} else if (!paired) {
		led(((now / 1000) & 1) ? 1 : 0); /* slow red: not paired */
	} else {
		led(0);
	}
}

/* ---- ESB ------------------------------------------------------------------------------- */
static void esb_handler(struct esb_evt const *evt)
{
	struct rx_event ev;
	struct esb_payload p;
	switch (evt->evt_id) {
	case ESB_EVENT_RX_RECEIVED:
		while (esb_read_rx_payload(&p) == 0) {
			if (p.length <= sizeof(ev.data)) {
				ev.type = EV_RX;
				ev.len = p.length;
				memcpy(ev.data, p.data, p.length);
				post(&ev);
			}
		}
		break;
	case ESB_EVENT_TX_SUCCESS:
		/* a queued ACK payload was consumed (PTX moved on to a new packet) */
		post_simple(EV_ACK_SENT);
		break;
	case ESB_EVENT_TX_FAILED:
		post_simple(EV_TX_FAILED);
		break;
	default:
		break;
	}
}

static int radio_start(const uint8_t base[4], uint8_t prefix, uint8_t channel)
{
	struct esb_config cfg = ESB_DEFAULT_CONFIG;
	cfg.protocol = ESB_PROTOCOL_ESB_DPL;
	cfg.mode = ESB_MODE_PRX;
	cfg.bitrate = ESB_BITRATE_2MBPS;
	cfg.event_handler = esb_handler;
	cfg.selective_auto_ack = false;
	cfg.tx_output_power = 4;

	if (radio_on) {
		esb_stop_rx();
	}
	esb_disable();
	radio_on = false;
	ack_queued = 0;
	int e = esb_init(&cfg);
	uint8_t prefixes[1] = {prefix};
	e = e ? e : esb_set_base_address_0(base);
	e = e ? e : esb_set_prefixes(prefixes, 1);
	e = e ? e : esb_set_rf_channel(channel);
	e = e ? e : esb_enable_pipes(BIT(0));
	e = e ? e : esb_start_rx();
	if (e) {
		LOG_ERR("esb start %d", e);
		return e;
	}
	radio_on = true;
	return 0;
}

static void radio_stop(void)
{
	if (radio_on) {
		esb_stop_rx();
		esb_disable();
	}
	radio_on = false;
	ack_queued = 0;
}

/* keep exactly one ACK payload queued when there is something to say */
static void refill_ack(void)
{
	if (!radio_on || ack_queued) {
		return;
	}
	struct esb_payload p = {0};
	size_t n = 0;
	bool have = pairing_mode ? sifa_rp_ack_payload(&rp, p.data, &n)
				 : sifa_rx_ack_payload(&rx, now_ms(), p.data, &n);
	if (!have || n == 0 || n > CONFIG_ESB_MAX_PAYLOAD_LENGTH) {
		return;
	}
	p.length = (uint8_t)n;
	p.pipe = 0;
	if (esb_write_payload(&p) == 0) {
		ack_queued = 1;
	}
}

static void start_normal_radio(void)
{
	pairing_mode = false;
	if (paired) {
		radio_start(pairing.addr, DATA_PREFIX, pairing.channel);
		refill_ack(); /* e.g. RESYNC must be waiting before the first packet arrives */
	} else {
		radio_stop();
	}
}

/* ---- persistence ------------------------------------------------------------------------- */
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
	return p->channel <= 100;
}

static void persist_floor(void *ctx, uint32_t session)
{
	(void)sifa_store_save(KEY_FLOOR, &session, sizeof(session));
}

/* ---- USB ----------------------------------------------------------------------------------- */
static void comp_emit(void *ctx, const sifa_kbd_report_t *r)
{
	uint8_t boot[8];
	sifa_report_to_boot(r, boot);
	(void)sifa_usb_kbd_send(boot);
	if (!sifa_report_is_empty(r)) {
		led_flash_until = now_ms() + 120;
	}
}

static void send_cp_to_usb(const uint8_t *frame, size_t n)
{
	for (unsigned i = 0;; i++) {
		uint8_t rep[SIFA_USB_CFG_REPORT] = {0};
		if (sifa_chunk_make(frame, n, sizeof(rep), i, rep) == 0) {
			break;
		}
		(void)sifa_usb_cfg_send(rep);
	}
}

static void reply(const sifa_cp_frame_t *req, uint8_t status, const uint8_t *p, uint16_t n)
{
	static uint8_t out[SIFA_CP_MAX_FRAME];
	size_t len = sifa_cp_reply(req, status, p, n, out, sizeof(out));
	if (len) {
		send_cp_to_usb(out, len);
	}
}

/* pedal answered a tunnelled request */
static void link_cp_response(void *ctx, const uint8_t *frame, size_t len)
{
	if (!fwd_active) {
		return; /* late answer after a timeout: the web already got E_PEDAL_TIMEOUT */
	}
	fwd_active = false;
	send_cp_to_usb(frame, len);
}

static void start_pairing(void)
{
	sifa_composer_release_all(&comp);
	if (sifa_rp_start(&rp, rx_id, now_ms()) != 0) {
		return;
	}
	pairing_mode = true;
	static const uint8_t pa[4] = SIFA_PAIR_ADDR;
	radio_start(pa, SIFA_PAIR_PREFIX, SIFA_PAIR_CHANNEL);
}

static bool confirm_ok(const sifa_cp_frame_t *f)
{
	return f->len >= 4 && sifa_get_le32(f->payload) == SIFA_CP_CONFIRM_MAGIC;
}

static void handle_self(const sifa_cp_frame_t *f, uint32_t now)
{
	uint8_t b[64];
	memset(b, 0, sizeof(b));
	switch (f->cmd) {
	case SIFA_CP_HELLO:
		b[SIFA_HELLO_CP_VERSION] = SIFA_CP_VERSION;
		b[SIFA_HELLO_ROLE] = SIFA_ROLE_RECEIVER;
		sifa_put_le16(&b[SIFA_HELLO_CAPS], SIFA_CAP_ESB | SIFA_CAP_USB_HID | SIFA_CAP_FORWARD);
		b[SIFA_HELLO_FW] = SIFA_FW_MAJOR;
		b[SIFA_HELLO_FW + 1] = SIFA_FW_MINOR;
		b[SIFA_HELLO_FW + 2] = SIFA_FW_PATCH;
		b[SIFA_HELLO_BOARD] = BOARD_ID;
		sifa_put_le32(&b[SIFA_HELLO_DEV_ID], rx_id);
		b[SIFA_HELLO_CFG_SCHEMA] = 1;
		b[SIFA_HELLO_MODE] = SIFA_MODE_NA;
		sifa_put_le16(&b[SIFA_HELLO_MAX_PAYLOAD], SIFA_CP_MAX_PAYLOAD);
		b[SIFA_HELLO_LINK_VER] = SIFA_LINK_VERSION;
		reply(f, SIFA_CP_OK, b, SIFA_CP_HELLO_LEN);
		break;
	case SIFA_CP_GET_STATUS: {
		const sifa_rx_pedal_status_t *ps = &rx.pedal;
		b[SIFA_RST_PAIRED] = paired;
		b[SIFA_RST_PEDAL_SEEN] = ps->valid;
		b[SIFA_RST_FLAGS] = (pairing_mode ? SIFA_RST_F_PAIRING : 0) |
				    (fwd_active ? SIFA_RST_F_FWD_BUSY : 0) |
				    (sifa_usb_kbd_ready() ? SIFA_RST_F_USB_READY : 0);
		b[SIFA_RST_CHANNEL] = paired ? pairing.channel : 0;
		sifa_put_le32(&b[SIFA_RST_PEDAL_ID], paired ? pairing.pedal_id : 0);
		sifa_put_le32(&b[SIFA_RST_AGE_MS], rx.seen ? now - rx.last_rx_at : 0xFFFFFFFFu);
		sifa_put_le16(&b[SIFA_RST_BATT_MV], ps->valid ? ps->battery_mv : 0xFFFF);
		b[SIFA_RST_BATT_PCT] = ps->valid ? ps->battery_pct : 0xFF;
		b[SIFA_RST_POWER] = ps->valid ? ps->flags : 0;
		sifa_put_le32(&b[SIFA_RST_CFG_REV], ps->config_revision);
		sifa_put_le32(&b[SIFA_RST_PRESSES], ps->press_count);
		sifa_put_le32(&b[SIFA_RST_UPTIME], now / 1000);
		sifa_put_le32(&b[SIFA_RST_STATUS_AGE], ps->valid ? now - ps->at : 0xFFFFFFFFu);
		reply(f, SIFA_CP_OK, b, SIFA_RST_LEN);
		break;
	}
	case SIFA_CP_GET_DIAG: {
		uint32_t v[SIFA_RDIAG_COUNT] = {
			[SIFA_RDIAG_RX_OK] = rx.st.rx_ok,
			[SIFA_RDIAG_AUTH_FAIL] = rx.st.auth_fail,
			[SIFA_RDIAG_FOREIGN] = rx.st.foreign,
			[SIFA_RDIAG_DUP] = rx.st.dup,
			[SIFA_RDIAG_STALE] = rx.st.stale,
			[SIFA_RDIAG_RESYNC_SENT] = rx.st.resync_sent,
			[SIFA_RDIAG_HOLD_TIMEOUTS] = rx.st.hold_timeouts,
			[SIFA_RDIAG_TAPS] = rx.st.taps,
			[SIFA_RDIAG_TAP_OVERFLOW] = rx.st.tap_overflow,
			[SIFA_RDIAG_USB_DROPS] = sifa_usb_drops(),
			[SIFA_RDIAG_FWD_TIMEOUTS] = fwd_timeouts,
		};
		b[0] = SIFA_RDIAG_COUNT;
		for (int i = 0; i < SIFA_RDIAG_COUNT; i++) {
			sifa_put_le32(&b[1 + 4 * i], v[i]);
		}
		reply(f, SIFA_CP_OK, b, 1 + 4 * SIFA_RDIAG_COUNT);
		break;
	}
	case SIFA_CP_PAIR_START:
		if (fwd_active) {
			reply(f, SIFA_CP_E_BUSY, NULL, 0);
			break;
		}
		start_pairing();
		b[0] = SIFA_PAIR_WINDOW_S;
		reply(f, pairing_mode ? SIFA_CP_OK : SIFA_CP_E_BUSY, b, 1);
		break;
	case SIFA_CP_UNPAIR:
		if (!confirm_ok(f)) {
			reply(f, SIFA_CP_E_CONFIRM, NULL, 0);
			break;
		}
		sifa_rx_clear_pairing(&rx);
		paired = false;
		memset(&pairing, 0, sizeof(pairing));
		(void)sifa_store_delete(KEY_FLOOR);
		reply(f, sifa_store_delete(KEY_PAIR) == 0 ? SIFA_CP_OK : SIFA_CP_E_STORAGE, NULL, 0);
		start_normal_radio();
		break;
	case SIFA_CP_RELEASE_ALL:
		sifa_composer_release_all(&comp);
		reply(f, SIFA_CP_OK, NULL, 0);
		break;
	case SIFA_CP_REBOOT:
		if (!confirm_ok(f)) {
			reply(f, SIFA_CP_E_CONFIRM, NULL, 0);
			break;
		}
		sifa_composer_release_all(&comp);
		reply(f, SIFA_CP_OK, NULL, 0);
		reboot_pending = true;
		reboot_at = now + 300;
		break;
	case SIFA_CP_GET_CONFIG:
	case SIFA_CP_SET_CONFIG:
	case SIFA_CP_RESET_CONFIG:
		/* the receiver has no key configuration: address the pedal (target 1) */
		reply(f, SIFA_CP_E_UNSUPPORTED, NULL, 0);
		break;
	default:
		reply(f, SIFA_CP_E_UNKNOWN_CMD, NULL, 0);
		break;
	}
}

static void usb_cfg_report(const uint8_t *d, size_t len, uint32_t now)
{
	if (sifa_reasm_push(&usb_reasm, d, len) != SIFA_REASM_DONE) {
		return;
	}
	static sifa_cp_frame_t f;
	static uint8_t out[SIFA_CP_MAX_FRAME];
	int e = sifa_cp_decode(usb_reasm.buf, usb_reasm.len, &f);
	if (e != SIFA_CP_OK) {
		size_t n = sifa_cp_error_for_raw(usb_reasm.buf, usb_reasm.len, (uint8_t)e, out,
						 sizeof(out));
		if (n) {
			send_cp_to_usb(out, n);
		}
		return;
	}
	if (f.cmd & SIFA_CP_RESP) {
		return;
	}
	if (f.target == SIFA_CP_TARGET_SELF) {
		handle_self(&f, now);
		return;
	}
	if (f.target != SIFA_CP_TARGET_PEDAL) {
		reply(&f, SIFA_CP_E_PARAM, NULL, 0);
		return;
	}
	if (!paired || pairing_mode) {
		reply(&f, pairing_mode ? SIFA_CP_E_BUSY : SIFA_CP_E_NOT_PAIRED, NULL, 0);
		return;
	}
	if (fwd_active || !sifa_rx_forward_cp(&rx, usb_reasm.buf, usb_reasm.len)) {
		reply(&f, SIFA_CP_E_BUSY, NULL, 0);
		return;
	}
	fwd_req = f;
	fwd_req.len = 0;
	fwd_active = true;
	fwd_deadline = now + SIFA_RX_FORWARD_TIMEOUT_MS;
	rx.want_config_window = true;
	refill_ack();
}

static void usb_cfg_out(const uint8_t *data, size_t len)
{
	struct rx_event ev = {.type = EV_USB_CFG};
	ev.len = (uint8_t)MIN(len, (size_t)SIFA_USB_CFG_REPORT);
	memcpy(ev.data, data, ev.len);
	post(&ev);
}

static void usb_kbd_ready(bool ready)
{
	post_simple(EV_WAKE);
}

static void usb_vbus(bool present)
{
}

/* ---- pair button ---------------------------------------------------------------------- */
static struct gpio_callback cb_pair;

static void pair_isr(const struct device *port, struct gpio_callback *cb, uint32_t pins)
{
	post_simple(EV_PAIR_EDGE);
}

static void pair_update(uint32_t now)
{
	bool down = gpio_pin_get_dt(&pin_pair) == 1;
	if (down && !pair_down) {
		pair_down = true;
		pair_down_at = now;
		pair_hold_fired = false;
	} else if (!down) {
		pair_down = false;
	}
	if (pair_down && !pair_hold_fired && now - pair_down_at >= PAIR_HOLD_MS) {
		pair_hold_fired = true;
		if (!pairing_mode && !fwd_active) {
			start_pairing();
		}
	}
}

/* ---- pairing progress ------------------------------------------------------------------ */
static void pairing_service(uint32_t now)
{
	if (!pairing_mode) {
		return;
	}
	if (!sifa_rp_tick(&rp, now)) {
		/* window closed (committed + linger, or timeout): back to normal */
		start_normal_radio();
	}
}

static void on_rx_frame(const uint8_t *d, size_t len, uint32_t now)
{
	if (pairing_mode) {
		bool had = rp.ack_len > 0;
		uint8_t before[8];
		memcpy(before, rp.ack, sizeof(before));
		if (sifa_rp_on_frame(&rp, now, d, len)) {
			/* commit: persist, then switch keys; radio stays on the pairing channel
			 * until the linger time is over so PAIR_DONE reaches the pedal */
			pairing = rp.res;
			if (save_pairing(&pairing) == 0) {
				uint32_t zero = 0;
				(void)sifa_store_save(KEY_FLOOR, &zero, sizeof(zero));
				paired = true;
				sifa_rx_set_pairing(&rx, pairing.key, pairing.pedal_id, 0);
			}
		}
		/* replace a stale queued answer (PAIR_RESP -> PAIR_DONE, or a new RESP) */
		if (had && memcmp(before, rp.ack, sizeof(before)) != 0 && ack_queued) {
			esb_flush_tx();
			ack_queued = 0;
		}
		refill_ack();
		return;
	}
	sifa_rx_on_frame(&rx, now, d, len);
	refill_ack();
}

/* ---- main ------------------------------------------------------------------------------ */
int main(void)
{
	uint8_t idb[8] = {0};
	(void)hwinfo_get_device_id(idb, sizeof(idb));
	rx_id = sifa_get_le32(idb);

	const struct gpio_dt_spec *leds[] = {&led_r, &led_g, &led_b};
	for (int i = 0; i < 3; i++) {
		if (leds[i]->port) {
			gpio_pin_configure_dt(leds[i], GPIO_OUTPUT_INACTIVE);
		}
	}
	if (gpio_is_ready_dt(&pin_pair)) {
		gpio_pin_configure_dt(&pin_pair, GPIO_INPUT);
		gpio_pin_interrupt_configure_dt(&pin_pair, GPIO_INT_EDGE_BOTH);
		gpio_init_callback(&cb_pair, pair_isr, BIT(pin_pair.pin));
		gpio_add_callback(pin_pair.port, &cb_pair);
	}

	int e = sifa_store_init();
	if (e) {
		LOG_ERR("settings %d", e);
	}
	sifa_composer_init(&comp, comp_emit, NULL);
	sifa_rx_cb_t rcb = {persist_floor, link_cp_response, NULL};
	sifa_rx_init(&rx, &rcb, &comp);
	paired = load_pairing(&pairing);
	if (paired) {
		uint32_t floor = 0;
		(void)sifa_store_load(KEY_FLOOR, &floor, sizeof(floor));
		sifa_rx_set_pairing(&rx, pairing.key, pairing.pedal_id, floor);
	}
	sifa_reasm_reset(&usb_reasm);

	sifa_usb_cb_t ucb = {usb_cfg_out, usb_kbd_ready, usb_vbus};
	e = sifa_usb_init(SIFA_USB_PID_RECEIVER, "SIFA Receiver", &ucb);
	if (e) {
		LOG_ERR("usb %d", e);
	}
	start_normal_radio();

	for (;;) {
		uint32_t now = now_ms();
		uint32_t next = now + 250; /* LED animation and housekeeping */
		uint32_t t;
		if (sifa_composer_tick(&comp, now, &t) && (int32_t)(t - next) < 0) {
			next = t;
		}
		if (sifa_rx_tick(&rx, now, &t) && (int32_t)(t - next) < 0) {
			next = t;
		}
		if (pair_down && !pair_hold_fired) {
			t = pair_down_at + PAIR_HOLD_MS;
			if ((int32_t)(t - next) < 0) {
				next = t;
			}
		}
		int32_t wait = (int32_t)(next - now);
		struct rx_event ev;
		bool got = k_msgq_get(&evq, &ev, wait > 0 ? K_MSEC(wait) : K_NO_WAIT) == 0;
		now = now_ms();
		if (got) {
			switch (ev.type) {
			case EV_RX:
				on_rx_frame(ev.data, ev.len, now);
				break;
			case EV_ACK_SENT:
				ack_queued = 0;
				refill_ack();
				break;
			case EV_USB_CFG:
				usb_cfg_report(ev.data, ev.len, now);
				break;
			case EV_PAIR_EDGE:
				break;
			case EV_WAKE:
				if (!sifa_usb_kbd_ready()) {
					sifa_composer_release_all(&comp);
				}
				break;
			default:
				break;
			}
		}
		pair_update(now);
		pairing_service(now);
		if (fwd_active && sifa_time_reached(now, fwd_deadline)) {
			fwd_active = false;
			fwd_timeouts++;
			sifa_rx_forward_cancel(&rx);
			reply(&fwd_req, SIFA_CP_E_PEDAL_TIMEOUT, NULL, 0);
		}
		if (reboot_pending && sifa_time_reached(now, reboot_at)) {
			sys_reboot(SYS_REBOOT_COLD);
		}
		led_update(now);
	}
	return 0;
}
