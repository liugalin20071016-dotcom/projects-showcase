#include "sifa/engine.h"

#include <string.h>

#include "sifa/util.h"

void sifa_engine_init(sifa_engine_t *e, const sifa_config_t *cfg, const sifa_sink_t *sink)
{
	memset(e, 0, sizeof(*e));
	e->cfg = cfg;
	e->sink = *sink;
	sifa_report_clear(&e->held);
}

static void do_tap(sifa_engine_t *e, uint8_t mods, uint8_t usage)
{
	e->actions++;
	e->sink.tap(e->sink.ctx, mods, usage, e->cfg->pulse_ms);
}

static void push_state(sifa_engine_t *e)
{
	e->actions++;
	e->sink.state(e->sink.ctx, &e->held);
}

static void macro_finish(sifa_engine_t *e)
{
	e->macro_running = false;
	e->waiting = false;
	if (!sifa_report_is_empty(&e->held)) {
		sifa_report_clear(&e->held);
		push_state(e);
	}
}

static void macro_run(sifa_engine_t *e, uint32_t now)
{
	const sifa_config_t *c = e->cfg;
	/* bounded: each loop either advances a step or starts a wait */
	for (int guard = 0; guard < SIFA_MACRO_MAX_STEPS * SIFA_MACRO_MAX_REPEAT + 2; guard++) {
		if (!e->macro_running) {
			return;
		}
		if (e->waiting) {
			if (!sifa_time_reached(now, e->wait_until)) {
				return;
			}
			e->waiting = false;
		}
		if (e->step >= c->macro_len) {
			e->rep++;
			e->step = 0;
			if (e->rep >= c->macro_repeat) {
				macro_finish(e);
				return;
			}
		}
		const sifa_macro_step_t *s = &c->macro[e->step++];
		uint8_t usage = (uint8_t)(s->value & 0xFF);
		switch (s->op) {
		case SIFA_STEP_PRESS:
			(void)sifa_report_add(&e->held, s->mods, usage);
			push_state(e);
			break;
		case SIFA_STEP_RELEASE:
			sifa_report_remove(&e->held, s->mods, usage);
			push_state(e);
			break;
		case SIFA_STEP_TAP:
			do_tap(e, s->mods, usage);
			e->waiting = true;
			e->wait_until = now + c->pulse_ms + SIFA_TAP_GAP_MS;
			break;
		case SIFA_STEP_WAIT:
			e->waiting = true;
			e->wait_until = now + s->value;
			break;
		case SIFA_STEP_RELEASE_ALL:
			sifa_report_clear(&e->held);
			push_state(e);
			break;
		default:
			/* validated config never gets here; fail safe */
			sifa_engine_abort(e);
			return;
		}
	}
}

void sifa_engine_on_pedal(sifa_engine_t *e, uint32_t now, bool pressed)
{
	const sifa_config_t *c = e->cfg;
	switch (c->trigger_mode) {
	case SIFA_TRIG_TAP_ON_PRESS:
		if (pressed) {
			do_tap(e, c->key_mods, c->key_usage);
		}
		break;
	case SIFA_TRIG_TAP_ON_RELEASE:
		if (!pressed) {
			do_tap(e, c->key_mods, c->key_usage);
		}
		break;
	case SIFA_TRIG_HOLD:
		if (pressed) {
			(void)sifa_report_add(&e->held, c->key_mods, c->key_usage);
		} else {
			sifa_report_clear(&e->held);
		}
		push_state(e);
		break;
	case SIFA_TRIG_MACRO:
		if (pressed && !e->macro_running) {
			e->macro_running = true;
			e->step = 0;
			e->rep = 0;
			e->waiting = false;
			macro_run(e, now);
		}
		break;
	default:
		break;
	}
}

bool sifa_engine_tick(sifa_engine_t *e, uint32_t now, uint32_t *next)
{
	if (e->macro_running) {
		macro_run(e, now);
	}
	if (e->macro_running && e->waiting) {
		*next = e->wait_until;
		return true;
	}
	return false;
}

void sifa_engine_abort(sifa_engine_t *e)
{
	e->macro_running = false;
	e->waiting = false;
	sifa_report_clear(&e->held);
	e->sink.release_all(e->sink.ctx);
}

bool sifa_engine_busy(const sifa_engine_t *e)
{
	return e->macro_running || !sifa_report_is_empty(&e->held);
}
