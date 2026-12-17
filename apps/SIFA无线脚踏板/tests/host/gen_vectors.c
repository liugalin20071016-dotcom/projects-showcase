/*
 * Generates protocol/test-vectors.json from the firmware C code, so the web
 * configurator (TypeScript) is tested against exactly what the firmware produces.
 * Usage: sifa_gen_vectors.exe <out.json>
 */
#include <stdio.h>
#include <string.h>

#include "sifa/config.h"
#include "sifa/cp.h"
#include "sifa/cp_payload.h"
#include "sifa/hid.h"
#include "sifa/util.h"

static FILE *o;

static void hex(const uint8_t *p, size_t n)
{
	fputc('"', o);
	for (size_t i = 0; i < n; i++) {
		fprintf(o, "%02x", p[i]);
	}
	fputc('"', o);
}

static void cfg_json(const sifa_config_t *c)
{
	fprintf(o, "{\"flags\":%u,\"revision\":%u,\"triggerMode\":%u,\"debounceMs\":%u,\"pulseMs\":%u,"
		   "\"keyMods\":%u,\"keyUsage\":%u,\"powerProfile\":%u,\"macroRepeat\":%u,\"macro\":[",
		c->flags, c->revision, c->trigger_mode, c->debounce_ms, c->pulse_ms, c->key_mods,
		c->key_usage, c->power_profile, c->macro_repeat);
	for (int i = 0; i < c->macro_len; i++) {
		fprintf(o, "%s{\"op\":%u,\"mods\":%u,\"value\":%u}", i ? "," : "", c->macro[i].op,
			c->macro[i].mods, c->macro[i].value);
	}
	fprintf(o, "]}");
}

static void frame(const char *name, uint8_t cmd, uint8_t target, uint16_t txn, uint8_t status,
		  const uint8_t *pl, uint16_t n, int last)
{
	static sifa_cp_frame_t f;
	uint8_t out[SIFA_CP_MAX_FRAME];
	memset(&f, 0, sizeof(f));
	f.cmd = cmd;
	f.target = target;
	f.txn = txn;
	f.status = status;
	f.len = n;
	if (n) {
		memcpy(f.payload, pl, n);
	}
	size_t len = sifa_cp_encode(&f, out, sizeof(out));
	fprintf(o, "    {\"name\":\"%s\",\"cmd\":%u,\"target\":%u,\"txn\":%u,\"status\":%u,\"payload\":",
		name, cmd, target, txn, status);
	hex(pl, n);
	fprintf(o, ",\"frame\":");
	hex(out, len);
	fprintf(o, ",\"reports64\":[");
	for (unsigned i = 0;; i++) {
		uint8_t rep[64] = {0};
		if (sifa_chunk_make(out, len, sizeof(rep), i, rep) == 0) {
			break;
		}
		fprintf(o, "%s", i ? "," : "");
		hex(rep, sizeof(rep));
	}
	fprintf(o, "]}%s\n", last ? "" : ",");
}

int main(int argc, char **argv)
{
	if (argc < 2 || (o = fopen(argv[1], "w")) == NULL) {
		fprintf(stderr, "usage: %s out.json\n", argv[0]);
		return 2;
	}
	const uint8_t check[] = "123456789";
	fprintf(o, "{\n  \"generator\": \"tests/host/gen_vectors.c\",\n");
	fprintf(o, "  \"crc16_123456789\": %u,\n  \"crc32_123456789\": %u,\n",
		sifa_crc16(check, 9), sifa_crc32(check, 9));

	/* configs */
	sifa_config_t def, hold, mac;
	sifa_config_default(&def);
	hold = def;
	hold.revision = 7;
	hold.trigger_mode = SIFA_TRIG_HOLD;
	hold.key_mods = SIFA_MOD_LCTRL | SIFA_MOD_LSHIFT;
	hold.key_usage = SIFA_HID_USAGE_A;
	hold.debounce_ms = 15;
	hold.power_profile = SIFA_POWER_ECO;
	hold.flags = SIFA_CFG_FLAG_STRICT_DEBOUNCE;
	mac = def;
	mac.revision = 3;
	mac.trigger_mode = SIFA_TRIG_MACRO;
	mac.macro_repeat = 2;
	mac.pulse_ms = 60;
	mac.macro_len = 4;
	mac.macro[0] = (sifa_macro_step_t){SIFA_STEP_TAP, 0, SIFA_HID_USAGE_Q};
	mac.macro[1] = (sifa_macro_step_t){SIFA_STEP_WAIT, 0, 250};
	mac.macro[2] = (sifa_macro_step_t){SIFA_STEP_PRESS, SIFA_MOD_LSHIFT, 0x1A};
	mac.macro[3] = (sifa_macro_step_t){SIFA_STEP_RELEASE_ALL, 0, 0};
	const sifa_config_t *cfgs[] = {&def, &hold, &mac};
	const char *names[] = {"default", "hold_ctrl_shift_a", "macro"};
	uint8_t blob[SIFA_CFG_MAX_SIZE];
	fprintf(o, "  \"configs\": [\n");
	for (int i = 0; i < 3; i++) {
		size_t n = sifa_config_encode(cfgs[i], blob, sizeof(blob));
		sifa_config_t back;
		int err = sifa_config_decode(blob, n, &back);
		fprintf(o, "    {\"name\":\"%s\",\"valid\":%s,\"config\":", names[i], err ? "false" : "true");
		cfg_json(cfgs[i]);
		fprintf(o, ",\"blob\":");
		hex(blob, n);
		fprintf(o, ",\"macroDurationMs\":%u}%s\n", sifa_config_macro_duration(cfgs[i]),
			i < 2 ? "," : "");
	}
	fprintf(o, "  ],\n");

	/* invalid configs: encoded (bypassing validation) and the error decode returns */
	sifa_config_t bad[6];
	const char *bnames[6] = {"pulse_too_short", "debounce_too_long", "bad_usage",
				 "macro_too_long_time", "macro_empty", "bad_trigger"};
	for (int i = 0; i < 6; i++) {
		bad[i] = def;
	}
	bad[0].pulse_ms = 10;
	bad[1].debounce_ms = 31;
	bad[2].key_usage = 0xE0;
	bad[3] = mac;
	bad[3].macro_repeat = 5;
	bad[3].macro[1].value = 5000;
	bad[4].trigger_mode = SIFA_TRIG_MACRO;
	bad[5].trigger_mode = 9;
	fprintf(o, "  \"invalidConfigs\": [\n");
	for (int i = 0; i < 6; i++) {
		size_t n = sifa_config_encode(&bad[i], blob, sizeof(blob));
		sifa_config_t back;
		int err = sifa_config_decode(blob, n, &back);
		fprintf(o, "    {\"name\":\"%s\",\"blob\":", bnames[i]);
		hex(blob, n);
		fprintf(o, ",\"error\":%d,\"errorName\":\"%s\"}%s\n", err, sifa_cfg_err_str(err),
			i < 5 ? "," : "");
	}
	fprintf(o, "  ],\n");

	/* CP frames */
	uint8_t pl[SIFA_CP_MAX_PAYLOAD];
	fprintf(o, "  \"frames\": [\n");
	frame("hello_req", SIFA_CP_HELLO, SIFA_CP_TARGET_SELF, 1, 0, NULL, 0, 0);
	frame("get_config_pedal_via_rx", SIFA_CP_GET_CONFIG, SIFA_CP_TARGET_PEDAL, 0x1234, 0, NULL, 0,
	      0);
	sifa_put_le32(pl, 6);
	size_t bn = sifa_config_encode(&mac, &pl[4], sizeof(pl) - 4);
	frame("set_config_req_base6", SIFA_CP_SET_CONFIG, SIFA_CP_TARGET_SELF, 42, 0, pl,
	      (uint16_t)(4 + bn), 0);
	sifa_put_le32(pl, 7);
	frame("set_config_ok_resp", SIFA_CP_SET_CONFIG | SIFA_CP_RESP, SIFA_CP_TARGET_SELF, 42,
	      SIFA_CP_OK, pl, 4, 0);
	frame("set_config_conflict_resp", SIFA_CP_SET_CONFIG | SIFA_CP_RESP, SIFA_CP_TARGET_SELF, 43,
	      SIFA_CP_E_CONFLICT, pl, 4, 0);
	sifa_put_le32(pl, SIFA_CP_CONFIRM_MAGIC);
	frame("reset_config_req", SIFA_CP_RESET_CONFIG, SIFA_CP_TARGET_PEDAL, 9, 0, pl, 4, 0);
	/* a long response that needs several 64 byte reports */
	for (int i = 0; i < 200; i++) {
		pl[i] = (uint8_t)(i * 7);
	}
	frame("long_payload_200", SIFA_CP_GET_DIAG | SIFA_CP_RESP, SIFA_CP_TARGET_SELF, 65535, 0, pl,
	      200, 1);
	fprintf(o, "  ]\n}\n");
	fclose(o);
	printf("wrote %s\n", argv[1]);
	return 0;
}
