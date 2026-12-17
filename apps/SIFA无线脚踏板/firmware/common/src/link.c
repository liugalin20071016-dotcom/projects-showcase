#include "sifa/link.h"

#include <string.h>

#include "sifa/util.h"

void sifa_link_nonce(uint8_t nonce[SIFA_LINK_NONCE_LEN], uint32_t dev_id, uint32_t session,
		     uint32_t seq, uint8_t dir)
{
	sifa_put_le32(&nonce[0], dev_id);
	sifa_put_le32(&nonce[4], session);
	sifa_put_le32(&nonce[8], seq);
	nonce[12] = dir;
}

static void write_hdr(const sifa_link_msg_t *m, uint8_t *out)
{
	out[0] = SIFA_LINK_VERSION;
	out[1] = m->type;
	sifa_put_le32(&out[2], m->dev_id);
	sifa_put_le32(&out[6], m->session);
	sifa_put_le32(&out[10], m->seq);
	out[14] = m->len;
}

size_t sifa_link_seal(const uint8_t *key, uint8_t dir, const sifa_link_msg_t *m, uint8_t *out,
		      size_t cap)
{
	bool plain = sifa_link_type_plain(m->type);
	size_t max_plain = plain ? SIFA_LINK_MAX_FRAME - SIFA_LINK_HDR : SIFA_LINK_MAX_PLAIN;
	size_t total = SIFA_LINK_HDR + m->len + (plain ? 0 : SIFA_LINK_TAG);
	if (m->len > max_plain || cap < total || (!plain && key == NULL)) {
		return 0;
	}
	write_hdr(m, out);
	if (plain) {
		memcpy(&out[SIFA_LINK_HDR], m->payload, m->len);
		return total;
	}
	uint8_t nonce[SIFA_LINK_NONCE_LEN];
	sifa_link_nonce(nonce, m->dev_id, m->session, m->seq, dir);
	if (sifa_aead_encrypt(key, nonce, out, SIFA_LINK_HDR, m->payload, m->len,
			      &out[SIFA_LINK_HDR], &out[SIFA_LINK_HDR + m->len]) != 0) {
		return 0;
	}
	return total;
}

sifa_link_err_t sifa_link_peek(const uint8_t *in, size_t len, sifa_link_msg_t *h)
{
	if (len < SIFA_LINK_HDR) {
		return SIFA_LINK_ERR_SHORT;
	}
	if (in[0] != SIFA_LINK_VERSION) {
		return SIFA_LINK_ERR_VERSION;
	}
	h->type = in[1];
	h->dev_id = sifa_get_le32(&in[2]);
	h->session = sifa_get_le32(&in[6]);
	h->seq = sifa_get_le32(&in[10]);
	h->len = in[14];
	size_t need = SIFA_LINK_HDR + h->len + (sifa_link_type_plain(h->type) ? 0 : SIFA_LINK_TAG);
	if (need != len || h->len > SIFA_LINK_MAX_FRAME - SIFA_LINK_HDR) {
		return SIFA_LINK_ERR_LEN;
	}
	return SIFA_LINK_OK;
}

sifa_link_err_t sifa_link_open(const uint8_t *key, uint8_t dir, const uint8_t *in, size_t len,
			       sifa_link_msg_t *m)
{
	sifa_link_err_t e = sifa_link_peek(in, len, m);
	if (e != SIFA_LINK_OK) {
		return e;
	}
	if (sifa_link_type_plain(m->type)) {
		memcpy(m->payload, &in[SIFA_LINK_HDR], m->len);
		return SIFA_LINK_OK;
	}
	if (key == NULL) {
		return SIFA_LINK_ERR_AUTH;
	}
	uint8_t nonce[SIFA_LINK_NONCE_LEN];
	sifa_link_nonce(nonce, m->dev_id, m->session, m->seq, dir);
	if (sifa_aead_decrypt(key, nonce, in, SIFA_LINK_HDR, &in[SIFA_LINK_HDR], m->len,
			      &in[SIFA_LINK_HDR + m->len], m->payload) != 0) {
		memset(m->payload, 0, sizeof(m->payload));
		return SIFA_LINK_ERR_AUTH;
	}
	return SIFA_LINK_OK;
}

void sifa_replay_init(sifa_replay_t *r, uint32_t persisted_session)
{
	r->floor_session = persisted_session;
	r->live_session = 0;
	r->last_seq = 0;
	r->live = false;
}

sifa_replay_verdict_t sifa_replay_check(const sifa_replay_t *r, uint32_t session, uint32_t seq)
{
	if (r->live && session == r->live_session) {
		return seq > r->last_seq ? SIFA_RP_ACCEPT : SIFA_RP_DUPLICATE;
	}
	if (session > r->floor_session && (!r->live || session > r->live_session)) {
		return SIFA_RP_ACCEPT_NEW;
	}
	if (!r->live) {
		/* session <= floor: may be a replay of a message recorded before reboot */
		return SIFA_RP_NEED_RESYNC;
	}
	return SIFA_RP_STALE;
}

void sifa_replay_commit(sifa_replay_t *r, uint32_t session, uint32_t seq)
{
	if (!r->live || session != r->live_session) {
		r->live = true;
		r->live_session = session;
		if (session > r->floor_session) {
			r->floor_session = session;
		}
	}
	r->last_seq = seq;
}
