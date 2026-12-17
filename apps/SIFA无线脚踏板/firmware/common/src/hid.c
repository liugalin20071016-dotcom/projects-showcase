#include "sifa/hid.h"

#include <string.h>

void sifa_report_clear(sifa_kbd_report_t *r)
{
	memset(r, 0, sizeof(*r));
}

bool sifa_report_is_empty(const sifa_kbd_report_t *r)
{
	if (r->mods) {
		return false;
	}
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (r->keys[i]) {
			return false;
		}
	}
	return true;
}

bool sifa_report_equal(const sifa_kbd_report_t *a, const sifa_kbd_report_t *b)
{
	return memcmp(a, b, sizeof(*a)) == 0;
}

bool sifa_report_add(sifa_kbd_report_t *r, uint8_t mods, uint8_t usage)
{
	r->mods |= mods;
	if (usage == 0) {
		return true;
	}
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (r->keys[i] == usage) {
			return true;
		}
	}
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (r->keys[i] == 0) {
			r->keys[i] = usage;
			return true;
		}
	}
	return false;
}

void sifa_report_remove(sifa_kbd_report_t *r, uint8_t mods, uint8_t usage)
{
	r->mods &= (uint8_t)~mods;
	if (usage == 0) {
		return;
	}
	int w = 0;
	uint8_t keys[SIFA_HID_KEY_SLOTS] = {0};
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (r->keys[i] && r->keys[i] != usage) {
			keys[w++] = r->keys[i];
		}
	}
	memcpy(r->keys, keys, sizeof(keys));
}

void sifa_report_merge(sifa_kbd_report_t *out, const sifa_kbd_report_t *a,
		       const sifa_kbd_report_t *b)
{
	sifa_kbd_report_t tmp = *a;
	tmp.mods |= b->mods;
	for (int i = 0; i < SIFA_HID_KEY_SLOTS; i++) {
		if (b->keys[i]) {
			(void)sifa_report_add(&tmp, 0, b->keys[i]);
		}
	}
	*out = tmp;
}

void sifa_report_to_boot(const sifa_kbd_report_t *r, uint8_t out[8])
{
	out[0] = r->mods;
	out[1] = 0;
	memcpy(&out[2], r->keys, SIFA_HID_KEY_SLOTS);
}
