/* LED feedback. XIAO: RGB (active low). ProMicro/SuperMini: one LED (any colour = on).
 * LEDs are off by default (power); only short flashes and pairing/error patterns. */
#include <zephyr/device.h>
#include <zephyr/drivers/gpio.h>
#include <zephyr/kernel.h>

#include "app.h"

static const struct gpio_dt_spec led_r = GPIO_DT_SPEC_GET_OR(DT_ALIAS(led0), gpios, {0});
static const struct gpio_dt_spec led_g = GPIO_DT_SPEC_GET_OR(DT_ALIAS(led1), gpios, {0});
static const struct gpio_dt_spec led_b = GPIO_DT_SPEC_GET_OR(DT_ALIAS(led2), gpios, {0});

static uint8_t pat_color;
static uint32_t pat_on, pat_period;
static void flash_off(struct k_timer *t);
static void pat_tick(struct k_timer *t);
K_TIMER_DEFINE(flash_timer, flash_off, NULL);
K_TIMER_DEFINE(pat_timer, pat_tick, NULL);

static void raw_set(uint8_t c)
{
	bool single = (led_g.port == NULL && led_b.port == NULL);
	if (led_r.port) {
		gpio_pin_set_dt(&led_r, single ? (c != 0) : (c & LED_RED) != 0);
	}
	if (led_g.port) {
		gpio_pin_set_dt(&led_g, (c & LED_GREEN) != 0);
	}
	if (led_b.port) {
		gpio_pin_set_dt(&led_b, (c & LED_BLUE) != 0);
	}
}

void leds_init(void)
{
	const struct gpio_dt_spec *l[] = {&led_r, &led_g, &led_b};
	for (int i = 0; i < 3; i++) {
		if (l[i]->port && gpio_is_ready_dt(l[i])) {
			gpio_pin_configure_dt(l[i], GPIO_OUTPUT_INACTIVE);
		}
	}
}

void leds_set(uint8_t color)
{
	k_timer_stop(&pat_timer);
	k_timer_stop(&flash_timer);
	pat_period = 0;
	raw_set(color);
}

static void flash_off(struct k_timer *t)
{
	raw_set(LED_OFF);
}

void leds_flash(uint8_t color, uint32_t ms)
{
	if (pat_period) {
		return; /* a pattern owns the LED */
	}
	raw_set(color);
	k_timer_start(&flash_timer, K_MSEC(ms), K_NO_WAIT);
}

static void pat_tick(struct k_timer *t)
{
	static bool on;
	on = !on;
	raw_set(on ? pat_color : LED_OFF);
	k_timer_start(&pat_timer, K_MSEC(on ? pat_on : pat_period - pat_on), K_NO_WAIT);
}

void leds_pattern(uint8_t color, uint32_t on_ms, uint32_t period_ms)
{
	k_timer_stop(&pat_timer);
	k_timer_stop(&flash_timer);
	if (color == LED_OFF || period_ms <= on_ms) {
		pat_period = 0;
		raw_set(LED_OFF);
		return;
	}
	pat_color = color;
	pat_on = on_ms;
	pat_period = period_ms;
	raw_set(LED_OFF);
	k_timer_start(&pat_timer, K_MSEC(10), K_NO_WAIT);
}
