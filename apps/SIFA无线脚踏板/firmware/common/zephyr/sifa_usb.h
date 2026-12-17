/* SIFA Wireless - USB device: boot keyboard + vendor HID for the web configurator. */
#ifndef SIFA_USB_H
#define SIFA_USB_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define SIFA_USB_VID         0x1209 /* pid.codes; prototype only, see docs */
#define SIFA_USB_PID_PEDAL    0x0001 /* pid.codes test PID */
#define SIFA_USB_PID_RECEIVER 0x0002 /* pid.codes test PID */
#define SIFA_USB_CFG_REPORT  64

typedef struct {
	/* 64 byte output report from the configurator (called in USB thread context) */
	void (*cfg_out)(const uint8_t *data, size_t len);
	/* keyboard interface usable state changed (configured & not suspended) */
	void (*kbd_ready)(bool ready);
	/* VBUS presence changed */
	void (*vbus)(bool present);
} sifa_usb_cb_t;

int sifa_usb_init(uint16_t pid, const char *product, const sifa_usb_cb_t *cb);
/* queue an 8 byte boot keyboard report; reports are sent strictly in order */
int sifa_usb_kbd_send(const uint8_t report[8]);
bool sifa_usb_kbd_ready(void);
/* queue a 64 byte vendor input report */
int sifa_usb_cfg_send(const uint8_t report[SIFA_USB_CFG_REPORT]);
bool sifa_usb_vbus_present(void);
uint32_t sifa_usb_drops(void);

#endif
