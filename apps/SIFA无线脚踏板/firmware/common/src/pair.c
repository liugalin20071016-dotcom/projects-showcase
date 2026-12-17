#include "sifa/pair.h"

#include <string.h>

#include "sifa/util.h"

static const uint8_t PAIR_SALT[] = "SIFA-PAIR-v1";

int sifa_pair_derive(const uint8_t secret[32], const uint8_t pedal_pub[SIFA_PUB_LEN],
		     const uint8_t rx_pub[SIFA_PUB_LEN], uint32_t pedal_id, uint32_t rx_id,
		     uint8_t key[SIFA_LINK_KEY_LEN])
{
	uint8_t info[2 * SIFA_PUB_LEN + 8];
	memcpy(info, pedal_pub, SIFA_PUB_LEN);
	memcpy(&info[SIFA_PUB_LEN], rx_pub, SIFA_PUB_LEN);
	sifa_put_le32(&info[2 * SIFA_PUB_LEN], pedal_id);
	sifa_put_le32(&info[2 * SIFA_PUB_LEN + 4], rx_id);
	return sifa_hkdf_sha256(secret, 32, PAIR_SALT, sizeof(PAIR_SALT) - 1, info, sizeof(info), key,
				SIFA_LINK_KEY_LEN);
}

/* channels 2400+n MHz chosen between the usual Wi-Fi channels 1/6/11 */
static const uint8_t CHANNELS[] = {24, 25, 49, 50, 75, 77, 79};

static bool addr_ok(const uint8_t a[4])
{
	/* avoid preamble-like (0x55/0xAA) and flat bytes; need some bit transitions */
	for (int i = 0; i < 4; i++) {
		if (a[i] == 0x00 || a[i] == 0xFF || a[i] == 0x55 || a[i] == 0xAA) {
			return false;
		}
	}
	static const uint8_t pair[4] = SIFA_PAIR_ADDR;
	return memcmp(a, pair, 4) != 0;
}

int sifa_pair_pick_radio(uint8_t *channel, uint8_t addr[4])
{
	uint8_t r[5];
	for (int tries = 0; tries < 32; tries++) {
		if (sifa_random(r, sizeof(r)) != 0) {
			return -1;
		}
		if (addr_ok(r)) {
			memcpy(addr, r, 4);
			*channel = CHANNELS[r[4] % sizeof(CHANNELS)];
			return 0;
		}
	}
	return -1;
}

/* ---- pedal -------------------------------------------------------------------- */

int sifa_pp_start(sifa_pp_t *p, uint32_t pedal_id, uint32_t now)
{
	if (p->state == SIFA_PP_REQ || p->state == SIFA_PP_CONFIRM) {
		sifa_ecdh_destroy(&p->ecdh);
	}
	memset(p, 0, sizeof(*p));
	p->pedal_id = pedal_id;
	if (sifa_ecdh_generate(&p->ecdh, p->pub) != 0) {
		p->state = SIFA_PP_FAILED;
		return -1;
	}
	p->state = SIFA_PP_REQ;
	p->deadline = now + SIFA_PAIR_WINDOW_MS;
	return 0;
}

void sifa_pp_cancel(sifa_pp_t *p)
{
	if (p->state == SIFA_PP_REQ) {
		sifa_ecdh_destroy(&p->ecdh);
	}
	memset(p->res.key, 0, sizeof(p->res.key));
	p->state = SIFA_PP_IDLE;
}

static void pp_fail(sifa_pp_t *p)
{
	sifa_pp_cancel(p);
	p->state = SIFA_PP_FAILED;
}

bool sifa_pp_next_frame(sifa_pp_t *p, uint32_t now, uint8_t *out, size_t *len)
{
	if (p->state != SIFA_PP_REQ && p->state != SIFA_PP_CONFIRM) {
		return false;
	}
	if (sifa_time_reached(now, p->deadline)) {
		pp_fail(p);
		return false;
	}
	sifa_link_msg_t m;
	m.dev_id = p->pedal_id;
	m.session = 0;
	m.seq = ++p->seq;
	size_t n;
	if (p->state == SIFA_PP_REQ) {
		m.type = SIFA_MSG_PAIR_REQ;
		m.len = SIFA_PUB_LEN;
		memcpy(m.payload, p->pub, SIFA_PUB_LEN);
		n = sifa_link_seal(NULL, SIFA_DIR_UP, &m, out, SIFA_LINK_MAX_FRAME);
	} else {
		m.type = SIFA_MSG_PAIR_CONFIRM;
		m.len = 8;
		sifa_put_le32(&m.payload[0], p->res.rx_id);
		sifa_put_le32(&m.payload[4], p->pedal_id);
		n = sifa_link_seal(p->res.key, SIFA_DIR_UP, &m, out, SIFA_LINK_MAX_FRAME);
	}
	if (n == 0) {
		return false;
	}
	*len = n;
	return true;
}

void sifa_pp_tx_done(sifa_pp_t *p, uint32_t now, bool acked, const uint8_t *ack, size_t ack_len)
{
	(void)now;
	if (!acked || ack == NULL || ack_len == 0) {
		return;
	}
	sifa_link_msg_t m;
	if (sifa_link_peek(ack, ack_len, &m) != SIFA_LINK_OK || m.dev_id != p->pedal_id ||
	    m.session != 0) {
		return;
	}
	if (p->state == SIFA_PP_REQ && m.type == SIFA_MSG_PAIR_RESP) {
		if (sifa_link_open(NULL, SIFA_DIR_DOWN, ack, ack_len, &m) != SIFA_LINK_OK ||
		    m.len != SIFA_PAIR_RESP_LEN) {
			return;
		}
		const uint8_t *rx_pub = m.payload;
		uint32_t rx_id = sifa_get_le32(&m.payload[SIFA_PUB_LEN]);
		uint8_t ch = m.payload[SIFA_PUB_LEN + 4];
		if (ch > 100) {
			return;
		}
		uint8_t secret[32];
		if (sifa_ecdh_shared(&p->ecdh, rx_pub, secret) != 0) {
			return; /* invalid point: keep asking, a real receiver will answer */
		}
		int r = sifa_pair_derive(secret, p->pub, rx_pub, p->pedal_id, rx_id, p->res.key);
		memset(secret, 0, sizeof(secret));
		if (r != 0) {
			pp_fail(p);
			return;
		}
		sifa_ecdh_destroy(&p->ecdh);
		p->res.pedal_id = p->pedal_id;
		p->res.rx_id = rx_id;
		p->res.channel = ch;
		memcpy(p->res.addr, &m.payload[SIFA_PUB_LEN + 5], 4);
		p->state = SIFA_PP_CONFIRM;
		return;
	}
	if (p->state == SIFA_PP_CONFIRM && m.type == SIFA_MSG_PAIR_DONE) {
		if (sifa_link_open(p->res.key, SIFA_DIR_DOWN, ack, ack_len, &m) != SIFA_LINK_OK ||
		    m.len != 4 || sifa_get_le32(m.payload) != p->res.rx_id) {
			return;
		}
		p->state = SIFA_PP_DONE;
	}
}

/* ---- receiver ----------------------------------------------------------------- */

int sifa_rp_start(sifa_rp_t *r, uint32_t rx_id, uint32_t now)
{
	sifa_rp_cancel(r);
	memset(r, 0, sizeof(*r));
	r->res.rx_id = rx_id;
	if (sifa_pair_pick_radio(&r->res.channel, r->res.addr) != 0) {
		r->state = SIFA_RP_CLOSED;
		return -1;
	}
	r->state = SIFA_RP_LISTEN;
	r->deadline = now + SIFA_PAIR_WINDOW_MS;
	return 0;
}

void sifa_rp_cancel(sifa_rp_t *r)
{
	if (r->state == SIFA_RP_RESPONDED || r->state == SIFA_RP_COMMITTED ||
	    r->state == SIFA_RP_LISTEN) {
		memset(r->res.key, 0, sizeof(r->res.key));
	}
	r->ack_len = 0;
	r->state = SIFA_RP_IDLE;
}

static bool rp_respond(sifa_rp_t *r, const sifa_link_msg_t *req)
{
	uint8_t secret[32];
	sifa_ecdh_t k;
	memset(&k, 0, sizeof(k));
	if (sifa_ecdh_generate(&k, r->pub) != 0) {
		return false;
	}
	int e = sifa_ecdh_shared(&k, req->payload, secret);
	sifa_ecdh_destroy(&k);
	if (e != 0) {
		r->rejected++;
		return false;
	}
	e = sifa_pair_derive(secret, req->payload, r->pub, req->dev_id, r->res.rx_id, r->res.key);
	memset(secret, 0, sizeof(secret));
	if (e != 0) {
		return false;
	}
	memcpy(r->peer, req->payload, SIFA_PUB_LEN);
	r->res.pedal_id = req->dev_id;

	sifa_link_msg_t m;
	m.type = SIFA_MSG_PAIR_RESP;
	m.dev_id = req->dev_id;
	m.session = 0;
	m.seq = 0;
	m.len = SIFA_PAIR_RESP_LEN;
	memcpy(m.payload, r->pub, SIFA_PUB_LEN);
	sifa_put_le32(&m.payload[SIFA_PUB_LEN], r->res.rx_id);
	m.payload[SIFA_PUB_LEN + 4] = r->res.channel;
	memcpy(&m.payload[SIFA_PUB_LEN + 5], r->res.addr, 4);
	r->ack_len = sifa_link_seal(NULL, SIFA_DIR_DOWN, &m, r->ack, sizeof(r->ack));
	if (r->ack_len == 0) {
		return false;
	}
	r->state = SIFA_RP_RESPONDED;
	return true;
}

bool sifa_rp_on_frame(sifa_rp_t *r, uint32_t now, const uint8_t *frame, size_t len)
{
	if (r->state != SIFA_RP_LISTEN && r->state != SIFA_RP_RESPONDED) {
		return false;
	}
	sifa_link_msg_t m;
	if (sifa_link_peek(frame, len, &m) != SIFA_LINK_OK || m.session != 0) {
		return false;
	}
	if (m.type == SIFA_MSG_PAIR_REQ) {
		if (sifa_link_open(NULL, SIFA_DIR_UP, frame, len, &m) != SIFA_LINK_OK ||
		    m.len != SIFA_PUB_LEN || m.payload[0] != 0x04) {
			r->rejected++;
			return false;
		}
		if (r->state == SIFA_RP_RESPONDED) {
			if (m.dev_id != r->res.pedal_id) {
				r->rejected++; /* first pedal wins inside one window */
				return false;
			}
			if (memcmp(m.payload, r->peer, SIFA_PUB_LEN) == 0) {
				return false; /* repeat: the queued PAIR_RESP answers it */
			}
			/* same pedal restarted pairing with a new key: answer again */
		}
		(void)rp_respond(r, &m);
		return false;
	}
	if (m.type == SIFA_MSG_PAIR_CONFIRM && r->state == SIFA_RP_RESPONDED &&
	    m.dev_id == r->res.pedal_id) {
		if (sifa_link_open(r->res.key, SIFA_DIR_UP, frame, len, &m) != SIFA_LINK_OK ||
		    m.len != 8 || sifa_get_le32(&m.payload[0]) != r->res.rx_id ||
		    sifa_get_le32(&m.payload[4]) != r->res.pedal_id) {
			r->rejected++;
			return false;
		}
		sifa_link_msg_t d;
		d.type = SIFA_MSG_PAIR_DONE;
		d.dev_id = r->res.pedal_id;
		d.session = 0;
		d.seq = 1;
		d.len = 4;
		sifa_put_le32(d.payload, r->res.rx_id);
		r->ack_len = sifa_link_seal(r->res.key, SIFA_DIR_DOWN, &d, r->ack, sizeof(r->ack));
		r->state = SIFA_RP_COMMITTED;
		r->committed = true;
		r->deadline = now + SIFA_PAIR_LINGER_MS;
		return true;
	}
	return false;
}

bool sifa_rp_ack_payload(const sifa_rp_t *r, uint8_t *out, size_t *len)
{
	if ((r->state != SIFA_RP_RESPONDED && r->state != SIFA_RP_COMMITTED) || r->ack_len == 0) {
		return false;
	}
	memcpy(out, r->ack, r->ack_len);
	*len = r->ack_len;
	return true;
}

bool sifa_rp_tick(sifa_rp_t *r, uint32_t now)
{
	if (r->state == SIFA_RP_IDLE || r->state == SIFA_RP_CLOSED) {
		return false;
	}
	if (sifa_time_reached(now, r->deadline)) {
		bool committed = r->committed;
		sifa_pairing_t keep = r->res;
		sifa_rp_cancel(r);
		r->state = SIFA_RP_CLOSED;
		if (committed) {
			r->res = keep; /* firmware already persisted it; keep for inspection */
			r->committed = true;
		}
		return false;
	}
	return true;
}
