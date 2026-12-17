"""Minimal reusable Agent client, no automatic ingestion of existing chat history."""
import json
from urllib.error import HTTPError
from urllib.request import Request, build_opener, ProxyHandler


class HubClient:
    def __init__(self, token, base_url="http://127.0.0.1:8787"):
        self.token, self.base_url = token, base_url.rstrip("/")
        self.opener = build_opener(ProxyHandler({}))

    def request(self, method, path, body=None, extra_headers=None):
        data = json.dumps(body, ensure_ascii=False).encode("utf-8") if body is not None else None
        headers = {"Authorization": "Bearer " + self.token, "Content-Type": "application/json"}
        headers.update(extra_headers or {})
        request = Request(self.base_url + path, data=data, method=method,
            headers=headers)
        try:
            with self.opener.open(request, timeout=15) as response:
                return response.status, json.load(response)
        except HTTPError as error:
            return error.code, json.load(error)

    def remember(self, scope, content, **metadata):
        status, response = self.request("POST", "/v1/memories", dict(scope=scope, content=content, **metadata))
        if status != 201:
            raise RuntimeError(response)
        return response

    def search(self, query="", scopes=None, limit=20):
        body = {"query": query, "limit": limit}
        if scopes is not None:
            body["scopes"] = scopes
        status, response = self.request("POST", "/v1/search", body)
        if status != 200:
            raise RuntimeError(response)
        return response["items"]
