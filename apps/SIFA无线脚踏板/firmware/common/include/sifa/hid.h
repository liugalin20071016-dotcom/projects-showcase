/*
 * SIFA Wireless - HID keyboard report helpers (platform independent).
 * Usage IDs follow the USB HID Usage Tables, Keyboard/Keypad page (0x07).
 * ASCII is never used as a usage id.
 */
#ifndef SIFA_HID_H
#define SIFA_HID_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_HID_KEY_SLOTS 6

/* Keyboard/Keypad page usages used by defaults and tests */
#define SIFA_HID_USAGE_NONE 0x00
#define SIFA_HID_USAGE_A    0x04
#define SIFA_HID_USAGE_Q    0x14 /* default SIFA reset key in Train Sim World */
#define SIFA_HID_USAGE_MIN  0x04
#define SIFA_HID_USAGE_MAX  0xA4 /* last "normal" key usage we accept */

/* Modifier bitmask (byte 0 of the boot keyboard report) */
#define SIFA_MOD_LCTRL  0x01
#define SIFA_MOD_LSHIFT 0x02
#define SIFA_MOD_LALT   0x04
#define SIFA_MOD_LGUI   0x08
#define SIFA_MOD_RCTRL  0x10
#define SIFA_MOD_RSHIFT 0x20
#define SIFA_MOD_RALT   0x40
#define SIFA_MOD_RGUI   0x80

typedef struct {
	uint8_t mods;
	uint8_t keys[SIFA_HID_KEY_SLOTS];
} sifa_kbd_report_t;

static inline bool sifa_usage_valid(uint8_t usage)
{
	return usage >= SIFA_HID_USAGE_MIN && usage <= SIFA_HID_USAGE_MAX;
}

void sifa_report_clear(sifa_kbd_report_t *r);
bool sifa_report_is_empty(const sifa_kbd_report_t *r);
bool sifa_report_equal(const sifa_kbd_report_t *a, const sifa_kbd_report_t *b);
/* Adds usage (if non-zero) and ORs mods. Returns false if no free slot. */
bool sifa_report_add(sifa_kbd_report_t *r, uint8_t mods, uint8_t usage);
/* Removes usage (if non-zero) and clears mods bits. */
void sifa_report_remove(sifa_kbd_report_t *r, uint8_t mods, uint8_t usage);
/* out = a ∪ b (keys deduplicated, at most 6) */
void sifa_report_merge(sifa_kbd_report_t *out, const sifa_kbd_report_t *a,
		       const sifa_kbd_report_t *b);
/* 8-byte boot-protocol layout: mods, reserved, keys[6] */
void sifa_report_to_boot(const sifa_kbd_report_t *r, uint8_t out[8]);

#ifdef __cplusplus
}
#endif
#endif
