#!/usr/bin/env python3
"""Verify fictional fixtures against the pinned, unmodified iOS implementation."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

BASE = Path(__file__).resolve().parent.parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--ios-root', type=Path, help='A takupoke-ios clone that contains the pinned commits.')
parser.add_argument('--write', action='store_true', help='Regenerate fictional expectations explicitly.')
args = parser.parse_args()
REFERENCE = BASE / 'tests/reference'
manifest = json.loads((REFERENCE / 'ios-source.json').read_text())
fixture = BASE / 'tests/Takupoke.Core.Tests/fixtures/ios-parity.json'
compiler = shutil.which('swiftc')
if not compiler:
    raise SystemExit('Swift compiler is required to verify the original iOS rules.')


def source(reference, relative):
    if args.ios_root:
        # A clone also holds the older pinned commit, so read the commit and not the checked-out files.
        return subprocess.run(['git', '-C', str(args.ios_root), 'show', f"{reference['commit']}:{relative}"],
                              check=True, capture_output=True).stdout
    url = f"https://raw.githubusercontent.com/{manifest['repository']}/{reference['commit']}/{relative}"
    for wait in (2, 5, 15, 30, None):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                return response.read(2 * 1024 * 1024)
        except urllib.error.HTTPError as error:
            # Only a busy server is asked again. The pinned hash still decides whether the file is right.
            if error.code not in (429, 500, 502, 503, 504) or wait is None:
                raise
            time.sleep(wait)


def export(reference, task):
    """Compile one pinned set of iOS sources with its exporter and return the exported values."""
    task.mkdir()
    sources = []
    for relative, expected_hash in reference['files'].items():
        data = source(reference, relative)
        if hashlib.sha256(data).hexdigest() != expected_hash:
            raise SystemExit(f'Pinned iOS source hash mismatch: {relative}')
        target = task / Path(relative).name
        target.write_bytes(data)
        sources.append(str(target))
    sources += [str(REFERENCE / name) for name in reference['exporter']]
    options = ['-swift-version', '5', '-parse-as-library', '-module-cache-path', str(task / 'module-cache')]
    for module in ['ZIPFoundation'] + (['Crypto'] if sys.platform != 'darwin' else []):
        subprocess.run([compiler, *options, '-static', '-emit-library', '-emit-module', '-module-name', module,
                        str(REFERENCE / f'linux/{module}.swift'), '-emit-module-path', str(task / f'{module}.swiftmodule'),
                        '-o', str(task / f'lib{module}.a')], check=True)
        options += ['-I', str(task), '-L', str(task), f'-l{module}']
    subprocess.run([compiler, *options, *sources, '-o', str(task / 'export')], check=True)
    # The iOS rules follow the preferred language, so the exported wording is fixed to Japanese. A few of them take the first of an unordered set.
    subprocess.run([str(task / 'export'), str(task / 'actual.json')], check=True, env={**os.environ, 'LANG': 'ja_JP.UTF-8', 'SWIFT_DETERMINISTIC_HASHING': '1'})
    return json.loads((task / 'actual.json').read_text())


with tempfile.TemporaryDirectory(prefix='takupoke-ios-reference-', dir=os.environ.get('RUNNER_TEMP')) as temp:
    with ThreadPoolExecutor() as pool:
        parts = list(pool.map(lambda item: export(item, Path(temp) / item['name']), manifest['references']))
actual = {key: value for part in parts for key, value in part.items()}
if args.write:
    fixture.write_text(json.dumps(actual, ensure_ascii=False, indent=2, sort_keys=True) + '\n')
elif json.loads(fixture.read_text()) != actual:
    raise SystemExit('Fictional expectations differ from the pinned iOS implementation.')
print(f"Original iOS reference verified: {len(actual['schedule'])} schedule cases, {len(actual['changeRules'])} change rule sets, "
      f"{len(actual['pdf'])} PDF layouts, {len(actual['specialPdf'])} exam and return PDFs, plus text, search, classes and colors.")
print('Reference sources, executable and compiler cache removed; no Actions cache or artifact created.')
