#include "sifa_store.h"

#include <errno.h>
#include <string.h>

#include <zephyr/kernel.h>
#include <zephyr/settings/settings.h>

struct load_ctx {
	void *buf;
	size_t len;
	int result;
};

static int direct_cb(const char *key, size_t len, settings_read_cb read_cb, void *cb_arg,
		     void *param)
{
	struct load_ctx *c = param;
	const char *next;
	/* only the exact key, not children */
	if (settings_name_next(key, &next) != 0) {
		return 0;
	}
	if (len > c->len) {
		c->result = -EMSGSIZE;
		return 0;
	}
	ssize_t r = read_cb(cb_arg, c->buf, len);
	c->result = r < 0 ? (int)r : (int)r;
	return 0;
}

int sifa_store_init(void)
{
	return settings_subsys_init();
}

int sifa_store_load(const char *key, void *buf, size_t len)
{
	struct load_ctx c = {buf, len, 0};
	int e = settings_load_subtree_direct(key, direct_cb, &c);
	if (e) {
		return e;
	}
	return c.result;
}

int sifa_store_save(const char *key, const void *buf, size_t len)
{
	return settings_save_one(key, buf, len);
}

int sifa_store_delete(const char *key)
{
	return settings_delete(key);
}
