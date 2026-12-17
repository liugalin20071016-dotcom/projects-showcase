"""Short-lived owner browser sessions. No bearer keys returned to the browser."""
import hashlib
from http.cookies import SimpleCookie
import secrets
import threading
import time

from .core import APIError


class BrowserSessions:
    def __init__(self):
        self.lock = threading.Lock()
        self.tickets, self.sessions = {}, {}

    @staticmethod
    def digest(value):
        return hashlib.sha256(value.encode()).hexdigest()

    def issue(self, principal):
        if not principal.get("owner"):
            raise APIError(403, "Owner access required")
        ticket = secrets.token_urlsafe(32)
        with self.lock:
            self.tickets = {k: v for k, v in self.tickets.items() if v["expires"] > time.time()}
            self.tickets[self.digest(ticket)] = {"principal": principal, "expires": time.time() + 60}
        return ticket

    def redeem(self, ticket):
        if not isinstance(ticket, str):
            raise APIError(400, "Invalid login ticket")
        with self.lock:
            entry = self.tickets.pop(self.digest(ticket), None)
            if not entry or entry["expires"] <= time.time():
                raise APIError(401, "Login link expired; reopen Manage.cmd")
            session = secrets.token_urlsafe(32)
            state = {"principal": entry["principal"], "expires": time.time() + 3600,
                     "csrf": secrets.token_urlsafe(24)}
            self.sessions = {k: v for k, v in self.sessions.items() if v["expires"] > time.time()}
            self.sessions[self.digest(session)] = state
        cookie = f"hub_session={session}; HttpOnly; SameSite=Strict; Path=/; Max-Age=3600"
        return state, cookie

    def state(self, cookie_header):
        cookie = SimpleCookie()
        try:
            cookie.load(cookie_header or "")
            value = cookie["hub_session"].value
        except (KeyError, ValueError):
            raise APIError(401, "Open Manage.cmd to sign in") from None
        with self.lock:
            state = self.sessions.get(self.digest(value))
            if not state or state["expires"] <= time.time():
                raise APIError(401, "Browser session expired; reopen Manage.cmd")
            return state

    def logout(self, cookie_header):
        cookie = SimpleCookie()
        cookie.load(cookie_header)
        with self.lock:
            self.sessions.pop(self.digest(cookie["hub_session"].value), None)
