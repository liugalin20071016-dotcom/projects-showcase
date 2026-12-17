"""对外发送精简版和摘要前统一隐藏凭据。"""

import math
import re
from collections import Counter


_MASK = '〔已隐藏〕'
_PRIVATE_KEY = re.compile(
    r'-----BEGIN (?:[A-Z0-9]+[ -])*PRIVATE KEY-----.*?'
    r'(?:-----END (?:[A-Z0-9]+[ -])*PRIVATE KEY-----|\Z)',
    re.IGNORECASE | re.DOTALL,
)

_NAMES = (
    r'(?<![A-Za-z0-9_])(?:password|passwd|pwd|passphrase|secret|token|'
    r'api[_-]?key|PrivateKey|PresharedKey|psk|[a-z][\w-]*[_-](?:key|token|secret))'
    r'(?![A-Za-z0-9_])|密码|口令|密钥'
)
_QUERY_NAMES = r'(?:token|sub_token|access_token|subscription_token|auth_token|key|secret|password)'
_CHINESE_PUNCTUATION = '，。；、！？（）【】《》「」『』：\u3000'
_VALUE = (
    r'''\\"[^\r\n]*?\\"|\\'[^\r\n]*?\\'|"[^"\r\n]*"|'[^'\r\n]*'|`[^`\r\n]*`|“[^”\r\n]*”|‘[^’\r\n]*’|'''
    rf'''[^\s,;{_CHINESE_PUNCTUATION}\[\](){{}}<>"'`\\]+'''
)
_QUOTES = ((r'\"', r'\"'), (r"\'", r"\'"), ('"', '"'), ("'", "'"),
           ('`', '`'), ('“', '”'), ('‘', '’'))
_HIGH_ENTROPY = re.compile(r'[A-Za-z0-9+/_-]{32,}={0,2}\Z', re.ASCII)
_CREDENTIALS = re.compile(
    rf'''(?P<reference>\bop://[^\s<>"'`{_CHINESE_PUNCTUATION}]+)
    | (?P<protocol>\b(?:ss|ssr|vless|vmess|trojan|hy2|hysteria2|anytls|tuic|wireguard)://[^\s<>"'`]+)
    | (?P<userinfo>\b[a-z][a-z0-9+.-]*://)[^:/?\#@\s<>"'`]+:[^/?\#@\s<>"'`]+@
    | (?P<query>[?&]{_QUERY_NAMES}=)(?P<query_value>[^&\#\s<>"'`]+)
    | (?P<subscription>\bhttps?://[^\s<>"'`?\#]+?/(?:sub|subscribe|subscription)/)
      (?P<subscription_value>[a-z0-9_%-]{{12,}})(?=[/?\#\s<>"'`)]|$)
    | (?P<bearer>\bBearer[\t ]+)(?P<bearer_value>[a-z0-9._~+/=-]{{12,}})
    | (?P<assigned>(?:{_NAMES})(?:\\?["'`])?[\t ]*(?P<separator>[:=：](?!//)|是|为)[\t ]*)
      (?P<assigned_value>{_VALUE})
    | (?P<nearby>\b(?:key|secret|token)\b[\t ]*(?:[:=：]|\bis\b|\bvalue\b)?[\t ]*[`"']?)
      (?P<nearby_value>[a-z0-9+/_-]{{32,}}={{0,2}})(?![a-z0-9+/_=-])
    | (?<![a-z0-9_])(?:sk-[a-z0-9_-]{{8,}}|ghp_[a-z0-9]{{8,}}|github_pat_[a-z0-9_]{{8,}}|
        xox[a-z0-9]-[a-z0-9_-]{{8,}}|AKIA[a-z0-9]{{16}}|AIza[a-z0-9_-]{{30,}}|
        eyJ[a-z0-9_-]{{4,}}\.[a-z0-9_-]{{4,}}\.[a-z0-9_-]{{3,}})(?![a-z0-9_-])
    ''',
    re.IGNORECASE | re.VERBOSE,
)


def _mask_value(value: str, *, prose: bool = False) -> str:
    opening = closing = ''
    for left, right in _QUOTES:
        if value.startswith(left) and value.endswith(right) and len(value) >= len(left) + len(right):
            opening, closing = left, right
            value = value[len(left):-len(right)]
            break
    if not value.strip() or value == _MASK or value.lower().startswith('op://'):
        return opening + value + closing
    if prose and not re.fullmatch(r'[\x21-\x7e]+', value):
        return opening + value + closing
    return opening + _MASK + closing


def _entropy(value: str) -> float:
    length = len(value)
    return -sum((count / length) * math.log2(count / length) for count in Counter(value).values())


def redact(text: str) -> tuple[str, int]:
    text, count = _PRIVATE_KEY.subn(_MASK, text)

    def replace(match: re.Match[str]) -> str:
        if match['reference']:
            return match[0]
        if match['userinfo']:
            return match['userinfo'] + _MASK + '@'
        if match['nearby']:
            value = match['nearby_value']
            if _HIGH_ENTROPY.fullmatch(value) and _entropy(value.rstrip('=')) >= 3.4:
                return match['nearby'] + _MASK
            return match[0]
        for group in ('query', 'subscription', 'bearer', 'assigned'):
            if match[group]:
                return match[group] + _mask_value(
                    match[group + '_value'], prose=match['separator'] in ('是', '为'),
                )
        return _MASK

    # 前一个凭据的替换可能让邻近规则在下一遍才匹配到，返回前处理到稳定。
    while True:
        changes = 0

        def counted_replace(match: re.Match[str]) -> str:
            nonlocal changes
            value = replace(match)
            changes += value != match[0]
            return value

        text = _CREDENTIALS.sub(counted_replace, text)
        count += changes
        if not changes:
            return text, count
