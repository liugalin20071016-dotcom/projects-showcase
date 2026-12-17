#include "sifa/rx_link.h"

#include <string.h>

#include "sifa/util.h"

void sifa_rx_init(sifa_rx_link_t *rx, const sifa_rx_cb_t *cb, sifa_composer_t *comp)
{
	memset(rx, 0, sizeof(*rx));
	rx->cb = *cb;
	rx->comp = comp;
	sifa_reasm_reset(&rx->up_reasm);
}

void sifa_rx_set_pairing(sifa_rx_link_t *rx, const uint8_t key[16], uint32_t pedal_id,
			 uint32_t persisted_floor)
{
	memcpy(rx->key, key, SIFA_LINK_KEY_LEN);
	rx->pedal_id = pedal_id;
	rx->paired = true;
	sifa_replay_init(&rx->rp, persisted_floor);
	rx->dl_seq = 0;
	rx->dl_inflight = false;
	rx->seen = false;
	memset(&rx->pedal, 0, sizeof(rx->pedal));
}

void sifa_rx_clear_pairing(sifa_rx_link_t *rx)
{
	memset(rx->key, 0, sizeof(rx->key));
	rx->paired = false;
	rx->dl_active = false;
	rx->dl_inflight = false;
	sifa_composer_release_all(rx->comp);
	rx->held_nonempty = false;
}

static void release_everything(sifa_rx_link_t *rx)
{
	sifa_composer_release_all(rx->comp);
	rx->held_nonempty = false;
}

static void on_new_session(sifa_rx_link_t *rx, uint32_t session)
{
	/* a new pedal session means the pedal restarted or resynced: start clean and never
	 * replay anything we might have buffered for the old session */
	release_everything(rx);
	rx->dl_seq = 0;
	rx->dl_inflight = false;
	rx->ctrl_inflight = false;
	rx->dl_idx = 0; /* restart the current downlink frame from its first chunk */
	sifa_reasm_reset(&rx->up_reasm);
	if (rx->cb.persist_floor) {
		rx->cb.persist_floor(rx->cb.ctx, session);
	}
}

static void handle_dl_ack(sifa_rx_link_t *rx, uint32_t acked)
{
	if (!rx->dl_inflight || acked < rx->dl_inflight_seq) {
		return;
	}
	rx->dl_inflight = false;
	if (rx->ctrl_inflight) {
		rx->ctrl_inflight = false;
		return;
	}
	rx->dl_idx++;
	if ((size_t)rx->dl_idx * SIFA_RX_CHUNK_DATA >= rx->dl_len) {
		rx->dl_active = false;
	}
}

void sifa_rx_on_frame(sifa_rx_link_t *rx, uint32_t now, const uint8_t *frame, size_t len)
{
	sifa_link_msg_t m;
	if (!rx->paired || sifa_link_peek(frame, len, &m) != SIFA_LINK_OK) {
		return;
	}
	if (m.dev_id != rx->pedal_id || sifa_link_type_plain(m.type)) {
		rx->st.foreign++;
		return;
	}
	if (sifa_link_open(rx->key, SIFA_DIR_UP, frame, len, &m) != SIFA_LINK_OK) {
		rx->st.auth_fail++;
		return;
	}
	sifa_replay_verdict_t v = sifa_replay_check(&rx->rp, m.session, m.seq);
	switch (v) {
	case SIFA_RP_DUPLICATE:
		rx->st.dup++;
		return;
	case SIFA_RP_STALE:
		rx->st.stale++;
		return;
	case SIFA_RP_NEED_RESYNC:
		/* ack payload already carries RESYNC while there is no live session */
		return;
	case SIFA_RP_ACCEPT_NEW:
		sifa_replay_commit(&rx->rp, m.session, m.seq);
		on_new_session(rx, m.session);
		break;
	case SIFA_RP_ACCEPT:
		sifa_replay_commit(&rx->rp, m.session, m.seq);
		break;
	}
	rx->st.rx_ok++;
	rx->seen = true;
	rx->last_rx_at = now;

	switch (m.type) {
	case SIFA_MSG_TAP:
		if (m.len == 4) {
			rx->st.taps++;
			if (!sifa_composer_tap(rx->comp, now, m.payload[0], m.payload[1],
					       sifa_get_le16(&m.payload[2]))) {
				rx->st.tap_overflow++;
			}
		}
		break;
	case SIFA_MSG_STATE:
		if (m.len == 1 + SIFA_HID_KEY_SLOTS) {
			sifa_kbd_report_t r;
			r.mods = m.payload[0];
			memcpy(r.keys, &m.payload[1], SIFA_HID_KEY_SLOTS);
			sifa_composer_set_state(rx->comp, now, &r);
			rx->held_nonempty = !sifa_report_is_empty(&r);
			rx->last_state_at = now;
		}
		break;
	case SIFA_MSG_RELEASE_ALL:
		release_everything(rx);
		break;
	case SIFA_MSG_POLL:
		if (m.len >= 16) {
			handle_dl_ack(rx, sifa_get_le32(&m.payload[0]));
			rx->pedal.valid = true;
			rx->pedal.at = now;
			rx->pedal.battery_mv = sifa_get_le16(&m.payload[4]);
			rx->pedal.battery_pct = m.payload[6];
			rx->pedal.flags = m.payload[7];
			rx->pedal.config_revision = sifa_get_le32(&m.payload[8]);
			rx->pedal.press_count = sifa_get_le32(&m.payload[12]);
		}
		break;
	case SIFA_MSG_CP_UP:
		if (m.len >= 6) {
			handle_dl_ack(rx, sifa_get_le32(&m.payload[0]));
			sifa_reasm_result_t r = sifa_reasm_push(&rx->up_reasm, &m.payload[4], m.len - 4);
			if (r == SIFA_REASM_DONE && rx->cb.cp_response) {
				rx->cb.cp_response(rx->cb.ctx, rx->up_reasm.buf, rx->up_reasm.len);
			}
		}
		break;
	default:
		break;
	}
}

static bool seal_down(sifa_rx_link_t *rx, uint8_t type, const uint8_t *p, uint8_t n)
{
	sifa_link_msg_t m;
	m.type = type;
	m.dev_id = rx->pedal_id;
	m.session = rx->rp.live_session;
	m.seq = ++rx->dl_seq;
	m.len = n;
	memcpy(m.payload, p, n);
	size_t len = sifa_link_seal(rx->key, SIFA_DIR_DOWN, &m, rx->dl_sealed, sizeof(rx->dl_sealed));
	if (len == 0) {
		return false;
	}
	rx->dl_sealed_len = (uint8_t)len;
	rx->dl_inflight = true;
	rx->dl_inflight_seq = m.seq;
	return true;
}

bool sifa_rx_ack_payload(sifa_rx_link_t *rx, uint32_t now, uint8_t *out, size_t *len)
{
	(void)now;
	if (!rx->paired) {
		return false;
	}
	if (!rx->rp.live) {
		/* authenticated notice: "sessions <= floor are rejected, start a new one".
		 * The nonce is unique per floor value and the plaintext is fixed per value. */
		sifa_link_msg_t m;
		m.type = SIFA_MSG_RESYNC;
		m.dev_id = rx->pedal_id;
		m.session = 0xFFFFFFFFu;
		m.seq = rx->rp.floor_session;
		m.len = 4;
		sifa_put_le32(m.payload, rx->rp.floor_session);
		size_t n = sifa_link_seal(rx->key, SIFA_DIR_RESYNC, &m, out, SIFA_LINK_MAX_FRAME);
		if (n == 0) {
			return false;
		}
		rx->st.resync_sent++;
		*len = n;
		return true;
	}
	if (!rx->dl_inflight) {
		if (rx->dl_active) {
			uint8_t chunk[SIFA_RX_CHUNK_DATA + 2];
			size_t n = sifa_chunk_make(rx->dl_frame, rx->dl_len, sizeof(chunk), rx->dl_idx,
						   chunk);
			if (n == 0) {
				rx->dl_active = false;
				return false;
			}
			if (!seal_down(rx, SIFA_MSG_CP_DOWN, chunk, (uint8_t)n)) {
				return false;
			}
		} else if (rx->want_config_window) {
			uint8_t f = SIFA_CTRL_CONFIG_WINDOW;
			if (!seal_down(rx, SIFA_MSG_CTRL, &f, 1)) {
				return false;
			}
			rx->want_config_window = false;
			rx->ctrl_inflight = true;
		} else {
			return false;
		}
	}
	/* (re)send the in-flight frame until the pedal reports its seq */
	memcpy(out, rx->dl_sealed, rx->dl_sealed_len);
	*len = rx->dl_sealed_len;
	return true;
}

bool sifa_rx_tick(sifa_rx_link_t *rx, uint32_t now, uint32_t *next)
{
	if (rx->held_nonempty) {
		uint32_t deadline = rx->last_state_at + SIFA_RX_HOLD_TIMEOUT_MS;
		if (sifa_time_reached(now, deadline)) {
			rx->st.hold_timeouts++;
			release_everything(rx);
			return false;
		}
		*next = deadline;
		return true;
	}
	return false;
}

bool sifa_rx_forward_cp(sifa_rx_link_t *rx, const uint8_t *frame, size_t len)
{
	if (!rx->paired || rx->dl_active || len > sizeof(rx->dl_frame)) {
		return false;
	}
	memcpy(rx->dl_frame, frame, len);
	rx->dl_len = len;
	rx->dl_idx = 0;
	rx->dl_active = true;
	sifa_reasm_reset(&rx->up_reasm);
	return true;
}

bool sifa_rx_forward_busy(const sifa_rx_link_t *rx)
{
	return rx->dl_active;
}

void sifa_rx_forward_cancel(sifa_rx_link_t *rx)
{
	rx->dl_active = false;
	/* an in-flight chunk keeps its seq; the pedal discards incomplete reassembly when
	 * the next request starts with a FIRST chunk */
}
