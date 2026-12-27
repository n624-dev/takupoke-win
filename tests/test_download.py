import http.client
import io
from pathlib import Path
import runpy
import ssl
import sys
import tempfile
import unittest
from unittest.mock import call, patch
import urllib.error

SCRIPTS = Path(__file__).resolve().parents[1] / 'scripts'
sys.path.insert(0, str(SCRIPTS))
from download import download


class Response(io.BytesIO):
    length = 0


def status(code):
    return urllib.error.HTTPError('fictional', code, 'error', {}, None)


@patch('download.time.sleep')
@patch('download.urllib.request.urlopen')
class DownloadTests(unittest.TestCase):
    def test_transient_errors_wait_and_restart_the_download(self, request, sleep):
        broken = Response(b'partial')
        broken.length = 1
        request.side_effect = [status(503), status(529), urllib.error.URLError(TimeoutError()), broken, Response(b'complete')]
        self.assertEqual(b'complete', download('fictional'))
        self.assertEqual([call(2), call(5), call(15), call(30)], sleep.call_args_list)

    def test_disconnects_and_rate_limits_stop_after_five_attempts(self, request, sleep):
        request.side_effect = [status(429), http.client.RemoteDisconnected(), urllib.error.URLError(ConnectionResetError()),
                               http.client.IncompleteRead(b''), TimeoutError()]
        with self.assertRaises(TimeoutError):
            download('fictional')
        self.assertEqual(5, request.call_count)
        self.assertEqual(4, sleep.call_count)

    def test_package_retry_replaces_the_partial_file(self, request, sleep):
        broken = Response(b'unfinished')
        broken.length = 4
        request.side_effect = [broken, Response(b'done')]
        with tempfile.TemporaryDirectory() as folder:
            destination = Path(folder) / 'fictional'
            download('fictional', destination)
            self.assertEqual(b'done', destination.read_bytes())
        sleep.assert_called_once_with(2)

    def test_permanent_failures_do_not_retry(self, request, sleep):
        for error in (status(404), status(403), urllib.error.URLError(ssl.SSLCertVerificationError()),
                      urllib.error.URLError(ConnectionRefusedError())):
            request.side_effect = error
            with self.assertRaises(type(error)):
                download('fictional')
        self.assertEqual(4, request.call_count)
        sleep.assert_not_called()

    def test_pinned_hash_mismatch_stops_before_compilation(self, request, sleep):
        request.return_value = Response(b'fictional')
        with patch.object(sys, 'argv', ['check-ios-parity.py']), patch('shutil.which', return_value='swiftc'), \
                patch('subprocess.run') as compiler, self.assertRaisesRegex(SystemExit, 'source hash mismatch'):
            runpy.run_path(str(SCRIPTS / 'check-ios-parity.py'))
        request.assert_called_once()
        compiler.assert_not_called()
        sleep.assert_not_called()


if __name__ == '__main__':
    unittest.main()
