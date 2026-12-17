/*
 * BLE mode of the pedal: HID over GATT keyboard (NCS bt_hids) + Battery Service.
 * Just Works bonding (no display/keyboard on the pedal), encryption required for
 * HID reports. Only started when the mode switch selects BLE at boot.
 */
#include <string.h>

#include <bluetooth/services/hids.h>
#include <zephyr/bluetooth/bluetooth.h>
#include <zephyr/bluetooth/conn.h>
#include <zephyr/bluetooth/gatt.h>
#include <zephyr/bluetooth/services/bas.h>
#include <zephyr/bluetooth/uuid.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>
#include <zephyr/settings/settings.h>

#include "app.h"
#include "sifa/cp_payload.h"

LOG_MODULE_REGISTER(ble_hid, LOG_LEVEL_INF);

#define INPUT_REP_LEN  8
#define OUTPUT_REP_LEN 1

BT_HIDS_DEF(hids_obj, OUTPUT_REP_LEN, INPUT_REP_LEN);

static struct bt_conn *cur_conn;
static bool secured;
static bool boot_mode;
static struct k_work adv_work;

static const struct bt_data ad[] = {
	BT_DATA_BYTES(BT_DATA_GAP_APPEARANCE, (CONFIG_BT_DEVICE_APPEARANCE >> 0) & 0xff,
		      (CONFIG_BT_DEVICE_APPEARANCE >> 8) & 0xff),
	BT_DATA_BYTES(BT_DATA_FLAGS, (BT_LE_AD_GENERAL | BT_LE_AD_NO_BREDR)),
	BT_DATA_BYTES(BT_DATA_UUID16_ALL, BT_UUID_16_ENCODE(BT_UUID_HIDS_VAL),
		      BT_UUID_16_ENCODE(BT_UUID_BAS_VAL)),
};

static const struct bt_data sd[] = {
	BT_DATA(BT_DATA_NAME_COMPLETE, CONFIG_BT_DEVICE_NAME, sizeof(CONFIG_BT_DEVICE_NAME) - 1),
};

static void adv_handler(struct k_work *w)
{
	if (cur_conn) {
		return;
	}
	int e = bt_le_adv_start(BT_LE_ADV_CONN_FAST_2, ad, ARRAY_SIZE(ad), sd, ARRAY_SIZE(sd));
	if (e && e != -EALREADY) {
		LOG_ERR("adv start %d", e);
	}
}

static void connected(struct bt_conn *conn, uint8_t err)
{
	if (err) {
		k_work_submit(&adv_work);
		return;
	}
	if (cur_conn) {
		bt_conn_disconnect(conn, BT_HCI_ERR_REMOTE_USER_TERM_CONN);
		return;
	}
	cur_conn = bt_conn_ref(conn);
	secured = false;
	boot_mode = false;
	bt_hids_connected(&hids_obj, conn);
	/* ask for encryption (bonded hosts re-encrypt without user interaction) */
	bt_conn_set_security(conn, BT_SECURITY_L2);
	app_post_simple(EV_BLE_STATE);
}

static void disconnected(struct bt_conn *conn, uint8_t reason)
{
	if (conn != cur_conn) {
		return;
	}
	bt_hids_disconnected(&hids_obj, conn);
	bt_conn_unref(cur_conn);
	cur_conn = NULL;
	secured = false;
	app_post_simple(EV_BLE_STATE);
}

static void recycled(void)
{
	k_work_submit(&adv_work);
}

static void security_changed(struct bt_conn *conn, bt_security_t level, enum bt_security_err err)
{
	if (conn == cur_conn) {
		secured = !err && level >= BT_SECURITY_L2;
		app_post_simple(EV_BLE_STATE);
	}
}

BT_CONN_CB_DEFINE(conn_cbs) = {
	.connected = connected,
	.disconnected = disconnected,
	.recycled = recycled,
	.security_changed = security_changed,
};

static void pm_evt(enum bt_hids_pm_evt evt, struct bt_conn *conn)
{
	if (conn == cur_conn) {
		boot_mode = (evt == BT_HIDS_PM_EVT_BOOT_MODE_ENTERED);
	}
}

static void outp_rep(struct bt_hids_rep *rep, struct bt_conn *conn, bool write)
{
	/* LED state from the host is not used */
}

static void boot_outp_rep(struct bt_hids_rep *rep, struct bt_conn *conn, bool write)
{
}

static void auth_cancel(struct bt_conn *conn)
{
}

static void pairing_complete(struct bt_conn *conn, bool bonded)
{
	LOG_INF("paired, bonded %d", bonded);
}

static void pairing_failed(struct bt_conn *conn, enum bt_security_err reason)
{
	LOG_WRN("pairing failed %d", reason);
}

static struct bt_conn_auth_cb auth_cb = {
	.cancel = auth_cancel,
};

static struct bt_conn_auth_info_cb auth_info_cb = {
	.pairing_complete = pairing_complete,
	.pairing_failed = pairing_failed,
};

static int hids_setup(void)
{
	static const uint8_t report_map[] = {
		0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, /* Generic Desktop / Keyboard / Application */
		0x05, 0x07, 0x19, 0xE0, 0x29, 0xE7, 0x15, 0x00, 0x25, 0x01, 0x75, 0x01, 0x95, 0x08,
		0x81, 0x02, /* modifiers */
		0x95, 0x01, 0x75, 0x08, 0x81, 0x01, /* reserved */
		0x95, 0x06, 0x75, 0x08, 0x15, 0x00, 0x26, 0xA4, 0x00, 0x05, 0x07, 0x19, 0x00, 0x29,
		0xA4, 0x81, 0x00, /* 6 key array, usages 0..0xA4 */
		0x95, 0x05, 0x75, 0x01, 0x05, 0x08, 0x19, 0x01, 0x29, 0x05, 0x91, 0x02, /* LEDs */
		0x95, 0x01, 0x75, 0x03, 0x91, 0x01, /* LED padding */
		0xC0,
	};
	struct bt_hids_init_param p = {0};
	p.rep_map.data = report_map;
	p.rep_map.size = sizeof(report_map);
	p.info.bcd_hid = 0x0101;
	p.info.b_country_code = 0;
	p.info.flags = BT_HIDS_REMOTE_WAKE | BT_HIDS_NORMALLY_CONNECTABLE;
	struct bt_hids_inp_rep *in = &p.inp_rep_group_init.reports[0];
	in->size = INPUT_REP_LEN;
	in->id = 0;
	p.inp_rep_group_init.cnt = 1;
	struct bt_hids_outp_feat_rep *out = &p.outp_rep_group_init.reports[0];
	out->size = OUTPUT_REP_LEN;
	out->id = 0;
	out->handler = outp_rep;
	p.outp_rep_group_init.cnt = 1;
	p.is_kb = true;
	p.boot_kb_outp_rep_handler = boot_outp_rep;
	p.pm_evt_handler = pm_evt;
	return bt_hids_init(&hids_obj, &p);
}

int ble_hid_init(void)
{
	k_work_init(&adv_work, adv_handler);
	int e = bt_conn_auth_cb_register(&auth_cb);
	e = e ? e : bt_conn_auth_info_cb_register(&auth_info_cb);
	e = e ? e : hids_setup();
	if (e) {
		return e;
	}
	e = bt_enable(NULL);
	if (e) {
		return e;
	}
	/* bonds live in the settings storage */
	settings_load_subtree("bt");
	k_work_submit(&adv_work);
	return 0;
}

bool ble_hid_ready(void)
{
	return cur_conn != NULL && secured;
}

uint8_t ble_hid_link_state(void)
{
	if (!cur_conn) {
		return SIFA_LINK_ST_DOWN;
	}
	return secured ? SIFA_LINK_ST_SECURE : SIFA_LINK_ST_READY;
}

int ble_hid_send(const sifa_kbd_report_t *r)
{
	if (!ble_hid_ready()) {
		return -ENOTCONN;
	}
	uint8_t d[INPUT_REP_LEN];
	sifa_report_to_boot(r, d);
	if (boot_mode) {
		return bt_hids_boot_kb_inp_rep_send(&hids_obj, cur_conn, d, sizeof(d), NULL);
	}
	return bt_hids_inp_rep_send(&hids_obj, cur_conn, 0, d, sizeof(d), NULL);
}

void ble_hid_battery(uint8_t pct)
{
	if (pct <= 100) {
		bt_bas_set_battery_level(pct);
	}
}

static void unpair_cb(const struct bt_bond_info *info, void *data)
{
	(void)info;
	(void)data;
}

int ble_hid_pair_new(void)
{
	if (cur_conn) {
		bt_conn_disconnect(cur_conn, BT_HCI_ERR_REMOTE_USER_TERM_CONN);
	}
	bt_foreach_bond(BT_ID_DEFAULT, unpair_cb, NULL);
	int e = bt_unpair(BT_ID_DEFAULT, BT_ADDR_LE_ANY);
	bt_le_adv_stop();
	k_work_submit(&adv_work);
	return e;
}
