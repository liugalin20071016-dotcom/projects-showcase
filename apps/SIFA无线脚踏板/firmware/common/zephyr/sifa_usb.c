/*
 * SIFA Wireless - USB device (USBD "next" stack): boot keyboard + vendor HID.
 *
 * Reports are queued and submitted one at a time per interface (the next one when
 * the previous transfer completed), so key-down/key-up order is always preserved and
 * nothing blocks when the host stops polling. When the keyboard interface becomes
 * usable again an empty report is sent first (no stale keys after resume/re-enumeration).
 */
#include "sifa_usb.h"

#include <string.h>

#include <zephyr/device.h>
#include <zephyr/drivers/hwinfo.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>
#include <zephyr/sys/byteorder.h>
#include <zephyr/usb/class/usbd_hid.h>
#include <zephyr/usb/usbd.h>

LOG_MODULE_REGISTER(sifa_usb, LOG_LEVEL_INF);

/* ---- report descriptors -------------------------------------------------------- */

static const uint8_t kbd_desc[] = {
	0x05, 0x01,       /* Usage Page (Generic Desktop) */
	0x09, 0x06,       /* Usage (Keyboard) */
	0xA1, 0x01,       /* Collection (Application) */
	0x05, 0x07,       /*   Usage Page (Keyboard/Keypad) */
	0x19, 0xE0,       /*   Usage Minimum (Left Control) */
	0x29, 0xE7,       /*   Usage Maximum (Right GUI) */
	0x15, 0x00,       /*   Logical Minimum (0) */
	0x25, 0x01,       /*   Logical Maximum (1) */
	0x75, 0x01,       /*   Report Size (1) */
	0x95, 0x08,       /*   Report Count (8) */
	0x81, 0x02,       /*   Input (Data, Var, Abs) modifiers */
	0x95, 0x01,       /*   Report Count (1) */
	0x75, 0x08,       /*   Report Size (8) */
	0x81, 0x01,       /*   Input (Const) reserved */
	0x95, 0x05,       /*   Report Count (5) */
	0x75, 0x01,       /*   Report Size (1) */
	0x05, 0x08,       /*   Usage Page (LEDs) */
	0x19, 0x01,       /*   Usage Minimum (Num Lock) */
	0x29, 0x05,       /*   Usage Maximum (Kana) */
	0x91, 0x02,       /*   Output (Data, Var, Abs) */
	0x95, 0x01,       /*   Report Count (1) */
	0x75, 0x03,       /*   Report Size (3) */
	0x91, 0x01,       /*   Output (Const) */
	0x95, 0x06,       /*   Report Count (6) */
	0x75, 0x08,       /*   Report Size (8) */
	0x15, 0x00,       /*   Logical Minimum (0) */
	0x26, 0xA4, 0x00, /*   Logical Maximum (164) */
	0x05, 0x07,       /*   Usage Page (Keyboard/Keypad) */
	0x19, 0x00,       /*   Usage Minimum (0) */
	0x29, 0xA4,       /*   Usage Maximum (164) */
	0x81, 0x00,       /*   Input (Data, Array) */
	0xC0,             /* End Collection */
};

/* separate top level collection on its own interface: WebHID may open it, while the
 * keyboard collection stays protected by the browser */
static const uint8_t cfg_desc[] = {
	0x06, 0x00, 0xFF, /* Usage Page (Vendor Defined 0xFF00) */
	0x09, 0x01,       /* Usage (0x01) */
	0xA1, 0x01,       /* Collection (Application) */
	0x15, 0x00,       /*   Logical Minimum (0) */
	0x26, 0xFF, 0x00, /*   Logical Maximum (255) */
	0x75, 0x08,       /*   Report Size (8) */
	0x95, 0x40,       /*   Report Count (64) */
	0x09, 0x02,       /*   Usage (0x02) */
	0x81, 0x02,       /*   Input (Data, Var, Abs) */
	0x95, 0x40,       /*   Report Count (64) */
	0x09, 0x03,       /*   Usage (0x03) */
	0x91, 0x02,       /*   Output (Data, Var, Abs) */
	0xC0,             /* End Collection */
};

/* ---- report queues --------------------------------------------------------------- */

#define KBD_Q 16
#define CFG_Q 8

struct rq {
	uint8_t size;
	uint8_t cap;
	uint8_t head, count;
	bool inflight;
	uint8_t *slots; /* cap * size, aligned */
};

static uint8_t __aligned(4) kbd_slots[KBD_Q][8];
static uint8_t __aligned(4) cfg_slots[CFG_Q][SIFA_USB_CFG_REPORT];
static struct rq kq = {8, KBD_Q, 0, 0, false, &kbd_slots[0][0]};
static struct rq cq = {SIFA_USB_CFG_REPORT, CFG_Q, 0, 0, false, &cfg_slots[0][0]};
static struct k_spinlock qlock;

static const struct device *kbd_dev = DEVICE_DT_GET(DT_NODELABEL(hid_kbd));
static const struct device *cfg_dev = DEVICE_DT_GET(DT_NODELABEL(hid_cfg));
static sifa_usb_cb_t cbs;
static volatile bool kbd_iface, cfg_iface, suspended, vbus;
static uint32_t drops;

static void rq_reset(struct rq *q)
{
	q->head = 0;
	q->count = 0;
	q->inflight = false;
}

/* must be called with qlock held; submits the head if idle */
static void rq_kick(struct rq *q, const struct device *dev)
{
	if (q->inflight || q->count == 0) {
		return;
	}
	uint8_t *slot = &q->slots[q->head * q->size];
	q->inflight = true;
	int e = hid_device_submit_report(dev, q->size, slot);
	if (e) {
		/* interface went away: drop the queue */
		drops += q->count;
		rq_reset(q);
	}
}

static int rq_put(struct rq *q, const struct device *dev, const uint8_t *data, bool ready)
{
	k_spinlock_key_t k = k_spin_lock(&qlock);
	int r = 0;
	if (!ready) {
		drops++;
		r = -EAGAIN;
	} else if (q->count >= q->cap) {
		drops++;
		r = -ENOMEM;
	} else {
		uint8_t idx = (uint8_t)((q->head + q->count) % q->cap);
		memcpy(&q->slots[idx * q->size], data, q->size);
		q->count++;
		rq_kick(q, dev);
	}
	k_spin_unlock(&qlock, k);
	return r;
}

static void rq_done(struct rq *q, const struct device *dev)
{
	k_spinlock_key_t k = k_spin_lock(&qlock);
	if (q->inflight && q->count) {
		q->head = (uint8_t)((q->head + 1) % q->cap);
		q->count--;
	}
	q->inflight = false;
	rq_kick(q, dev);
	k_spin_unlock(&qlock, k);
}

bool sifa_usb_kbd_ready(void)
{
	return kbd_iface && !suspended;
}

static void notify_kbd(void)
{
	static bool last;
	bool now = sifa_usb_kbd_ready();
	if (now != last) {
		last = now;
		if (now) {
			static const uint8_t empty[8];
			(void)rq_put(&kq, kbd_dev, empty, true); /* resync: all keys up */
		}
		if (cbs.kbd_ready) {
			cbs.kbd_ready(now);
		}
	}
}

int sifa_usb_kbd_send(const uint8_t report[8])
{
	return rq_put(&kq, kbd_dev, report, sifa_usb_kbd_ready());
}

int sifa_usb_cfg_send(const uint8_t report[SIFA_USB_CFG_REPORT])
{
	return rq_put(&cq, cfg_dev, report, cfg_iface && !suspended);
}

bool sifa_usb_vbus_present(void)
{
	return vbus;
}

uint32_t sifa_usb_drops(void)
{
	return drops;
}

/* ---- HID callbacks --------------------------------------------------------------- */

static void kbd_iface_ready(const struct device *dev, const bool ready)
{
	k_spinlock_key_t k = k_spin_lock(&qlock);
	rq_reset(&kq);
	k_spin_unlock(&qlock, k);
	kbd_iface = ready;
	notify_kbd();
}

static void cfg_iface_ready(const struct device *dev, const bool ready)
{
	k_spinlock_key_t k = k_spin_lock(&qlock);
	rq_reset(&cq);
	k_spin_unlock(&qlock, k);
	cfg_iface = ready;
}

static int kbd_get_report(const struct device *dev, const uint8_t type, const uint8_t id,
			  const uint16_t len, uint8_t *const buf)
{
	if (type != HID_REPORT_TYPE_INPUT || len < 8) {
		return -ENOTSUP;
	}
	memset(buf, 0, 8); /* polled state is always "released" */
	return 8;
}

static int kbd_set_report(const struct device *dev, const uint8_t type, const uint8_t id,
			  const uint16_t len, const uint8_t *const buf)
{
	return type == HID_REPORT_TYPE_OUTPUT ? 0 : -ENOTSUP; /* LED state ignored */
}

static void kbd_report_done(const struct device *dev, const uint8_t *const report)
{
	rq_done(&kq, kbd_dev);
}

static int cfg_get_report(const struct device *dev, const uint8_t type, const uint8_t id,
			  const uint16_t len, uint8_t *const buf)
{
	return -ENOTSUP;
}

static int cfg_set_report(const struct device *dev, const uint8_t type, const uint8_t id,
			  const uint16_t len, const uint8_t *const buf)
{
	if (type != HID_REPORT_TYPE_OUTPUT) {
		return -ENOTSUP;
	}
	if (cbs.cfg_out) {
		cbs.cfg_out(buf, len);
	}
	return 0;
}

static void cfg_output_report(const struct device *dev, const uint16_t len,
			      const uint8_t *const buf)
{
	if (cbs.cfg_out) {
		cbs.cfg_out(buf, len);
	}
}

static void cfg_report_done(const struct device *dev, const uint8_t *const report)
{
	rq_done(&cq, cfg_dev);
}

static void no_idle(const struct device *dev, const uint8_t id, const uint32_t duration)
{
}

static uint32_t get_idle(const struct device *dev, const uint8_t id)
{
	return 0;
}

static void set_proto(const struct device *dev, const uint8_t proto)
{
}

static const struct hid_device_ops kbd_ops = {
	.iface_ready = kbd_iface_ready,
	.get_report = kbd_get_report,
	.set_report = kbd_set_report,
	.set_idle = no_idle,
	.get_idle = get_idle,
	.set_protocol = set_proto,
	.input_report_done = kbd_report_done,
};

static const struct hid_device_ops cfg_ops = {
	.iface_ready = cfg_iface_ready,
	.get_report = cfg_get_report,
	.set_report = cfg_set_report,
	.set_idle = no_idle,
	.get_idle = get_idle,
	.input_report_done = cfg_report_done,
	.output_report = cfg_output_report,
};

/* ---- device ------------------------------------------------------------------------ */

USBD_DEVICE_DEFINE(sifa_usbd, DEVICE_DT_GET(DT_NODELABEL(zephyr_udc0)), SIFA_USB_VID,
		   SIFA_USB_PID_PEDAL);
USBD_DESC_LANG_DEFINE(sifa_lang);
USBD_DESC_MANUFACTURER_DEFINE(sifa_mfr, "SIFA Wireless (prototype)");
USBD_DESC_PRODUCT_DEFINE(sifa_product_pedal, "SIFA Pedal");
USBD_DESC_PRODUCT_DEFINE(sifa_product_rx, "SIFA Receiver");
USBD_DESC_SERIAL_NUMBER_DEFINE(sifa_sn);
USBD_DESC_CONFIG_DEFINE(sifa_fs_cfg_desc, "SIFA");
/* bus powered, 100 mA, remote wakeup not used */
USBD_CONFIGURATION_DEFINE(sifa_fs_config, 0, 100, &sifa_fs_cfg_desc);

static void msg_cb(struct usbd_context *const ctx, const struct usbd_msg *const msg)
{
	switch (msg->type) {
	case USBD_MSG_VBUS_READY:
		vbus = true;
		if (usbd_enable(ctx)) {
			LOG_ERR("usbd_enable failed");
		}
		if (cbs.vbus) {
			cbs.vbus(true);
		}
		break;
	case USBD_MSG_VBUS_REMOVED:
		vbus = false;
		(void)usbd_disable(ctx);
		if (cbs.vbus) {
			cbs.vbus(false);
		}
		break;
	case USBD_MSG_SUSPEND:
		suspended = true;
		notify_kbd();
		break;
	case USBD_MSG_RESUME:
	case USBD_MSG_CONFIGURATION:
		suspended = false;
		notify_kbd();
		break;
	case USBD_MSG_RESET:
		suspended = false;
		break;
	default:
		break;
	}
}

int sifa_usb_init(uint16_t pid, const char *product, const sifa_usb_cb_t *cb)
{
	int e;
	ARG_UNUSED(product);
	if (cb) {
		cbs = *cb;
	}
	if (!device_is_ready(kbd_dev) || !device_is_ready(cfg_dev)) {
		return -ENODEV;
	}
	e = hid_device_register(kbd_dev, kbd_desc, sizeof(kbd_desc), &kbd_ops);
	if (e) {
		return e;
	}
	e = hid_device_register(cfg_dev, cfg_desc, sizeof(cfg_desc), &cfg_ops);
	if (e) {
		return e;
	}
	usbd_device_set_pid(&sifa_usbd, pid);
	e = usbd_add_descriptor(&sifa_usbd, &sifa_lang);
	e = e ? e : usbd_add_descriptor(&sifa_usbd, &sifa_mfr);
	e = e ? e
	      : usbd_add_descriptor(&sifa_usbd, pid == SIFA_USB_PID_RECEIVER ? &sifa_product_rx
									  : &sifa_product_pedal);
	e = e ? e : usbd_add_descriptor(&sifa_usbd, &sifa_sn);
	e = e ? e : usbd_add_configuration(&sifa_usbd, USBD_SPEED_FS, &sifa_fs_config);
	e = e ? e : usbd_register_all_classes(&sifa_usbd, USBD_SPEED_FS, 1, NULL);
	if (e) {
		LOG_ERR("usb setup %d", e);
		return e;
	}
	usbd_device_set_code_triple(&sifa_usbd, USBD_SPEED_FS, 0, 0, 0);
	e = usbd_msg_register_cb(&sifa_usbd, msg_cb);
	e = e ? e : usbd_init(&sifa_usbd);
	if (e) {
		LOG_ERR("usbd_init %d", e);
		return e;
	}
	if (!usbd_can_detect_vbus(&sifa_usbd)) {
		vbus = true;
		e = usbd_enable(&sifa_usbd);
	}
	return e;
}
