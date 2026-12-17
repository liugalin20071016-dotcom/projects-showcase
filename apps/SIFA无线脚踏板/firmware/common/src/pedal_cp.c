#include "sifa/pedal_cp.h"

#include <string.h>

#include "sifa/cp_payload.h"
#include "sifa/util.h"

void sifa_pcp_init(sifa_pcp_t *p, sifa_config_t *cfg, const sifa_pcp_cb_t *cb)
{
	memset(p, 0, sizeof(*p));
	p->cfg = cfg;
	p->cb = *cb;
}

static size_t reply_u32(const sifa_cp_frame_t *req, uint8_t status, uint32_t v, uint8_t *out,
			size_t cap)
{
	uint8_t b[4];
	sifa_put_le32(b, v);
	return sifa_cp_reply(req, status, b, 4, out, cap);
}

static size_t do_set_config(sifa_pcp_t *p, const sifa_cp_frame_t *req, uint8_t *out, size_t cap)
{
	if (req->len < 4) {
		return sifa_cp_reply(req, SIFA_CP_E_PARAM, NULL, 0, out, cap);
	}
	uint32_t body_crc = sifa_crc32(req->payload, req->len);
	if (p->last_valid && p->last_txn == req->txn && p->last_crc == body_crc) {
		/* retransmission of a request we already executed: same answer, no write */
		return reply_u32(req, p->last_status, p->last_rev, out, cap);
	}
	uint32_t base = sifa_get_le32(req->payload);
	if (base != p->cfg->revision) {
		return reply_u32(req, SIFA_CP_E_CONFLICT, p->cfg->revision, out, cap);
	}
	sifa_config_t next;
	sifa_cfg_err_t e = sifa_config_decode(&req->payload[4], req->len - 4u, &next);
	if (e != SIFA_CFG_OK) {
		uint8_t b = (uint8_t)e;
		return sifa_cp_reply(req, SIFA_CP_E_PARAM, &b, 1, out, cap);
	}
	next.revision = p->cfg->revision + 1u;
	if (p->cb.save && p->cb.save(p->cb.ctx, &next) != 0) {
		return reply_u32(req, SIFA_CP_E_STORAGE, p->cfg->revision, out, cap);
	}
	*p->cfg = next;
	p->saves++;
	p->last_valid = true;
	p->last_txn = req->txn;
	p->last_crc = body_crc;
	p->last_status = SIFA_CP_OK;
	p->last_rev = next.revision;
	if (p->cb.applied) {
		p->cb.applied(p->cb.ctx);
	}
	return reply_u32(req, SIFA_CP_OK, next.revision, out, cap);
}

static bool confirm_ok(const sifa_cp_frame_t *req)
{
	return req->len >= 4 && sifa_get_le32(req->payload) == SIFA_CP_CONFIRM_MAGIC;
}

size_t sifa_pcp_handle(sifa_pcp_t *p, bool via_link, const uint8_t *in, size_t len, uint8_t *out,
		       size_t cap)
{
	static sifa_cp_frame_t req; /* single threaded */
	int d = sifa_cp_decode(in, len, &req);
	if (d != SIFA_CP_OK) {
		return sifa_cp_error_for_raw(in, len, (uint8_t)d, out, cap);
	}
	if (req.cmd & SIFA_CP_RESP) {
		return 0; /* a response is never a request */
	}
	uint8_t buf[SIFA_CFG_MAX_SIZE > SIFA_CP_HELLO_LEN ? SIFA_CFG_MAX_SIZE : SIFA_CP_HELLO_LEN];
	switch (req.cmd) {
	case SIFA_CP_HELLO:
		memset(buf, 0, SIFA_CP_HELLO_LEN);
		if (p->cb.hello) {
			p->cb.hello(p->cb.ctx, buf);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, buf, SIFA_CP_HELLO_LEN, out, cap);
	case SIFA_CP_GET_CONFIG: {
		size_t n = sifa_config_encode(p->cfg, buf, sizeof(buf));
		if (n == 0) {
			return sifa_cp_reply(&req, SIFA_CP_E_STORAGE, NULL, 0, out, cap);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, buf, (uint16_t)n, out, cap);
	}
	case SIFA_CP_SET_CONFIG:
		return do_set_config(p, &req, out, cap);
	case SIFA_CP_GET_STATUS: {
		uint8_t st[SIFA_PST_LEN];
		memset(st, 0, sizeof(st));
		if (p->cb.status) {
			p->cb.status(p->cb.ctx, st);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, st, sizeof(st), out, cap);
	}
	case SIFA_CP_GET_DIAG: {
		uint32_t c[SIFA_DIAG_MAX];
		uint8_t n = p->cb.diag ? p->cb.diag(p->cb.ctx, c, SIFA_DIAG_MAX) : 0;
		uint8_t b[1 + 4 * SIFA_DIAG_MAX];
		if (n > SIFA_DIAG_MAX) {
			n = SIFA_DIAG_MAX;
		}
		b[0] = n;
		for (uint8_t i = 0; i < n; i++) {
			sifa_put_le32(&b[1 + 4 * i], c[i]);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, b, (uint16_t)(1 + 4 * n), out, cap);
	}
	case SIFA_CP_RESET_CONFIG: {
		if (!confirm_ok(&req)) {
			return sifa_cp_reply(&req, SIFA_CP_E_CONFIRM, NULL, 0, out, cap);
		}
		sifa_config_t def;
		sifa_config_default(&def);
		def.revision = p->cfg->revision + 1u;
		if (p->cb.save && p->cb.save(p->cb.ctx, &def) != 0) {
			return reply_u32(&req, SIFA_CP_E_STORAGE, p->cfg->revision, out, cap);
		}
		*p->cfg = def;
		p->saves++;
		p->last_valid = false;
		if (p->cb.applied) {
			p->cb.applied(p->cb.ctx);
		}
		return reply_u32(&req, SIFA_CP_OK, def.revision, out, cap);
	}
	case SIFA_CP_RELEASE_ALL:
		if (p->cb.release_all) {
			p->cb.release_all(p->cb.ctx);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, NULL, 0, out, cap);
	case SIFA_CP_REBOOT:
		if (!confirm_ok(&req)) {
			return sifa_cp_reply(&req, SIFA_CP_E_CONFIRM, NULL, 0, out, cap);
		}
		if (p->cb.reboot) {
			p->cb.reboot(p->cb.ctx);
		}
		return sifa_cp_reply(&req, SIFA_CP_OK, NULL, 0, out, cap);
	case SIFA_CP_PAIR_START: {
		if (via_link || p->cb.pair_start == NULL) {
			/* pairing over the link it would replace makes no sense */
			return sifa_cp_reply(&req, SIFA_CP_E_UNSUPPORTED, NULL, 0, out, cap);
		}
		int r = p->cb.pair_start(p->cb.ctx);
		uint8_t w = SIFA_PAIR_WINDOW_S;
		return sifa_cp_reply(&req, r == 0 ? SIFA_CP_OK : SIFA_CP_E_BUSY, &w, 1, out, cap);
	}
	case SIFA_CP_UNPAIR: {
		if (!confirm_ok(&req)) {
			return sifa_cp_reply(&req, SIFA_CP_E_CONFIRM, NULL, 0, out, cap);
		}
		if (p->cb.unpair == NULL) {
			return sifa_cp_reply(&req, SIFA_CP_E_UNSUPPORTED, NULL, 0, out, cap);
		}
		int r = p->cb.unpair(p->cb.ctx);
		return sifa_cp_reply(&req, r == 0 ? SIFA_CP_OK : SIFA_CP_E_STORAGE, NULL, 0, out,
				     cap);
	}
	default:
		return sifa_cp_reply(&req, SIFA_CP_E_UNKNOWN_CMD, NULL, 0, out, cap);
	}
}
