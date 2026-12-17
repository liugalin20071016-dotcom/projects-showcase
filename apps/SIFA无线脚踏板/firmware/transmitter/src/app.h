/* SIFA Wireless pedal (transmitter) - internal interfaces between modules. */
#ifndef SIFA_TX_APP_H
#define SIFA_TX_APP_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#include "sifa/hid.h"
#include "sifa/link.h"
#include "sifa/pair.h"
#include "sifa/pedal_link.h"

/* ---- events into the main loop ------------------------------------------------ */
enum ev_type {
	EV_PEDAL_EDGE = 1,
	EV_PAIR_EDGE,
	EV_MODE_EDGE,
	EV_ESB_DONE,     /* radio finished a frame: ok, ack payload */
	EV_USB_CFG,      /* 64 byte vendor report from the web configurator */
	EV_USB_KBD,      /* USB keyboard ready state changed */
	EV_BLE_STATE,    /* BLE connection/security changed */
	EV_WAKE,         /* just re-evaluate timers */
};

struct app_event {
	uint8_t type;
	bool ok;
	uint8_t len;
	uint8_t data[SIFA_LINK_MAX_FRAME];
};

void app_post(const struct app_event *ev);
void app_post_simple(uint8_t type);
uint32_t app_now(void);

/* ---- LEDs ------------------------------------------------------------------------ */
#define LED_OFF   0
#define LED_RED   1
#define LED_GREEN 2
#define LED_BLUE  4
#define LED_WHITE 7

void leds_init(void);
void leds_set(uint8_t color);
/* short non-blocking flash */
void leds_flash(uint8_t color, uint32_t ms);
/* periodic blink pattern until leds_pattern(LED_OFF, 0, 0) */
void leds_pattern(uint8_t color, uint32_t on_ms, uint32_t period_ms);

/* ---- battery --------------------------------------------------------------------- */
typedef struct {
	uint16_t mv;  /* 0xFFFF unknown */
	uint8_t pct;  /* 0xFF unknown */
	bool charging;
	bool usb_power;
	bool valid;
} batt_state_t;

int battery_init(void);
void battery_sample(void);
const batt_state_t *battery_get(void);

/* ---- ESB link (2.4 GHz mode) ------------------------------------------------------- */
int esb_link_init(void);
/* start normal operation with a stored pairing; NULL = unpaired (only pairing works) */
int esb_link_start(const sifa_pairing_t *pairing, sifa_pedal_link_t *pl);
int esb_link_start_pairing(sifa_pp_t *pp);
bool esb_link_pairing(void);
/* called from the main loop: hand the next frame to the radio when idle */
void esb_link_service(uint32_t now);
/* radio completed (from EV_ESB_DONE) */
void esb_link_on_done(uint32_t now, bool ok, const uint8_t *ack, size_t len);
uint32_t esb_link_next_deadline(uint32_t now);
bool esb_link_idle(void);

/* ---- BLE HID (BLE mode) -------------------------------------------------------------- */
int ble_hid_init(void);
bool ble_hid_ready(void);
uint8_t ble_hid_link_state(void);
int ble_hid_send(const sifa_kbd_report_t *r);
void ble_hid_battery(uint8_t pct);
/* delete bonds and advertise for a new host */
int ble_hid_pair_new(void);

#endif
