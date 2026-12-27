"""Bounded retries for CI downloads. Callers verify content after the transfer."""
import argparse
import http.client
from io import BytesIO
from pathlib import Path
import ssl
import time
import urllib.error
import urllib.request


def transient(error):
    if isinstance(error, urllib.error.HTTPError):
        error.close()
        return error.code == 429 or 500 <= error.code < 600
    if isinstance(error, urllib.error.URLError):
        error = error.reason
    return isinstance(error, (TimeoutError, ConnectionResetError, ConnectionAbortedError, BrokenPipeError,
                              http.client.IncompleteRead, ssl.SSLEOFError))


def download(url, destination=None, *, maximum=None, timeout=60):
    for wait in (2, 5, 15, 30, None):
        try:
            with urllib.request.urlopen(url, timeout=timeout) as response:
                with BytesIO() if destination is None else destination.open('wb') as output:
                    while chunk := response.read(128 * 1024):
                        if maximum is not None and output.tell() + len(chunk) > maximum:
                            raise ValueError('Download exceeds size limit')
                        output.write(chunk)
                    # A bounded HTTPResponse.read can silently return EOF on a broken connection.
                    if response.length:
                        raise http.client.IncompleteRead(b'', response.length)
                    return output.getvalue() if destination is None else None
        except (OSError, http.client.IncompleteRead) as error:
            if not transient(error) or wait is None:
                raise
            time.sleep(wait)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('url')
    parser.add_argument('destination', type=Path)
    download(**vars(parser.parse_args()), timeout=90)
