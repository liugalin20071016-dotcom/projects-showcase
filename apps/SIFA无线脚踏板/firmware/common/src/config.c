#include "sifa/config.h"

#include <string.h>

#include "sifa/hid.h"
#include "sifa/util.h"

void sifa_config_default(sifa_config_t *cfg)
{
	memset(cfg, 0, sizeof(*cfg));
	cfg->flags = 0;
	cfg->revision = 0;
	cfg->trigger_mode = SIFA_TRIG_TAP_ON_PRESS;
	cfg->debounce_ms = SIFA_DEBOUNCE_DEF_MS;
	cfg->pulse_ms = SIFA_PULSE_DEF_MS;
	cfg->key_mods = 0;
	cfg->key_usage = SIFA_HID_USAGE_Q;
	cfg->power_profile = SIFA_POWER_GAME;
	cfg->macro_repeat = 1;
	cfg->macro_len = 0;
}

static bool key_ok(uint8_t mods, uint8_t usage)
{
	if (usage == 0) {
		return mods != 0; /* modifier-only key is allowed, empty key is not */
	}
	return sifa_usage_valid(usage);
}

uint32_t sifa_config_macro_duration(const sifa_config_t *cfg)
{
	uint32_t one = 0;
	for (int i = 0; i < cfg->macro_len && i < SIFA_MACRO_MAX_STEPS; i++) {
		const sifa_macro_step_t *s = &cfg->macro[i];
		if (s->op == SIFA_STEP_WAIT) {
			one += s->value;
		} else if (s->op == SIFA_STEP_TAP) {
			one += (uint32_t)cfg->pulse_ms + SIFA_TAP_GAP_MS;
		}
	}
	return one * (cfg->macro_repeat ? cfg->macro_repeat : 1);
}

sifa_cfg_err_t sifa_config_validate(const sifa_config_t *cfg)
{
	if (cfg->flags & (uint8_t)~SIFA_CFG_FLAGS_MASK) {
		return SIFA_CFG_ERR_FLAGS;
	}
	if (cfg->trigger_mode >= SIFA_TRIG_COUNT) {
		return SIFA_CFG_ERR_TRIGGER;
	}
	if (cfg->debounce_ms < SIFA_DEBOUNCE_MIN_MS || cfg->debounce_ms > SIFA_DEBOUNCE_MAX_MS) {
		return SIFA_CFG_ERR_DEBOUNCE;
	}
	if (cfg->pulse_ms < SIFA_PULSE_MIN_MS || cfg->pulse_ms > SIFA_PULSE_MAX_MS) {
		return SIFA_CFG_ERR_PULSE;
	}
	if (cfg->trigger_mode != SIFA_TRIG_MACRO && !key_ok(cfg->key_mods, cfg->key_usage)) {
		return SIFA_CFG_ERR_KEY;
	}
	if (cfg->key_usage != 0 && !sifa_usage_valid(cfg->key_usage)) {
		return SIFA_CFG_ERR_KEY;
	}
	if (cfg->power_profile >= SIFA_POWER_COUNT) {
		return SIFA_CFG_ERR_POWER;
	}
	if (cfg->macro_repeat < 1 || cfg->macro_repeat > SIFA_MACRO_MAX_REPEAT) {
		return SIFA_CFG_ERR_REPEAT;
	}
	if (cfg->macro_len > SIFA_MACRO_MAX_STEPS) {
		return SIFA_CFG_ERR_MACRO_LEN;
	}
	if (cfg->trigger_mode == SIFA_TRIG_MACRO && cfg->macro_len == 0) {
		return SIFA_CFG_ERR_MACRO_LEN;
	}
	/* simulate held keys so a macro can never need more than 6 simultaneous keys */
	sifa_kbd_report_t held;
	sifa_report_clear(&held);
	for (int i = 0; i < cfg->macro_len; i++) {
		const sifa_macro_step_t *s = &cfg->macro[i];
		uint8_t usage = (uint8_t)(s->value & 0xFF);
		switch (s->op) {
		case SIFA_STEP_PRESS:
		case SIFA_STEP_TAP:
			if ((s->value >> 8) != 0 || !key_ok(s->mods, usage)) {
				return SIFA_CFG_ERR_MACRO_STEP;
			}
			if (s->op == SIFA_STEP_PRESS && !sifa_report_add(&held, s->mods, usage)) {
				return SIFA_CFG_ERR_MACRO_KEYS;
			}
			if (s->op == SIFA_STEP_TAP) {
				sifa_kbd_report_t t = held;
				if (!sifa_report_add(&t, s->mods, usage)) {
					return SIFA_CFG_ERR_MACRO_KEYS;
				}
			}
			break;
		case SIFA_STEP_RELEASE:
			if ((s->value >> 8) != 0 || !key_ok(s->mods, usage)) {
				return SIFA_CFG_ERR_MACRO_STEP;
			}
			sifa_report_remove(&held, s->mods, usage);
			break;
		case SIFA_STEP_WAIT:
			if (s->mods != 0 || s->value < 1 || s->value > SIFA_MACRO_MAX_WAIT_MS) {
				return SIFA_CFG_ERR_MACRO_STEP;
			}
			break;
		case SIFA_STEP_RELEASE_ALL:
			if (s->mods != 0 || s->value != 0) {
				return SIFA_CFG_ERR_MACRO_STEP;
			}
			sifa_report_clear(&held);
			break;
		default:
			return SIFA_CFG_ERR_MACRO_STEP;
		}
	}
	if (sifa_config_macro_duration(cfg) > SIFA_MACRO_MAX_TOTAL_MS) {
		return SIFA_CFG_ERR_MACRO_TIME;
	}
	return SIFA_CFG_OK;
}

size_t sifa_config_encode(const sifa_config_t *cfg, uint8_t *buf, size_t cap)
{
	uint8_t n = cfg->macro_len > SIFA_MACRO_MAX_STEPS ? SIFA_MACRO_MAX_STEPS : cfg->macro_len;
	size_t need = SIFA_CFG_HEADER_SIZE + (size_t)n * SIFA_CFG_STEP_SIZE + 4;
	if (cap < need) {
		return 0;
	}
	sifa_put_le32(&buf[0], SIFA_CFG_MAGIC);
	buf[4] = SIFA_CFG_SCHEMA_VERSION;
	buf[5] = cfg->flags;
	sifa_put_le32(&buf[6], cfg->revision);
	buf[10] = cfg->trigger_mode;
	buf[11] = cfg->debounce_ms;
	sifa_put_le16(&buf[12], cfg->pulse_ms);
	buf[14] = cfg->key_mods;
	buf[15] = cfg->key_usage;
	buf[16] = cfg->power_profile;
	buf[17] = cfg->macro_repeat;
	buf[18] = n;
	size_t o = SIFA_CFG_HEADER_SIZE;
	for (int i = 0; i < n; i++) {
		buf[o++] = cfg->macro[i].op;
		buf[o++] = cfg->macro[i].mods;
		sifa_put_le16(&buf[o], cfg->macro[i].value);
		o += 2;
	}
	sifa_put_le32(&buf[o], sifa_crc32(buf, o));
	return o + 4;
}

sifa_cfg_err_t sifa_config_decode(const uint8_t *buf, size_t len, sifa_config_t *out)
{
	if (len < SIFA_CFG_HEADER_SIZE + 4 || len > SIFA_CFG_MAX_SIZE) {
		return SIFA_CFG_ERR_SIZE;
	}
	if (sifa_get_le32(&buf[0]) != SIFA_CFG_MAGIC) {
		return SIFA_CFG_ERR_MAGIC;
	}
	if (buf[4] != SIFA_CFG_SCHEMA_VERSION) {
		return SIFA_CFG_ERR_SCHEMA;
	}
	uint8_t n = buf[18];
	if (n > SIFA_MACRO_MAX_STEPS) {
		return SIFA_CFG_ERR_MACRO_LEN;
	}
	size_t body = SIFA_CFG_HEADER_SIZE + (size_t)n * SIFA_CFG_STEP_SIZE;
	if (len != body + 4) {
		return SIFA_CFG_ERR_SIZE;
	}
	if (sifa_get_le32(&buf[body]) != sifa_crc32(buf, body)) {
		return SIFA_CFG_ERR_CRC;
	}
	sifa_config_t c;
	memset(&c, 0, sizeof(c));
	c.flags = buf[5];
	c.revision = sifa_get_le32(&buf[6]);
	c.trigger_mode = buf[10];
	c.debounce_ms = buf[11];
	c.pulse_ms = sifa_get_le16(&buf[12]);
	c.key_mods = buf[14];
	c.key_usage = buf[15];
	c.power_profile = buf[16];
	c.macro_repeat = buf[17];
	c.macro_len = n;
	size_t o = SIFA_CFG_HEADER_SIZE;
	for (int i = 0; i < n; i++) {
		c.macro[i].op = buf[o];
		c.macro[i].mods = buf[o + 1];
		c.macro[i].value = sifa_get_le16(&buf[o + 2]);
		o += 4;
	}
	sifa_cfg_err_t e = sifa_config_validate(&c);
	if (e != SIFA_CFG_OK) {
		return e;
	}
	*out = c;
	return SIFA_CFG_OK;
}

const char *sifa_cfg_err_str(sifa_cfg_err_t e)
{
	static const char *const s[] = {
		"ok",         "size",      "magic",       "schema",     "crc",
		"flags",      "trigger",   "debounce",    "pulse",      "key",
		"power",      "repeat",    "macro_len",   "macro_step", "macro_time",
		"macro_keys",
	};
	return (unsigned)e < sizeof(s) / sizeof(s[0]) ? s[e] : "?";
}
