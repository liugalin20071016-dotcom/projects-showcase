#include "sifa/debounce.h"

#include "sifa/util.h"

void sifa_debounce_init(sifa_debounce_t *db, uint16_t debounce_ms, bool strict,
			bool initial_pressed, uint32_t now)
{
	db->stable = initial_pressed;
	db->raw = initial_pressed;
	db->strict = strict;
	db->debounce_ms = debounce_ms;
	db->raw_since = now;
	db->lock_until = now;
	db->locked = false;
}

sifa_db_event_t sifa_debounce_update(sifa_debounce_t *db, uint32_t now, bool raw,
				     bool *has_next, uint32_t *next_ms)
{
	*has_next = false;
	if (raw != db->raw) {
		db->raw = raw;
		db->raw_since = now;
	}
	if (db->locked && !sifa_time_reached(now, db->lock_until)) {
		*has_next = true;
		*next_ms = db->lock_until;
		return SIFA_DB_NONE;
	}
	db->locked = false;

	if (db->raw == db->stable) {
		return SIFA_DB_NONE;
	}

	bool need_stable = db->raw ? db->strict : true; /* release is always confirmed */
	uint32_t stable_at = db->raw_since + db->debounce_ms;
	if (need_stable && !sifa_time_reached(now, stable_at)) {
		*has_next = true;
		*next_ms = stable_at;
		return SIFA_DB_NONE;
	}

	db->stable = db->raw;
	db->locked = true;
	db->lock_until = now + db->debounce_ms;
	*has_next = true; /* re-check after the lock: level may differ by then */
	*next_ms = db->lock_until;
	return db->stable ? SIFA_DB_PRESS : SIFA_DB_RELEASE;
}
