/* SIFA Wireless - small persistent key/value helper on Zephyr settings (NVS backend).
 * NVS writes are atomic per entry: a power cut during a write leaves the previous
 * value readable. Callers add their own CRC/validation on top (config blob has one). */
#ifndef SIFA_STORE_H
#define SIFA_STORE_H
#include <stddef.h>
#include <stdint.h>

int sifa_store_init(void);
/* returns bytes read (>0), 0 if absent, <0 on error */
int sifa_store_load(const char *key, void *buf, size_t len);
int sifa_store_save(const char *key, const void *buf, size_t len);
int sifa_store_delete(const char *key);
#endif
