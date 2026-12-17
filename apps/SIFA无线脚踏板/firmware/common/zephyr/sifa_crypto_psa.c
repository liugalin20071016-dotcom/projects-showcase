/*
 * SIFA Wireless - platform crypto on PSA Crypto (nRF Connect SDK, nrf_security).
 * AES-128-CCM with 8 byte tag, ECDH P-256, HKDF-SHA256, CSPRNG.
 */
#include <string.h>

#include <psa/crypto.h>
#include <zephyr/kernel.h>
#include <zephyr/logging/log.h>

#include "sifa/link.h"
#include "sifa/pair.h"

LOG_MODULE_REGISTER(sifa_crypto, LOG_LEVEL_INF);

#define CCM_ALG PSA_ALG_AEAD_WITH_SHORTENED_TAG(PSA_ALG_CCM, SIFA_LINK_TAG)

static K_MUTEX_DEFINE(crypto_lock);
static bool psa_ready;
static psa_key_id_t aes_id;
static uint8_t aes_cached[SIFA_LINK_KEY_LEN];
static bool aes_valid;

static int ensure_init(void)
{
	if (!psa_ready) {
		psa_status_t s = psa_crypto_init();
		if (s != PSA_SUCCESS) {
			LOG_ERR("psa_crypto_init %d", s);
			return -1;
		}
		psa_ready = true;
	}
	return 0;
}

/* import the AES key once and reuse it while it does not change */
static int aes_key(const uint8_t key[SIFA_LINK_KEY_LEN], psa_key_id_t *id)
{
	if (aes_valid && memcmp(aes_cached, key, SIFA_LINK_KEY_LEN) == 0) {
		*id = aes_id;
		return 0;
	}
	if (aes_valid) {
		psa_destroy_key(aes_id);
		aes_valid = false;
	}
	psa_key_attributes_t a = PSA_KEY_ATTRIBUTES_INIT;
	psa_set_key_usage_flags(&a, PSA_KEY_USAGE_ENCRYPT | PSA_KEY_USAGE_DECRYPT);
	psa_set_key_lifetime(&a, PSA_KEY_LIFETIME_VOLATILE);
	psa_set_key_algorithm(&a, CCM_ALG);
	psa_set_key_type(&a, PSA_KEY_TYPE_AES);
	psa_set_key_bits(&a, 128);
	psa_status_t s = psa_import_key(&a, key, SIFA_LINK_KEY_LEN, &aes_id);
	psa_reset_key_attributes(&a);
	if (s != PSA_SUCCESS) {
		LOG_ERR("aes import %d", s);
		return -1;
	}
	memcpy(aes_cached, key, SIFA_LINK_KEY_LEN);
	aes_valid = true;
	*id = aes_id;
	return 0;
}

int sifa_aead_encrypt(const uint8_t key[SIFA_LINK_KEY_LEN], const uint8_t nonce[SIFA_LINK_NONCE_LEN],
		      const uint8_t *aad, size_t aad_len, const uint8_t *pt, size_t len,
		      uint8_t *ct, uint8_t tag[SIFA_LINK_TAG])
{
	uint8_t buf[SIFA_LINK_MAX_PLAIN + SIFA_LINK_TAG];
	size_t olen = 0;
	psa_key_id_t id;
	int r = -1;
	if (len > SIFA_LINK_MAX_PLAIN) {
		return -1;
	}
	k_mutex_lock(&crypto_lock, K_FOREVER);
	if (ensure_init() == 0 && aes_key(key, &id) == 0) {
		psa_status_t s = psa_aead_encrypt(id, CCM_ALG, nonce, SIFA_LINK_NONCE_LEN, aad,
						  aad_len, pt, len, buf, sizeof(buf), &olen);
		if (s == PSA_SUCCESS && olen == len + SIFA_LINK_TAG) {
			memcpy(ct, buf, len);
			memcpy(tag, &buf[len], SIFA_LINK_TAG);
			r = 0;
		}
	}
	k_mutex_unlock(&crypto_lock);
	memset(buf, 0, sizeof(buf));
	return r;
}

int sifa_aead_decrypt(const uint8_t key[SIFA_LINK_KEY_LEN], const uint8_t nonce[SIFA_LINK_NONCE_LEN],
		      const uint8_t *aad, size_t aad_len, const uint8_t *ct, size_t len,
		      const uint8_t tag[SIFA_LINK_TAG], uint8_t *pt)
{
	uint8_t in[SIFA_LINK_MAX_PLAIN + SIFA_LINK_TAG];
	uint8_t outb[SIFA_LINK_MAX_PLAIN];
	size_t olen = 0;
	psa_key_id_t id;
	int r = -1;
	if (len > SIFA_LINK_MAX_PLAIN) {
		return -1;
	}
	memcpy(in, ct, len);
	memcpy(&in[len], tag, SIFA_LINK_TAG);
	k_mutex_lock(&crypto_lock, K_FOREVER);
	if (ensure_init() == 0 && aes_key(key, &id) == 0) {
		psa_status_t s = psa_aead_decrypt(id, CCM_ALG, nonce, SIFA_LINK_NONCE_LEN, aad,
						  aad_len, in, len + SIFA_LINK_TAG, outb,
						  sizeof(outb), &olen);
		if (s == PSA_SUCCESS && olen == len) {
			memcpy(pt, outb, len); /* plaintext only released after tag check */
			r = 0;
		}
	}
	k_mutex_unlock(&crypto_lock);
	memset(outb, 0, sizeof(outb));
	return r;
}

int sifa_ecdh_generate(sifa_ecdh_t *k, uint8_t pub[SIFA_PUB_LEN])
{
	int r = -1;
	k_mutex_lock(&crypto_lock, K_FOREVER);
	if (ensure_init() == 0) {
		psa_key_attributes_t a = PSA_KEY_ATTRIBUTES_INIT;
		psa_key_id_t id;
		psa_set_key_usage_flags(&a, PSA_KEY_USAGE_DERIVE);
		psa_set_key_lifetime(&a, PSA_KEY_LIFETIME_VOLATILE);
		psa_set_key_algorithm(&a, PSA_ALG_ECDH);
		psa_set_key_type(&a, PSA_KEY_TYPE_ECC_KEY_PAIR(PSA_ECC_FAMILY_SECP_R1));
		psa_set_key_bits(&a, 256);
		psa_status_t s = psa_generate_key(&a, &id);
		psa_reset_key_attributes(&a);
		if (s == PSA_SUCCESS) {
			size_t olen = 0;
			s = psa_export_public_key(id, pub, SIFA_PUB_LEN, &olen);
			if (s == PSA_SUCCESS && olen == SIFA_PUB_LEN) {
				k->handle = id;
				r = 0;
			} else {
				psa_destroy_key(id);
			}
		}
		if (r) {
			LOG_ERR("ecdh keygen %d", s);
		}
	}
	k_mutex_unlock(&crypto_lock);
	return r;
}

int sifa_ecdh_shared(sifa_ecdh_t *k, const uint8_t peer[SIFA_PUB_LEN], uint8_t secret[32])
{
	size_t olen = 0;
	k_mutex_lock(&crypto_lock, K_FOREVER);
	psa_status_t s = psa_raw_key_agreement(PSA_ALG_ECDH, k->handle, peer, SIFA_PUB_LEN, secret,
					       32, &olen);
	k_mutex_unlock(&crypto_lock);
	return (s == PSA_SUCCESS && olen == 32) ? 0 : -1;
}

void sifa_ecdh_destroy(sifa_ecdh_t *k)
{
	if (k->handle) {
		k_mutex_lock(&crypto_lock, K_FOREVER);
		psa_destroy_key(k->handle);
		k_mutex_unlock(&crypto_lock);
	}
	memset(k, 0, sizeof(*k));
}

int sifa_hkdf_sha256(const uint8_t *ikm, size_t ikm_len, const uint8_t *salt, size_t salt_len,
		     const uint8_t *info, size_t info_len, uint8_t *out, size_t out_len)
{
	psa_key_derivation_operation_t op = PSA_KEY_DERIVATION_OPERATION_INIT;
	psa_status_t s;
	k_mutex_lock(&crypto_lock, K_FOREVER);
	if (ensure_init() != 0) {
		k_mutex_unlock(&crypto_lock);
		return -1;
	}
	s = psa_key_derivation_setup(&op, PSA_ALG_HKDF(PSA_ALG_SHA_256));
	if (s == PSA_SUCCESS) {
		s = psa_key_derivation_input_bytes(&op, PSA_KEY_DERIVATION_INPUT_SALT, salt, salt_len);
	}
	if (s == PSA_SUCCESS) {
		s = psa_key_derivation_input_bytes(&op, PSA_KEY_DERIVATION_INPUT_SECRET, ikm, ikm_len);
	}
	if (s == PSA_SUCCESS) {
		s = psa_key_derivation_input_bytes(&op, PSA_KEY_DERIVATION_INPUT_INFO, info, info_len);
	}
	if (s == PSA_SUCCESS) {
		s = psa_key_derivation_output_bytes(&op, out, out_len);
	}
	psa_key_derivation_abort(&op);
	k_mutex_unlock(&crypto_lock);
	if (s != PSA_SUCCESS) {
		LOG_ERR("hkdf %d", s);
		return -1;
	}
	return 0;
}

int sifa_random(uint8_t *buf, size_t len)
{
	k_mutex_lock(&crypto_lock, K_FOREVER);
	int r = (ensure_init() == 0 && psa_generate_random(buf, len) == PSA_SUCCESS) ? 0 : -1;
	k_mutex_unlock(&crypto_lock);
	return r;
}
