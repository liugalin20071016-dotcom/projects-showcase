"""Windows user-bound credential storage; plaintext never enters config files."""
import ctypes
from ctypes import wintypes
import json
import os
from pathlib import Path
import secrets


class Blob(ctypes.Structure):
    _fields_ = [("size", wintypes.DWORD), ("data", ctypes.POINTER(ctypes.c_ubyte))]


def crypt(data, decrypt=False):
    if os.name != "nt":
        raise RuntimeError("Windows DPAPI credentials require the original Windows user")
    buffer = ctypes.create_string_buffer(data)
    incoming = Blob(len(data), ctypes.cast(buffer, ctypes.POINTER(ctypes.c_ubyte)))
    outgoing = Blob()
    library = ctypes.WinDLL("crypt32", use_last_error=True)
    function = library.CryptUnprotectData if decrypt else library.CryptProtectData
    function.argtypes = [ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p,
                         ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(Blob)]
    function.restype = wintypes.BOOL
    if not function(ctypes.byref(incoming), None, None, None, None, 1, ctypes.byref(outgoing)):
        raise RuntimeError("Windows credential protection failed")
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel.LocalFree.argtypes = [ctypes.c_void_p]
    kernel.LocalFree.restype = ctypes.c_void_p
    try:
        return ctypes.string_at(outgoing.data, outgoing.size)
    finally:
        kernel.LocalFree(outgoing.data)


def store_path(root):
    return Path(root) / ".secrets/credentials.dpapi"


def credentials(root):
    path = store_path(root)
    if not path.is_file():
        return {}
    return json.loads(crypt(path.read_bytes(), decrypt=True).decode("utf-8"))


def provision(root):
    root = Path(root).resolve()
    path = store_path(root)
    registry = json.loads((root / "config/hub.json").read_text(encoding="utf-8"))
    values = credentials(root)
    for agent in registry["agents"]:
        values.setdefault(agent["token_env"], secrets.token_urlsafe(48))
    path.parent.mkdir(exist_ok=True)
    encrypted = crypt(json.dumps(values).encode("utf-8"))
    temporary = path.with_suffix(".new")
    temporary.write_bytes(encrypted)
    temporary.replace(path)
    return {"protected": True, "principal_count": len(values), "provider": "Windows DPAPI CurrentUser"}


def inject(root):
    values = credentials(root)
    if values and "HUB_AUTH_MODE" not in os.environ:
        os.environ["HUB_AUTH_MODE"] = "env"
    if os.environ.get("HUB_AUTH_MODE") == "env":
        for key, value in values.items():
            os.environ.setdefault(key, value)
    return bool(values)


def token_for(root, agent_id="codex"):
    registry = json.loads((Path(root) / "config/hub.json").read_text(encoding="utf-8"))
    agent = next(a for a in registry["agents"] if a["id"] == agent_id)
    health_mode = os.environ.get("HUB_AUTH_MODE")
    values = credentials(root)
    if health_mode == "demo":
        return agent["demo_token"]
    token = os.environ.get(agent["token_env"]) or values.get(agent["token_env"])
    if token:
        return token
    # Demo remains available for isolated, synthetic tests with no credential store.
    if health_mode != "env":
        return agent["demo_token"]
    raise RuntimeError("No runtime credential for this identity")
