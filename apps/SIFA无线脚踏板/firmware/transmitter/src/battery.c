/*
 * Battery voltage, charging state, USB power.
 *  XIAO nRF52840: VBAT -> 1M/510k divider -> P0.31 (AIN7). The divider's low side is
 *    switched by P0.14 which must stay LOW all the time (if it floats/high, P0.31 sees
 *    full battery voltage which exceeds its rating). P0.17 = BQ25101 /CHG (low while
 *    charging). P0.13 LOW selects the 100 mA charge current.
 *  ProMicro/SuperMini: battery feeds VDDH, measured internally as VDDH/5 (to be
 *    verified on the actual clone, see docs).
 * Percentage is an estimate from a generic Li-ion open circuit curve.
 */
#include <zephyr/device.h>
#include <zephyr/drivers/adc.h>
#include <zephyr/drivers/gpio.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>

#include "app.h"
#include "sifa_usb.h"

LOG_MODULE_REGISTER(battery, LOG_LEVEL_INF);

#define USER_NODE DT_PATH(zephyr_user)

#if DT_NODE_HAS_PROP(USER_NODE, io_channels)
static const struct adc_dt_spec adc_ch = ADC_DT_SPEC_GET(USER_NODE);
#define HAVE_ADC 1
#else
#define HAVE_ADC 0
#endif

static const struct gpio_dt_spec bat_read = GPIO_DT_SPEC_GET_OR(USER_NODE, bat_read_gpios, {0});
static const struct gpio_dt_spec chg = GPIO_DT_SPEC_GET_OR(USER_NODE, chg_gpios, {0});
static const struct gpio_dt_spec chg_cur = GPIO_DT_SPEC_GET_OR(USER_NODE, chg_current_gpios, {0});

/* battery mV = adc mV * num / den */
#define DIV_NUM DT_PROP_OR(USER_NODE, battery_divider_num, 1)
#define DIV_DEN DT_PROP_OR(USER_NODE, battery_divider_den, 1)

static batt_state_t st = {0xFFFF, 0xFF, false, false, false};

static const uint16_t curve_mv[] = {4200, 4100, 4000, 3900, 3800, 3750, 3700, 3650, 3600, 3500, 3300};
static const uint8_t curve_pct[] = {100, 90, 78, 65, 50, 40, 30, 20, 12, 5, 0};

static uint8_t mv_to_pct(uint16_t mv)
{
	if (mv >= curve_mv[0]) {
		return 100;
	}
	for (size_t i = 1; i < ARRAY_SIZE(curve_mv); i++) {
		if (mv >= curve_mv[i]) {
			uint32_t span = curve_mv[i - 1] - curve_mv[i];
			uint32_t off = mv - curve_mv[i];
			return (uint8_t)(curve_pct[i] + (curve_pct[i - 1] - curve_pct[i]) * off / span);
		}
	}
	return 0;
}

int battery_init(void)
{
	if (bat_read.port) {
		/* keep the divider enabled: P0.14 low, always */
		gpio_pin_configure_dt(&bat_read, GPIO_OUTPUT_INACTIVE);
	}
	if (chg_cur.port) {
		gpio_pin_configure_dt(&chg_cur, GPIO_OUTPUT_INACTIVE); /* low = 100 mA */
	}
	if (chg.port) {
		gpio_pin_configure_dt(&chg, GPIO_INPUT);
	}
#if HAVE_ADC
	if (!adc_is_ready_dt(&adc_ch)) {
		return -ENODEV;
	}
	return adc_channel_setup_dt(&adc_ch);
#else
	return 0;
#endif
}

void battery_sample(void)
{
	st.usb_power = sifa_usb_vbus_present();
	st.charging = chg.port ? gpio_pin_get_dt(&chg) == 1 : false;
#if HAVE_ADC
	int16_t raw = 0;
	struct adc_sequence seq = {
		.buffer = &raw,
		.buffer_size = sizeof(raw),
	};
	if (adc_sequence_init_dt(&adc_ch, &seq) == 0 && adc_read_dt(&adc_ch, &seq) == 0) {
		int32_t mv = raw < 0 ? 0 : raw;
		if (adc_raw_to_millivolts_dt(&adc_ch, &mv) == 0) {
			mv = mv * DIV_NUM / DIV_DEN;
			if (mv > 2500 && mv < 4600) {
				st.mv = (uint16_t)mv;
				st.pct = mv_to_pct(st.mv);
				st.valid = true;
				return;
			}
		}
	}
#endif
	/* no plausible reading: report unknown rather than a guess */
	st.mv = 0xFFFF;
	st.pct = 0xFF;
	st.valid = false;
}

const batt_state_t *battery_get(void)
{
	return &st;
}
