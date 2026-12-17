"""Open a one-use owner login link without exposing a persistent bearer key."""
import argparse
import json
from pathlib import Path
import webbrowser

from .client import HubClient
from .local_auth import token_for


def login_url(root, base_url="http://127.0.0.1:8787"):
    client = HubClient(token_for(root, "owner"), base_url)
    status, result = client.request("POST", "/v1/ui/ticket", {})
    if status != 200:
        raise RuntimeError("Cannot sign in; verify Hub startup and local credentials")
    return base_url + "/manage#" + result["ticket"]


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", default=str(Path(__file__).resolve().parents[1]))
    parser.add_argument("--base-url", default="http://127.0.0.1:8787")
    parser.add_argument("--handoff", action="store_true", help="Internal UI handoff; do not log the transient login URL")
    args = parser.parse_args()
    url = login_url(args.root, args.base_url)
    if args.handoff:
        print(json.dumps({"url": url}))
    else:
        webbrowser.open(url)
        print("Opened local memory manager. The login link expires in 60 seconds.")


if __name__ == "__main__":
    main()
