"""Regression coverage for the cloud OTA seekable reader (no network)."""
import sys
import unittest
from pathlib import Path
from unittest.mock import patch

import httpx

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'src/engine'))
from payload_dumper import HttpRangeFile


class Body(httpx.SyncByteStream):
    def __init__(self, data=None):
        self.data = data

    def __iter__(self):
        if self.data is None:
            raise AssertionError('unexpected body download')
        yield self.data


class RangeTests(unittest.TestCase):
    def reader(self, handler):
        client = httpx.Client(transport=httpx.MockTransport(handler))
        self.addCleanup(client.close)
        with patch('httpx.Client', return_value=client):
            return HttpRangeFile('https://example.test/ota.zip')

    def test_ignored_probe_rejected_without_download(self):
        with self.assertRaisesRegex(ValueError, 'HTTP 200'):
            self.reader(lambda req: httpx.Response(200, stream=Body()))

    def test_reject_invalid_offset_and_short_read(self):
        for headers, body in [({'Content-Range': 'bytes 0-1/20'}, None),
                              ({'Content-Range': 'bytes 2-3/20'}, b'x')]:
            responses = iter([httpx.Response(206, headers={'Content-Range': 'bytes 0-0/20'}, stream=Body()),
                              httpx.Response(206, headers=headers, stream=Body(body))])
            with self.subTest(headers=headers), self.reader(lambda req: next(responses)) as f:
                f.seek(2)
                with self.assertRaises(ValueError):
                    f.read(2)
                self.assertEqual(f.tell(), 2)

    def test_zip_tail_reused_on_backward_seek(self):
        data = bytes(range(256)) * 512
        calls = []

        def respond(req):
            start, end = map(int, req.headers['Range'][6:].split('-'))
            calls.append((start, end))
            return httpx.Response(206, headers={'Content-Range': f'bytes {start}-{end}/{len(data)}'},
                                  stream=Body(data[start:end + 1]))

        with self.reader(respond) as f:
            for distance in [22, 2000, 65000]:
                f.seek(-distance, 2)
                self.assertEqual(f.read(4), data[-distance:4-distance])
        self.assertEqual(calls, [(0, 0), (len(data)-65557, len(data)-1)])
