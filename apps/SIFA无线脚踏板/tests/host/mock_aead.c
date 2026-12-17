/*
 * TEST ONLY - NOT CRYPTOGRAPHY.
 * A keyed mixing function standing in for AES-128-CCM so the link/replay/session
 * logic can be exercised on a PC. It provides the same interface and fails on any
 * modification of key, nonce, AAD, ciphertext or tag, which is all these tests need.
 * The firmware uses PSA Crypto AES-CCM (firmware/common/zephyr/sifa_crypto_psa.c).
 */
#include <stdint.h>
#include <string.h>

#include "sifa/link.h"

static uint64_t mix(uint64_t h, uint8_t b)
{
	h ^= b;
	h *= 0x100000001B3ull;
	h ^= h >> 29;
	return h;
}

static uint64_t absorb(uint64_t h, const uint8_t *p, size_t n)
{
	for (size_t i = 0; i < n; i++) {
		h = mix(h, p[i]);
	}
	return h;
}

static uint64_t base(const uint8_t key[16], const uint8_t nonce[13])
{
	uint64_t h = 0xCBF29CE484222325ull;
	h = absorb(h, key, 16);
	return absorb(h, nonce, 13);
}

static void keystream(uint64_t b, uint8_t *out, const uint8_t *in, size_t n)
{
	for (size_t i = 0; i < n; i++) {
		uint64_t k = mix(b ^ (0x9E3779B97F4A7C15ull * (i + 1)), (uint8_t)i);
		out[i] = in[i] ^ (uint8_t)(k >> 24);
	}
}

static void mac(uint64_t b, const uint8_t *aad, size_t aad_len, const uint8_t *ct, size_t len,
		uint8_t tag[8])
{
	uint64_t h = absorb(b ^ 0xA5A5A5A5A5A5A5A5ull, aad, aad_len);
	h = mix(h, 0xFF);
	h = absorb(h, ct, len);
	h = mix(h, (uint8_t)len);
	for (int i = 0; i < 8; i++) {
		h = mix(h, (uint8_t)i);
		tag[i] = (uint8_t)(h >> 32);
	}
}

int sifa_aead_encrypt(const uint8_t key[16], const uint8_t nonce[13], const uint8_t *aad,
		      size_t aad_len, const uint8_t *pt, size_t len, uint8_t *ct, uint8_t tag[8])
{
	uint64_t b = base(key, nonce);
	keystream(b, ct, pt, len);
	mac(b, aad, aad_len, ct, len, tag);
	return 0;
}

int sifa_aead_decrypt(const uint8_t key[16], const uint8_t nonce[13], const uint8_t *aad,
		      size_t aad_len, const uint8_t *ct, size_t len, const uint8_t tag[8],
		      uint8_t *pt)
{
	uint64_t b = base(key, nonce);
	uint8_t t[8];
	mac(b, aad, aad_len, ct, len, t);
	uint8_t diff = 0;
	for (int i = 0; i < 8; i++) {
		diff |= (uint8_t)(t[i] ^ tag[i]);
	}
	if (diff) {
		return -1;
	}
	keystream(b, pt, ct, len);
	return 0;
}
