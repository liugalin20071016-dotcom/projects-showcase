import os
import unittest
from pathlib import Path

from common.mdparse import body_without_header, parse_header, parse_turns, part_number
from common.redact import redact


HEADER = (
    '# 测试会话\n\n- 来源：Codex\n'
    '- 时间：2026-12-06 19:00:00 到 2026-12-06 19:05:00\n'
    '- 文件夹：D:\\Agent\n- 原始记录：记录.jsonl\n- 会话 ID：session-001\n\n'
)
BODY = (
    '## 我 · 2026-12-06 19:00:00\n\n提出问题\n\n'
    '## 收到 · 经中转线程 xyz · 2026-12-06 19:03:00\n\n    保留缩进\n'
)


class RedactTests(unittest.TestCase):
    def test_credential_types(self):
        examples = {
            '通用私钥块': '<REDACTED_PRIVATE_KEY>',
            'OpenSSH 私钥块': '<REDACTED_PRIVATE_KEY>',
            '加密私钥块': '<REDACTED_PRIVATE_KEY>',
            '缺结束行的私钥块': '-----BEGIN RSA PRIVATE KEY-----\nTEST-DATA',
            'sk': 'sk-fake-example-1234',
            'ghp': 'ghp_FakeDemoValue123',
            'github_pat': 'github_pat_fake_Demo_001',
            'Slack': 'xoxb-1234567890-fake-test',
            'AWS': '<REDACTED_TOKEN>',
            'Google': 'AIza' + 'FakeExample1234567890' * 2,
            'Bearer': 'Authorization: Bearer fake-Token.12345=',
            'JWT': 'eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJhIn0.fake_signature',
            '订阅链接参数': 'https://sub.invalid/get?subscription_token=test-123&format=md',
            '订阅路径': 'https://sub.invalid/sub/test-token-123456',
            'password': 'password: "fake pass 123"',
            '密码': '密码：`a1b2c3`',
            'passwd': 'passwd=abc321',
            'secret': '"secret": "fake test value 123"',
            'token': 'token = example-token123',
            'api_key': 'export API_KEY=some-example-123',
            'WireGuard PrivateKey': 'PrivateKey = dGVzdC1wc2s=',
            'WireGuard PresharedKey': 'PresharedKey=dGVzdC1wc2s=',
            '邻近 key 的高熵十六进制串': 'key 1019a4b7f880e165d03a6285993bcef4',
            '邻近 key 的高熵 base64': 'key value aZ71dT02waY2cfvI7jYaZGqN0yJ2HfQnMg==',
            '网址的用户名和密码': 'https://me:example123@host.invalid/path',
        }
        for protocol in ('ss', 'vless', 'trojan', 'hy2', 'hysteria2', 'anytls'):
            examples[protocol] = protocol + '://example-login@host.invalid:8443/path'
        for name, example in examples.items():
            with self.subTest(name=name):
                value, count = redact(example)
                self.assertEqual(count, 1, name)
                self.assertEqual(value.count('〔已隐藏〕'), 1, name)
                self.assertEqual(redact(value), (value, 0), name)

    def test_preserve_references_and_non_credentials(self):
        text = '\n'.join((
            'op://test/ghp_FakeDemoValue123/api_key',
            'password="op://my vault/item/sample field"',
            'Bearer op://vault/item/field',
            'https://sub.invalid/?token=op://vault/item/field',
            'key ' + 'a' * 40,
            '-----BEGIN PUBLIC KEY-----\nTEST\n-----END PUBLIC KEY-----',
            'Bearer shortword、密码是哪里配的、普通文本',
        ))
        self.assertEqual(redact(text), (text, 0))

    def test_count_and_already_hidden_values(self):
        text = 'token=〔已隐藏〕\nsecret="example 123"\nBearer example-token.12345'
        self.assertEqual(redact(text), ('token=〔已隐藏〕\nsecret="〔已隐藏〕"\nBearer 〔已隐藏〕', 2))

    def test_password_after_reference_and_chinese_punctuation(self):
        reference = 'op://Vault/Item/key'
        for separator in ('，', '。', '；', '、', '！', '？', '）', '】', '》', '　', ' ，'):
            for ending in ('', '！', '」'):
                with self.subTest(separator=separator, ending=ending):
                    original = f'{reference}{separator}密码是 xxx{ending}'
                    expected = f'{reference}{separator}密码是 〔已隐藏〕{ending}'
                    self.assertEqual(redact(original), (expected, 1))
                    self.assertEqual(redact(expected), (expected, 0))


class ParseTests(unittest.TestCase):
    def test_header_and_body(self):
        self.assertEqual(parse_header('\ufeff' + (HEADER + BODY).replace('\n', '\r\n')), {
            'title': '测试会话', 'source': 'Codex', 'start': '2026-12-06 19:00:00',
            'end': '2026-12-06 19:05:00', 'cwd': 'D:\\Agent', 'raw_path': '记录.jsonl',
            'session_id': 'session-001',
        })
        self.assertEqual(body_without_header(HEADER + BODY), BODY)
        self.assertEqual(body_without_header(HEADER), '')

    def test_missing_id(self):
        with self.assertRaises(ValueError):
            parse_header(HEADER.replace('session-001', '') + BODY)
        with self.assertRaises(ValueError):
            parse_header(BODY)

    def test_parts(self):
        self.assertEqual(part_number('2026-12-06 会话标题 (1) [test].md'), 0)
        self.assertEqual(part_number('2026-12-06 会话标题 [test] (1).md'), 1)
        self.assertEqual(part_number(Path('2026-12-06 会话标题 [test] (2).md')), 2)

    def test_turns_and_relay_role(self):
        self.assertEqual(parse_turns(HEADER + BODY), [
            {'seq': 1, 'role': '我', 'ts': '2026-12-06 19:00:00', 'text': '提出问题'},
            {'seq': 2, 'role': '收到 · 经中转线程 xyz', 'ts': '2026-12-06 19:03:00', 'text': '    保留缩进'},
        ])
        self.assertEqual(parse_turns(HEADER), [])

    @unittest.skipUnless(os.getenv('PROJHIST_TEST_CORPUS'), '未指定真实精简版目录')
    def test_real_corpus(self):
        root = Path(os.environ['PROJHIST_TEST_CORPUS'])
        files = [path for source in ('Claude', 'Codex', 'Antigravity')
                 for path in (root / source).rglob('*.md')]
        self.assertGreater(len(files), 0)
        failures = []
        sessions = set()
        parts = set()
        turns_total = 0
        replacements = 0
        for path in files:
            try:
                original = path.read_text(encoding='utf-8-sig')
                meta = parse_header(original)
                safe, count = redact(original)
                if redact(safe) != (safe, 0):
                    raise ValueError('脱敏结果不稳定')
                if parse_header(safe)['session_id'] != meta['session_id']:
                    raise ValueError('脱敏改变了会话标识')
                body_without_header(safe)
                turns_total += len(parse_turns(safe))
                sessions.add((meta['source'], meta['session_id']))
                parts.add(part_number(path.name))
                replacements += count
            except (OSError, ValueError) as exc:
                failures.append((path.name, type(exc).__name__))
        print(f'\n真实精简版：{len(files)} 份，{len(sessions)} 个会话，解析失败 {len(failures)} 份，'
              f'轮次 {turns_total}，脱敏替换 {replacements} 次，分段编号 {sorted(parts)}。')
        self.assertFalse(failures, failures)
        self.assertTrue({0, 1, 2} <= parts)
