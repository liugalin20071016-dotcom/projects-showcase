/*
 * SIFA Wireless - HID output composer.
 *
 * Turns "held state" + queued "taps" into a sequence of full keyboard reports.
 * A tap is key down for pulse_ms, then up, then a SIFA_TAP_GAP_MS gap before the next
 * queued tap. Used by the receiver (executes taps locally so a lost wireless key-up
 * can never leave a key stuck) and by the pedal's own USB/BLE outputs.
 */
#ifndef SIFA_COMPOSER_H
#define SIFA_COMPOSER_H

#include <stdbool.h>
#include <stdint.h>

#include "sifa/hid.h"

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_COMPOSER_QUEUE 8

typedef void (*sifa_emit_fn)(void *ctx, const sifa_kbd_report_t *report);

typedef struct {
	uint8_t mods;
	uint8_t usage;
	uint16_t pulse_ms;
} sifa_tap_t;

typedef struct {
	sifa_emit_fn emit;
	void *ctx;
	sifa_kbd_report_t state;
	sifa_tap_t queue[SIFA_COMPOSER_QUEUE];
	uint8_t q_head;
	uint8_t q_count;
	bool tap_active;
	sifa_tap_t tap;
	uint32_t tap_end;
	bool gap_active;
	uint32_t gap_end;
	sifa_kbd_report_t last;
} sifa_composer_t;

void sifa_composer_init(sifa_composer_t *c, sifa_emit_fn emit, void *ctx);
void sifa_composer_set_state(sifa_composer_t *c, uint32_t now, const sifa_kbd_report_t *state);
/* Returns false if the tap queue is full (tap dropped, counted by caller). */
bool sifa_composer_tap(sifa_composer_t *c, uint32_t now, uint8_t mods, uint8_t usage,
		       uint16_t pulse_ms);
/* Drops everything and always emits an empty report (even if already empty). */
void sifa_composer_release_all(sifa_composer_t *c);
/* Advance timers. Returns true and sets *next when the caller must call again. */
bool sifa_composer_tick(sifa_composer_t *c, uint32_t now, uint32_t *next);
bool sifa_composer_idle(const sifa_composer_t *c);

#ifdef __cplusplus
}
#endif
#endif
