#include "sifa/cp.h"

#include <string.h>

#include "sifa/util.h"

size_t sifa_cp_encode(const sifa_cp_frame_t *f, uint8_t *out, size_t cap)
{
	if (f->len > SIFA_CP_MAX_PAYLOAD) {
		return 0;
	}
	size_t total = SIFA_CP_HDR + f->len + 2;
	if (cap < total) {
		return 0;
	}
	out[0] = SIFA_CP_MAGIC;
	out[1] = SIFA_CP_VERSION;
	out[2] = f->cmd;
	out[3] = f->target;
	sifa_put_le16(&out[4], f->txn);
	out[6] = f->status;
	sifa_put_le16(&out[7], f->len);
	memcpy(&out[SIFA_CP_HDR], f->payload, f->len);
	sifa_put_le16(&out[SIFA_CP_HDR + f->len], sifa_crc16(out, SIFA_CP_HDR + f->len));
	return total;
}

int sifa_cp_decode(const uint8_t *in, size_t len, sifa_cp_frame_t *f)
{
	if (len < SIFA_CP_HDR + 2 || in[0] != SIFA_CP_MAGIC) {
		return SIFA_CP_E_FRAME;
	}
	if (in[1] != SIFA_CP_VERSION) {
		return SIFA_CP_E_VERSION;
	}
	uint16_t n = sifa_get_le16(&in[7]);
	if (n > SIFA_CP_MAX_PAYLOAD) {
		return SIFA_CP_E_TOO_LARGE;
	}
	if (len != (size_t)SIFA_CP_HDR + n + 2) {
		return SIFA_CP_E_FRAME;
	}
	if (sifa_get_le16(&in[SIFA_CP_HDR + n]) != sifa_crc16(in, SIFA_CP_HDR + n)) {
		return SIFA_CP_E_FRAME;
	}
	f->cmd = in[2];
	f->target = in[3];
	f->txn = sifa_get_le16(&in[4]);
	f->status = in[6];
	f->len = n;
	memcpy(f->payload, &in[SIFA_CP_HDR], n);
	return SIFA_CP_OK;
}

size_t sifa_cp_reply(const sifa_cp_frame_t *req, uint8_t status, const uint8_t *payload,
		     uint16_t n, uint8_t *out, size_t cap)
{
	static sifa_cp_frame_t r; /* CP handling is single threaded on every platform */
	if (n > SIFA_CP_MAX_PAYLOAD) {
		return 0;
	}
	r.cmd = (uint8_t)(req->cmd | SIFA_CP_RESP);
	r.target = req->target;
	r.txn = req->txn;
	r.status = status;
	r.len = n;
	if (n) {
		memcpy(r.payload, payload, n);
	}
	return sifa_cp_encode(&r, out, cap);
}

size_t sifa_cp_error_for_raw(const uint8_t *in, size_t len, uint8_t status, uint8_t *out,
			     size_t cap)
{
	if (len < SIFA_CP_HDR || in[0] != SIFA_CP_MAGIC) {
		return 0;
	}
	sifa_cp_frame_t req;
	req.cmd = (uint8_t)(in[2] & ~SIFA_CP_RESP);
	req.target = in[3];
	req.txn = sifa_get_le16(&in[4]);
	return sifa_cp_reply(&req, status, NULL, 0, out, cap);
}

size_t sifa_chunk_make(const uint8_t *frame, size_t frame_len, size_t chunk_cap, unsigned idx,
		       uint8_t *chunk)
{
	if (chunk_cap < 3) {
		return 0;
	}
	size_t per = chunk_cap - 2;
	size_t off = (size_t)idx * per;
	if (off >= frame_len || idx > SIFA_CHUNK_IDX) {
		return 0;
	}
	size_t n = frame_len - off;
	if (n > per) {
		n = per;
	}
	uint8_t flags = (uint8_t)(idx & SIFA_CHUNK_IDX);
	if (idx == 0) {
		flags |= SIFA_CHUNK_FIRST;
	}
	if (off + n >= frame_len) {
		flags |= SIFA_CHUNK_LAST;
	}
	chunk[0] = flags;
	chunk[1] = (uint8_t)n;
	memcpy(&chunk[2], &frame[off], n);
	return n + 2;
}

void sifa_reasm_reset(sifa_reasm_t *r)
{
	r->len = 0;
	r->next_idx = 0;
	r->active = false;
}

sifa_reasm_result_t sifa_reasm_push(sifa_reasm_t *r, const uint8_t *chunk, size_t len)
{
	if (len < 2 || chunk[1] > len - 2) {
		sifa_reasm_reset(r);
		return SIFA_REASM_ERROR;
	}
	uint8_t flags = chunk[0];
	uint8_t idx = flags & SIFA_CHUNK_IDX;
	size_t n = chunk[1];
	if (flags & SIFA_CHUNK_FIRST) {
		if (idx != 0) {
			sifa_reasm_reset(r);
			return SIFA_REASM_ERROR;
		}
		r->len = 0;
		r->next_idx = 0;
		r->active = true;
	} else if (!r->active) {
		return SIFA_REASM_ERROR;
	} else if (r->next_idx > 0 && idx == r->next_idx - 1) {
		return SIFA_REASM_DUP;
	} else if (idx != r->next_idx) {
		sifa_reasm_reset(r);
		return SIFA_REASM_ERROR;
	}
	if (r->len + n > sizeof(r->buf)) {
		sifa_reasm_reset(r);
		return SIFA_REASM_ERROR;
	}
	memcpy(&r->buf[r->len], &chunk[2], n);
	r->len += n;
	r->next_idx = (uint8_t)(idx + 1);
	if (flags & SIFA_CHUNK_LAST) {
		r->active = false;
		return SIFA_REASM_DONE;
	}
	return SIFA_REASM_MORE;
}
