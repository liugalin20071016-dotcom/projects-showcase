#include "sifa/composer.h"

#include <string.h>

#include "sifa/config.h"
#include "sifa/util.h"

static void publish(sifa_composer_t *c)
{
	sifa_kbd_report_t out = c->state;
	if (c->tap_active) {
		sifa_kbd_report_t t;
		sifa_report_clear(&t);
		(void)sifa_report_add(&t, c->tap.mods, c->tap.usage);
		sifa_report_merge(&out, &c->state, &t);
	}
	if (!sifa_report_equal(&out, &c->last)) {
		c->last = out;
		c->emit(c->ctx, &out);
	}
}

void sifa_composer_init(sifa_composer_t *c, sifa_emit_fn emit, void *ctx)
{
	memset(c, 0, sizeof(*c));
	c->emit = emit;
	c->ctx = ctx;
}

static void start_next(sifa_composer_t *c, uint32_t now)
{
	if (c->tap_active || c->q_count == 0) {
		return;
	}
	if (c->gap_active && !sifa_time_reached(now, c->gap_end)) {
		return;
	}
	c->gap_active = false;
	c->tap = c->queue[c->q_head];
	c->q_head = (uint8_t)((c->q_head + 1) % SIFA_COMPOSER_QUEUE);
	c->q_count--;
	c->tap_active = true;
	c->tap_end = now + c->tap.pulse_ms;
	publish(c);
}

void sifa_composer_set_state(sifa_composer_t *c, uint32_t now, const sifa_kbd_report_t *state)
{
	c->state = *state;
	publish(c);
	start_next(c, now);
}

bool sifa_composer_tap(sifa_composer_t *c, uint32_t now, uint8_t mods, uint8_t usage,
		       uint16_t pulse_ms)
{
	if (c->q_count >= SIFA_COMPOSER_QUEUE) {
		return false;
	}
	if (pulse_ms < SIFA_PULSE_MIN_MS) {
		pulse_ms = SIFA_PULSE_MIN_MS;
	} else if (pulse_ms > SIFA_PULSE_MAX_MS) {
		pulse_ms = SIFA_PULSE_MAX_MS;
	}
	uint8_t idx = (uint8_t)((c->q_head + c->q_count) % SIFA_COMPOSER_QUEUE);
	c->queue[idx].mods = mods;
	c->queue[idx].usage = usage;
	c->queue[idx].pulse_ms = pulse_ms;
	c->q_count++;
	start_next(c, now);
	return true;
}

void sifa_composer_release_all(sifa_composer_t *c)
{
	sifa_report_clear(&c->state);
	c->q_count = 0;
	c->q_head = 0;
	c->tap_active = false;
	c->gap_active = false;
	sifa_report_clear(&c->last);
	c->emit(c->ctx, &c->last);
}

bool sifa_composer_tick(sifa_composer_t *c, uint32_t now, uint32_t *next)
{
	if (c->tap_active && sifa_time_reached(now, c->tap_end)) {
		c->tap_active = false;
		c->gap_active = true;
		c->gap_end = now + SIFA_TAP_GAP_MS;
		publish(c);
	}
	start_next(c, now);
	if (c->tap_active) {
		*next = c->tap_end;
		return true;
	}
	if (c->gap_active && c->q_count > 0) {
		*next = c->gap_end;
		return true;
	}
	if (c->gap_active && sifa_time_reached(now, c->gap_end)) {
		c->gap_active = false;
	}
	return false;
}

bool sifa_composer_idle(const sifa_composer_t *c)
{
	return !c->tap_active && c->q_count == 0;
}
