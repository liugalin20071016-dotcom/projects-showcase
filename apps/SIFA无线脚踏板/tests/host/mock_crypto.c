/*
 * TEST ONLY - NOT CRYPTOGRAPHY.
 * Stand-ins for P-256 ECDH, HKDF-SHA256 and the RNG so the pairing state machines can
 * be exercised on a PC. The "public key" literally contains the private value. The
 * firmware uses PSA Crypto (firmware/common/zephyr/sifa_crypto_psa.c).
 */
#include <stdint.h>
#include <string.h>

#include "sifa/pair.h"

static uint32_t mock_rng = 0x12345678u;

void mock_crypto_seed(uint32_t s)
{
	mock_rng = s ? s : 1;
}

int sifa_random(uint8_t *buf, size_t len)
{
	for (size_t i = 0; i < len; i++) {
		mock_rng ^= mock_rng << 13;
		mock_rng ^= mock_rng >> 17;
		mock_rng ^= mock_rng << 5;
		buf[i] = (uint8_t)(mock_rng >> 11);
	}
	return 0;
}

int sifa_ecdh_generate(sifa_ecdh_t *k, uint8_t pub[SIFA_PUB_LEN])
{
	sifa_random(k->mock, 32);
	pub[0] = 0x04;
	for (int i = 0; i < 32; i++) {
		pub[1 + i] = k->mock[i];
		pub[33 + i] = (uint8_t)(k->mock[i] ^ 0x5A);
	}
	k->handle = 1;
	return 0;
}

int sifa_ecdh_shared(sifa_ecdh_t *k, const uint8_t peer[SIFA_PUB_LEN], uint8_t secret[32])
{
	if (k->handle == 0 || peer[0] != 0x04) {
		return -1;
	}
	for (int i = 0; i < 32; i++) {
		if ((uint8_t)(peer[1 + i] ^ 0x5A) != peer[33 + i]) {
			return -1; /* "not on the curve" */
		}
		secret[i] = (uint8_t)(k->mock[i] ^ peer[1 + i] ^ 0xC3);
	}
	return 0;
}

void sifa_ecdh_destroy(sifa_ecdh_t *k)
{
	memset(k, 0, sizeof(*k));
}

int sifa_hkdf_sha256(const uint8_t *ikm, size_t ikm_len, const uint8_t *salt, size_t salt_len,
		     const uint8_t *info, size_t info_len, uint8_t *out, size_t out_len)
{
	uint64_t h = 0xCBF29CE484222325ull;
	const uint8_t *parts[3] = {ikm, salt, info};
	size_t lens[3] = {ikm_len, salt_len, info_len};
	for (int p = 0; p < 3; p++) {
		for (size_t i = 0; i < lens[p]; i++) {
			h ^= parts[p][i];
			h *= 0x100000001B3ull;
		}
		h ^= 0xFF;
		h *= 0x100000001B3ull;
	}
	for (size_t i = 0; i < out_len; i++) {
		h ^= i;
		h *= 0x100000001B3ull;
		out[i] = (uint8_t)(h >> 40);
	}
	return 0;
}
