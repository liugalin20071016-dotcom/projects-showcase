/*
 * SIFA Wireless - pedal debounce state machine.
 *
 * Default ("eager") mode reports PRESS on the first edge (lowest latency) and then
 * ignores bounce for debounce_ms. RELEASE is only reported after the contact has been
 * open continuously for debounce_ms. Strict mode also requires the press to be stable.
 *
 * Feed it with sifa_debounce_update() on every GPIO edge and when the deadline it
 * returned via *next_ms expires. Time is a free running millisecond counter.
 */
#ifndef SIFA_DEBOUNCE_H
#define SIFA_DEBOUNCE_H

#include <stdbool.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

typedef enum {
	SIFA_DB_NONE = 0,
	SIFA_DB_PRESS,
	SIFA_DB_RELEASE,
} sifa_db_event_t;

typedef struct {
	bool stable;        /* debounced state, true = pressed */
	bool raw;           /* last sampled level, true = pressed */
	bool strict;
	uint16_t debounce_ms;
	uint32_t raw_since; /* time raw last changed */
	uint32_t lock_until;/* no state change before this */
	bool locked;
} sifa_debounce_t;

/* initial_pressed: state found at boot. A pedal held at boot is reported as
 * already pressed without generating a PRESS event (no stale action). */
void sifa_debounce_init(sifa_debounce_t *db, uint16_t debounce_ms, bool strict,
			bool initial_pressed, uint32_t now);
/* Returns an event (at most one per call). *next_ms is set to the absolute time the
 * caller must call again (with the current raw level) or left untouched and
 * *has_next=false when nothing is pending. */
sifa_db_event_t sifa_debounce_update(sifa_debounce_t *db, uint32_t now, bool raw,
				     bool *has_next, uint32_t *next_ms);

#ifdef __cplusplus
}
#endif
#endif
