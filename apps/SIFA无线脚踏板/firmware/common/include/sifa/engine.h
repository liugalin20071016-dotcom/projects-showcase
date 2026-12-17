/*
 * SIFA Wireless - action engine (runs on the pedal only).
 *
 * Maps debounced pedal events to output primitives according to the configuration.
 * The engine is the single place where macros execute; outputs only receive
 * primitives (tap / full state / release all), so a macro can never run twice.
 * Macros are only started by a physical press; there is no loop or timer trigger.
 */
#ifndef SIFA_ENGINE_H
#define SIFA_ENGINE_H

#include <stdbool.h>
#include <stdint.h>

#include "sifa/config.h"
#include "sifa/hid.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct {
	void (*tap)(void *ctx, uint8_t mods, uint8_t usage, uint16_t pulse_ms);
	void (*state)(void *ctx, const sifa_kbd_report_t *held);
	void (*release_all)(void *ctx);
	void *ctx;
} sifa_sink_t;

typedef struct {
	const sifa_config_t *cfg;
	sifa_sink_t sink;
	sifa_kbd_report_t held;
	bool macro_running;
	uint8_t step;
	uint8_t rep;
	bool waiting;
	uint32_t wait_until;
	uint32_t actions; /* number of primitives emitted, diagnostics */
} sifa_engine_t;

void sifa_engine_init(sifa_engine_t *e, const sifa_config_t *cfg, const sifa_sink_t *sink);
void sifa_engine_on_pedal(sifa_engine_t *e, uint32_t now, bool pressed);
/* Returns true and sets *next if the engine needs another tick. */
bool sifa_engine_tick(sifa_engine_t *e, uint32_t now, uint32_t *next);
/* Stop macro, forget held keys and ask the sink to release everything. */
void sifa_engine_abort(sifa_engine_t *e);
bool sifa_engine_busy(const sifa_engine_t *e);

#ifdef __cplusplus
}
#endif
#endif
