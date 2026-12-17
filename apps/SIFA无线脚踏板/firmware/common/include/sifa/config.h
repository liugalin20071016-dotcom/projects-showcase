/*
 * SIFA Wireless - pedal configuration model.
 *
 * The pedal (transmitter) owns and persists the configuration. The receiver never
 * stores pedal configuration; it only executes primitive tap/state messages.
 * Binary layout is specified in protocol/PROTOCOL.md (section "Config blob") and is
 * always (de)serialised field by field, little endian.
 */
#ifndef SIFA_CONFIG_H
#define SIFA_CONFIG_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#define SIFA_CFG_MAGIC          0x31434653u /* "SFC1" little endian */
#define SIFA_CFG_SCHEMA_VERSION 1
#define SIFA_CFG_HEADER_SIZE    19
#define SIFA_CFG_STEP_SIZE      4
#define SIFA_MACRO_MAX_STEPS    32
#define SIFA_CFG_MAX_SIZE       (SIFA_CFG_HEADER_SIZE + SIFA_MACRO_MAX_STEPS * SIFA_CFG_STEP_SIZE + 4)

/* limits (also enforced by the web configurator) */
#define SIFA_DEBOUNCE_MIN_MS   2
#define SIFA_DEBOUNCE_MAX_MS   30
#define SIFA_DEBOUNCE_DEF_MS   10
#define SIFA_PULSE_MIN_MS      20
#define SIFA_PULSE_MAX_MS      200
#define SIFA_PULSE_DEF_MS      50
#define SIFA_MACRO_MAX_REPEAT  5
#define SIFA_MACRO_MAX_WAIT_MS 5000
#define SIFA_MACRO_MAX_TOTAL_MS 10000
#define SIFA_TAP_GAP_MS        10 /* key-up time kept between two taps */

typedef enum {
	SIFA_TRIG_TAP_ON_PRESS = 0, /* default: one tap when pressed, holding does not repeat */
	SIFA_TRIG_HOLD = 1,         /* key follows pedal (down while pressed) */
	SIFA_TRIG_TAP_ON_RELEASE = 2,
	SIFA_TRIG_MACRO = 3,        /* run macro once per press (manual only) */
	SIFA_TRIG_COUNT
} sifa_trigger_mode_t;

typedef enum {
	SIFA_POWER_GAME = 0, /* faster idle polling, lower wake latency */
	SIFA_POWER_ECO = 1,
	SIFA_POWER_COUNT
} sifa_power_profile_t;

typedef enum {
	SIFA_STEP_PRESS = 1,       /* hold key (mods, usage) */
	SIFA_STEP_RELEASE = 2,     /* release key (mods, usage) */
	SIFA_STEP_TAP = 3,         /* down for pulse_ms, then up */
	SIFA_STEP_WAIT = 4,        /* wait value ms */
	SIFA_STEP_RELEASE_ALL = 5,
} sifa_step_op_t;

#define SIFA_CFG_FLAG_STRICT_DEBOUNCE 0x01 /* also debounce the press edge (adds latency) */
#define SIFA_CFG_FLAGS_MASK           0x01

typedef struct {
	uint8_t op;
	uint8_t mods;
	uint16_t value; /* usage (low byte) for key ops, milliseconds for WAIT */
} sifa_macro_step_t;

typedef struct {
	uint8_t flags;
	uint32_t revision;
	uint8_t trigger_mode;
	uint8_t debounce_ms;
	uint16_t pulse_ms;
	uint8_t key_mods;
	uint8_t key_usage;
	uint8_t power_profile;
	uint8_t macro_repeat;
	uint8_t macro_len;
	sifa_macro_step_t macro[SIFA_MACRO_MAX_STEPS];
} sifa_config_t;

typedef enum {
	SIFA_CFG_OK = 0,
	SIFA_CFG_ERR_SIZE,
	SIFA_CFG_ERR_MAGIC,
	SIFA_CFG_ERR_SCHEMA,
	SIFA_CFG_ERR_CRC,
	SIFA_CFG_ERR_FLAGS,
	SIFA_CFG_ERR_TRIGGER,
	SIFA_CFG_ERR_DEBOUNCE,
	SIFA_CFG_ERR_PULSE,
	SIFA_CFG_ERR_KEY,
	SIFA_CFG_ERR_POWER,
	SIFA_CFG_ERR_REPEAT,
	SIFA_CFG_ERR_MACRO_LEN,
	SIFA_CFG_ERR_MACRO_STEP,
	SIFA_CFG_ERR_MACRO_TIME,
	SIFA_CFG_ERR_MACRO_KEYS,
} sifa_cfg_err_t;

/* Factory default: tap Q (0x14) for 50 ms on press, 10 ms debounce. revision 0. */
void sifa_config_default(sifa_config_t *cfg);
/* Semantic validation (ranges, macro limits). */
sifa_cfg_err_t sifa_config_validate(const sifa_config_t *cfg);
/* Worst case run time of one macro execution including repeats, in ms. */
uint32_t sifa_config_macro_duration(const sifa_config_t *cfg);
/* Serialise; returns bytes written or 0 if buf too small. Always appends crc32. */
size_t sifa_config_encode(const sifa_config_t *cfg, uint8_t *buf, size_t cap);
/* Parse + crc + validate. cfg is only written on success. */
sifa_cfg_err_t sifa_config_decode(const uint8_t *buf, size_t len, sifa_config_t *cfg);
const char *sifa_cfg_err_str(sifa_cfg_err_t e);

#ifdef __cplusplus
}
#endif
#endif
