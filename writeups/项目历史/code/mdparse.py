"""解析三家聊天精简版共用的 Markdown 格式。"""

import re


_HEADER = re.compile(
    r"\A\ufeff?# (?P<title>[^\r\n]+)\r?\n\r?\n"
    r"- 来源：[ \t]*(?P<source>[^\r\n]*)\r?\n"
    r"- 时间：[ \t]*(?P<start>[^\r\n]+?) 到 (?P<end>[^\r\n]+)\r?\n"
    r"- 文件夹：[ \t]*(?P<cwd>[^\r\n]*)\r?\n"
    r"- 原始记录：[ \t]*(?P<raw_path>[^\r\n]*)\r?\n"
    r"- 会话 ID：[ \t]*(?P<session_id>[^\r\n]*)(?:\r?\n(?:\r?\n)?|\Z)"
)
_PART = re.compile(r"\s+\(([1-9][0-9]*)\)(?:\.md)?\Z", re.IGNORECASE)
_TURN = re.compile(
    r"^## (?P<role>[^\r\n]+) · "
    r"(?P<ts>[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}|时间未知)"
    r"[ \t]*\r?(?=\n|\Z)",
    re.MULTILINE,
)


def _match_header(text: str) -> re.Match[str]:
    match = _HEADER.match(text)
    if match is None or not match['session_id'].strip():
        raise ValueError('精简版开头缺失或没有会话 ID')
    return match


def parse_header(text: str) -> dict:
    return {key: value.strip() for key, value in _match_header(text).groupdict().items()}


def part_number(filename: str) -> int:
    match = _PART.search(str(filename))
    return int(match[1]) if match else 0


def parse_turns(text: str) -> list[dict]:
    header = _HEADER.match(text)
    headings = list(_TURN.finditer(text, header.end() if header else 0))
    turns = []
    for index, heading in enumerate(headings):
        end = headings[index + 1].start() if index + 1 < len(headings) else len(text)
        turns.append({
            'seq': index + 1,
            'role': heading['role'],
            'ts': heading['ts'],
            'text': text[heading.end():end].strip('\r\n'),
        })
    return turns


def body_without_header(text: str) -> str:
    return text[_match_header(text).end():]
