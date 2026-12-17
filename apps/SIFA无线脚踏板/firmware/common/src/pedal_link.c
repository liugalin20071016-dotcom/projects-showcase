#include "sifa/pedal_link.h"

#include <string.h>

#include "sifa/util.h"

enum { INF_NONE = -1, INF_ACT = 0, INF_STATE = 1, INF_CP = 2, INF_POLL = 3 };

static uint32_t poll_interval(const sifa_pedal_link_t *pl, uint32_t now)
{
	if (pl->in_config && !sifa_time_reached(now, pl->config_until)) {
		return SIFA_PL_POLL_CONFIG_MS;
	}
	return pl->power_profile ? SIFA_PL_POLL_ECO_MS : SIFA_PL_POLL_GAME_MS;
}

void sifa_pl_init(sifa_pedal_link_t *pl, const sifa_pl_cb_t *cb, const uint8_t key[16],
		  uint32_t dev_id, uint32_t epoch, uint32_t now)
{
	memset(pl, 0, sizeof(*pl));
	pl->cb = *cb;
	memcpy(pl->key, key, SIFA_LINK_KEY_LEN);
	pl->dev_id = dev_id;
	pl->epoch = epoch;
	pl->session = epoch << 16;
	pl->inflight = INF_NONE;
	pl->poll_now = true; /* announce ourselves right after boot */
	pl->next_poll = now;
	sifa_reasm_reset(&pl->dl_reasm);
}

void sifa_pl_set_power_profile(sifa_pedal_link_t *pl, uint8_t profile)
{
	pl->power_profile = profile;
}

static void new_session_above(sifa_pedal_link_t *pl, uint32_t floor)
{
	uint32_t s = pl->session + 1;
	if (s <= floor) {
		s = floor + 1;
	}
	pl->session = s;
	pl->seq = 0;
	pl->dl_last_seq = 0;
	if ((s >> 16) >= pl->epoch) {
		/* never reuse (epoch, sub) after the next boot */
		pl->epoch = (s >> 16) + 1;
		if (pl->cb.persist_epoch) {
			pl->cb.persist_epoch(pl->cb.ctx, pl->epoch);
		}
	}
	/* everything sealed with the old session must be resealed */
	for (int i = 0; i < SIFA_PL_ACT_QUEUE; i++) {
		pl->act[i].sealed = false;
	}
	pl->cp_item.sealed = false;
	pl->st.resync++;
}

static bool seal(sifa_pedal_link_t *pl, sifa_pl_item_t *it)
{
	if (it->sealed && it->session == pl->session) {
		return true;
	}
	static sifa_link_msg_t msg; /* link is used from one thread only */
	sifa_link_msg_t *m = &msg;
	m->type = it->type;
	m->dev_id = pl->dev_id;
	m->session = pl->session;
	m->seq = ++pl->seq;
	m->len = it->plen;
	memcpy(m->payload, it->payload, it->plen);
	size_t n = sifa_link_seal(pl->key, SIFA_DIR_UP, m, it->frame, sizeof(it->frame));
	if (n == 0) {
		return false;
	}
	it->frame_len = (uint8_t)n;
	it->sealed = true;
	it->session = pl->session;
	return true;
}

static bool act_push(sifa_pedal_link_t *pl, uint8_t type, const uint8_t *p, uint8_t n,
		     uint32_t expire)
{
	if (pl->act_count >= SIFA_PL_ACT_QUEUE) {
		/* link is congested; queued taps are at most SIFA_PL_TAP_FRESH_MS old */
		pl->st.expired++;
		return false;
	}
	sifa_pl_item_t *it = &pl->act[(pl->act_head + pl->act_count) % SIFA_PL_ACT_QUEUE];
	memset(it, 0, sizeof(*it));
	it->id = ++pl->next_id;
	it->type = type;
	it->expire = expire;
	it->plen = n;
	memcpy(it->payload, p, n);
	pl->act_count++;
	return true;
}

void sifa_pl_tap(sifa_pedal_link_t *pl, uint32_t now, uint8_t mods, uint8_t usage, uint16_t pulse)
{
	uint8_t p[4] = {mods, usage, 0, 0};
	sifa_put_le16(&p[2], pulse);
	act_push(pl, SIFA_MSG_TAP, p, sizeof(p), now + SIFA_PL_TAP_FRESH_MS);
}

void sifa_pl_state(sifa_pedal_link_t *pl, uint32_t now, const sifa_kbd_report_t *held)
{
	pl->held = *held;
	pl->held_dirty = true;
	pl->next_heartbeat = now; /* send immediately */
}

void sifa_pl_release_all(sifa_pedal_link_t *pl, uint32_t now)
{
	pl->act_count = 0;
	pl->act_head = 0;
	sifa_report_clear(&pl->held);
	pl->held_dirty = false;
	act_push(pl, SIFA_MSG_RELEASE_ALL, NULL, 0, now + SIFA_PL_RELALL_FRESH_MS);
}

bool sifa_pl_send_cp(sifa_pedal_link_t *pl, const uint8_t *frame, size_t len)
{
	if (len > sizeof(pl->cp_up)) {
		return false;
	}
	memcpy(pl->cp_up, frame, len);
	pl->cp_up_len = len;
	pl->cp_up_idx = 0;
	pl->cp_up_active = true;
	pl->cp_item_valid = false;
	return true;
}

void sifa_pl_poll_soon(sifa_pedal_link_t *pl)
{
	pl->poll_now = true;
}

bool sifa_pl_in_config(const sifa_pedal_link_t *pl, uint32_t now)
{
	return pl->in_config && !sifa_time_reached(now, pl->config_until);
}

static void drop_expired(sifa_pedal_link_t *pl, uint32_t now)
{
	while (pl->act_count && sifa_time_reached(now, pl->act[pl->act_head].expire)) {
		pl->act_head = (uint8_t)((pl->act_head + 1) % SIFA_PL_ACT_QUEUE);
		pl->act_count--;
		pl->st.expired++;
	}
}

static bool state_due(const sifa_pedal_link_t *pl, uint32_t now)
{
	if (pl->held_dirty) {
		return true;
	}
	return !sifa_report_is_empty(&pl->held) && sifa_time_reached(now, pl->next_heartbeat);
}

static void fill_cp_item(sifa_pedal_link_t *pl)
{
	sifa_pl_item_t *it = &pl->cp_item;
	memset(it, 0, sizeof(*it));
	it->type = SIFA_MSG_CP_UP;
	sifa_put_le32(&it->payload[0], pl->dl_last_seq);
	size_t n = sifa_chunk_make(pl->cp_up, pl->cp_up_len, SIFA_PL_CHUNK_DATA + 2, pl->cp_up_idx,
				   &it->payload[4]);
	it->plen = (uint8_t)(4 + n);
	pl->cp_item_valid = n > 0;
	if (n == 0) {
		pl->cp_up_active = false;
	}
}

bool sifa_pl_next_frame(sifa_pedal_link_t *pl, uint32_t now, uint8_t *out, size_t *len)
{
	drop_expired(pl, now);
	sifa_pl_item_t *it = NULL;
	if (pl->act_count) {
		it = &pl->act[pl->act_head];
		pl->inflight = INF_ACT;
	} else if (state_due(pl, now)) {
		it = &pl->scratch;
		memset(it, 0, sizeof(*it));
		it->type = SIFA_MSG_STATE;
		it->payload[0] = pl->held.mods;
		memcpy(&it->payload[1], pl->held.keys, SIFA_HID_KEY_SLOTS);
		it->plen = 1 + SIFA_HID_KEY_SLOTS;
		pl->inflight = INF_STATE;
	} else if (pl->cp_up_active) {
		if (!pl->cp_item_valid) {
			fill_cp_item(pl);
		}
		if (pl->cp_item_valid) {
			it = &pl->cp_item;
			/* refresh the piggybacked downlink ack before every (re)send */
			if (sifa_get_le32(&it->payload[0]) != pl->dl_last_seq) {
				sifa_put_le32(&it->payload[0], pl->dl_last_seq);
				it->sealed = false;
			}
			pl->inflight = INF_CP;
		}
	}
	if (it == NULL && (pl->poll_now || sifa_time_reached(now, pl->next_poll))) {
		it = &pl->scratch;
		memset(it, 0, sizeof(*it));
		it->type = SIFA_MSG_POLL;
		sifa_poll_info_t info = {0xFFFF, 0xFF, 0, 0, 0};
		if (pl->cb.get_poll_info) {
			pl->cb.get_poll_info(pl->cb.ctx, &info);
		}
		uint8_t *p = it->payload;
		sifa_put_le32(&p[0], pl->dl_last_seq);
		sifa_put_le16(&p[4], info.battery_mv);
		p[6] = info.battery_pct;
		p[7] = info.flags;
		sifa_put_le32(&p[8], info.config_revision);
		sifa_put_le32(&p[12], info.press_count);
		it->plen = 16;
		pl->inflight = INF_POLL;
	}
	if (it == NULL) {
		pl->inflight = INF_NONE;
		return false;
	}
	if (!seal(pl, it)) {
		pl->inflight = INF_NONE;
		return false;
	}
	pl->inflight_id = it->id;
	pl->inflight_session = it->session;
	memcpy(out, it->frame, it->frame_len);
	*len = it->frame_len;
	return true;
}

static void requeue_after_resync(sifa_pedal_link_t *pl, int kind)
{
	/* the receiver rejected the frame: everything queued is resealed lazily */
	(void)kind;
	if (kind == INF_STATE) {
		pl->held_dirty = true;
	}
	if (kind == INF_POLL) {
		pl->poll_now = true;
	}
}

static void handle_ack(sifa_pedal_link_t *pl, uint32_t now, const uint8_t *ack, size_t ack_len,
		       uint32_t sent_session, int kind, bool *rejected)
{
	sifa_link_msg_t m;
	if (sifa_link_peek(ack, ack_len, &m) != SIFA_LINK_OK || m.dev_id != pl->dev_id) {
		return;
	}
	if (m.type == SIFA_MSG_RESYNC) {
		if (sifa_link_open(pl->key, SIFA_DIR_RESYNC, ack, ack_len, &m) != SIFA_LINK_OK ||
		    m.len != 4) {
			pl->st.dl_auth_fail++;
			return;
		}
		uint32_t floor = sifa_get_le32(m.payload);
		if (sent_session <= floor) {
			*rejected = true;
			new_session_above(pl, floor);
			requeue_after_resync(pl, kind);
		}
		return;
	}
	if (m.session != pl->session) {
		return; /* downlink for an older session of ours: ignore */
	}
	if (sifa_link_open(pl->key, SIFA_DIR_DOWN, ack, ack_len, &m) != SIFA_LINK_OK) {
		pl->st.dl_auth_fail++;
		return;
	}
	if (m.seq <= pl->dl_last_seq) {
		pl->st.dl_dup++;
		return;
	}
	pl->dl_last_seq = m.seq;
	pl->poll_now = true; /* acknowledge quickly via the next uplink */
	if (m.type == SIFA_MSG_CTRL && m.len >= 1) {
		if (m.payload[0] & SIFA_CTRL_CONFIG_WINDOW) {
			pl->in_config = true;
			pl->config_until = now + SIFA_PL_CONFIG_WINDOW_MS;
		}
	} else if (m.type == SIFA_MSG_CP_DOWN) {
		pl->in_config = true;
		pl->config_until = now + SIFA_PL_CONFIG_WINDOW_MS;
		sifa_reasm_result_t r = sifa_reasm_push(&pl->dl_reasm, m.payload, m.len);
		if (r == SIFA_REASM_DONE && pl->cb.cp_request) {
			pl->cb.cp_request(pl->cb.ctx, pl->dl_reasm.buf, pl->dl_reasm.len);
		}
	}
}

void sifa_pl_tx_done(sifa_pedal_link_t *pl, uint32_t now, bool acked, const uint8_t *ack,
		     size_t ack_len)
{
	int kind = pl->inflight;
	pl->inflight = INF_NONE;
	if (kind == INF_NONE) {
		return;
	}
	uint32_t sent_session = pl->inflight_session;
	if (!acked) {
		pl->st.tx_fail++;
		/* actions stay queued until they expire; polls retry at the next interval */
		if (kind == INF_POLL) {
			pl->poll_now = false;
			pl->next_poll = now + poll_interval(pl, now);
		}
		return;
	}
	pl->st.tx_ok++;
	if (kind == INF_POLL) {
		pl->poll_now = false; /* handle_ack may set it again to acknowledge downlink */
		pl->next_poll = now + poll_interval(pl, now);
	}
	bool rejected = false;
	if (ack && ack_len) {
		handle_ack(pl, now, ack, ack_len, sent_session, kind, &rejected);
	}
	if (rejected) {
		/* keep action/cp item queued; it is resealed with the new session */
		return;
	}
	switch (kind) {
	case INF_ACT:
		if (pl->act_count && pl->act[pl->act_head].id == pl->inflight_id) {
			pl->act_head = (uint8_t)((pl->act_head + 1) % SIFA_PL_ACT_QUEUE);
			pl->act_count--;
		}
		break;
	case INF_STATE:
		pl->held_dirty = false;
		pl->next_heartbeat = now + SIFA_PL_HEARTBEAT_MS;
		break;
	case INF_CP:
		pl->cp_up_idx++;
		pl->cp_item_valid = false;
		if ((size_t)pl->cp_up_idx * SIFA_PL_CHUNK_DATA >= pl->cp_up_len) {
			pl->cp_up_active = false;
		}
		break;
	default:
		break;
	}
}

uint32_t sifa_pl_next_deadline(const sifa_pedal_link_t *pl, uint32_t now)
{
	if (pl->act_count || pl->held_dirty || pl->cp_up_active || pl->poll_now) {
		return now;
	}
	uint32_t d = pl->next_poll;
	if (!sifa_report_is_empty(&pl->held) && (int32_t)(pl->next_heartbeat - d) < 0) {
		d = pl->next_heartbeat;
	}
	return d;
}
