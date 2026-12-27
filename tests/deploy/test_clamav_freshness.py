"""D467 (#376, D379): the ClamAV freshness marker script and its compose wiring. Runs the script with a fake freshclam
(no network, no ClamAV); YAML is parsed with Ruby's Psych like test_deploy_config.py."""
from datetime import datetime, timedelta, timezone
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / 'containers/clamav/swoovr-clamav.sh'
MARKER_DIR = '/var/lib/swoovr-freshness'


def load(path):
    if not shutil.which('ruby'):
        raise unittest.SkipTest('ruby is needed to parse YAML')
    # Psych 4+ refuses the aliases in compose.yaml from load_file; these are our own files, so the unsafe loader is fine.
    ruby = 'puts JSON.dump(YAML.respond_to?(:unsafe_load_file) ? YAML.unsafe_load_file(ARGV[0]) : YAML.load_file(ARGV[0]))'
    out = subprocess.run(['ruby', '-ryaml', '-rjson', '-e', ruby, str(path)],
                         check=True, capture_output=True, text=True).stdout
    return json.loads(out)


def read(path):
    return dict(line.split('=', 1) for line in path.read_text().splitlines())


class MarkerScriptChecks(unittest.TestCase):
    def run_check(self, exit_code, daily_header=b'ClamAV-VDB:29 Nov 2026 06-24 +0000:28190:355841:90:abc'):
        work = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, work)
        db, status = work / 'db', work / 'status'
        db.mkdir()
        if daily_header is not None:
            (db / 'daily.cld').write_bytes(daily_header.ljust(512, b' ') + b'\x00binary')
        fake = work / 'freshclam'
        fake.write_text(f'#!/bin/sh\nexit {exit_code}\n')
        fake.chmod(0o755)
        env = dict(os.environ, SWOOVR_CLAMAV_DB=str(db), SWOOVR_CLAMAV_STATUS=str(status), SWOOVR_FRESHCLAM=str(fake))
        result = subprocess.run(['sh', str(SCRIPT), 'check-once'], env=env, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stderr)
        return status

    def assert_recent(self, value):
        at = datetime.strptime(value, '%Y-%m-%dT%H:%M:%SZ').replace(tzinfo=timezone.utc)
        self.assertLess(abs(datetime.now(timezone.utc) - at), timedelta(minutes=2))

    def test_update_and_up_to_date_both_refresh_the_check_time(self):
        for code, result in ((0, 'ok'), (1, 'ok')):
            status = self.run_check(code)
            marker = read(status / '.swoovr-last-check')
            self.assert_recent(marker['checked_at'])
            self.assertEqual(marker['daily'], '28190')
            self.assertEqual(marker['daily_built'], '29 Nov 2026 06-24 +0000')  # D548
            self.assertEqual(marker['result'], result)
            self.assertFalse((status / '.swoovr-last-error').exists())
            self.assertEqual((status / '.swoovr-last-check').stat().st_mode & 0o777, 0o644)
            self.assertEqual(status.stat().st_mode & 0o777, 0o755)
            self.assertEqual([p.name for p in status.iterdir() if '.tmp.' in p.name], [])

    def test_failure_writes_only_the_error_marker(self):
        status = self.run_check(52)
        error = read(status / '.swoovr-last-error')
        self.assert_recent(error['failed_at'])
        self.assertEqual(error['exit_code'], '52')
        self.assertFalse((status / '.swoovr-last-check').exists())

    def test_missing_daily_database_leaves_the_version_empty(self):
        marker = read(self.run_check(1, daily_header=None) / '.swoovr-last-check')
        self.assertEqual(marker['daily'], '')
        self.assertEqual(marker['daily_built'], '')

    def test_script_hands_over_to_the_image_init_and_replaces_its_freshclam_daemon(self):
        text = SCRIPT.read_text()
        self.assertIn('export CLAMAV_NO_FRESHCLAMD=true', text)
        self.assertIn('exec /init', text)
        self.assertIn('86400 / checks', text)


class ComposeChecks(unittest.TestCase):
    def check(self, compose, script_source, api_volume_extra):
        services = load(ROOT / compose)['services']
        clamav, api = services['clamav'], services['api']
        self.assertEqual(clamav['entrypoint'], ['/bin/sh', '/opt/swoovr/swoovr-clamav.sh'])
        self.assertIn(f'{script_source}:/opt/swoovr/swoovr-clamav.sh:ro', clamav['volumes'])
        self.assertIn(f'clamav-freshness:{MARKER_DIR}', clamav['volumes'])
        self.assertIn('clamav-db:/var/lib/clamav', clamav['volumes'])
        self.assertEqual(clamav['environment']['FRESHCLAM_CHECKS'], '12')
        # The API reads the marker only: read-only, and never the signature database itself.
        self.assertIn(f'clamav-freshness:{MARKER_DIR}:ro', api['volumes'])
        self.assertFalse([v for v in api['volumes'] if v.startswith('clamav-db:')])
        for extra in api_volume_extra:
            self.assertIn(extra, api['volumes'])
        self.assertEqual(api['environment']['Attachments__Scanning__FreshnessMarkerPath'], f'{MARKER_DIR}/.swoovr-last-check')

    def test_uat(self):
        self.check('deploy/vultr-uat/compose.yaml', './clamav/swoovr-clamav.sh', ['./tls/trust:/etc/swoovr/tls:ro'])
        bundle = (ROOT / 'deploy/vultr-uat/bin/make-bundle.sh').read_text()
        self.assertIn('containers/clamav/swoovr-clamav.sh" "$bundle/clamav/swoovr-clamav.sh"', bundle)
        # PR 651 review: the installer copies clamav/ into the live directory (deploy and rollback), or the bind mount is empty.
        installer = (ROOT / 'deploy/vultr-uat/bin/swoovr').read_text()
        self.assertRegex(installer, r'for item in [a-z ]*\bclamav\b[a-z ]*; do rm -rf -- "\$\{LIVE:\?\}/\$item"')

    def test_local(self):
        # compose.local.yaml has plain scalars Ruby 2.6's Psych refuses (Docker accepts them), so read its blocks as text.
        text = (ROOT / 'compose.local.yaml').read_text()

        def block(name):
            lines = text.split(f'\n  {name}:\n', 1)[1].split('\n')
            body = []
            for line in lines:
                if line and not line.startswith('   ') and not line.startswith('  #'):
                    break
                body.append(line.strip())
            return body
        clamav, api = block('clamav'), block('api')
        self.assertIn('entrypoint: ["/bin/sh", "/opt/swoovr/swoovr-clamav.sh"]', clamav)
        self.assertIn('- ./containers/clamav/swoovr-clamav.sh:/opt/swoovr/swoovr-clamav.sh:ro', clamav)
        self.assertIn(f'- clamav-freshness:{MARKER_DIR}', clamav)
        self.assertIn(f'- clamav-freshness:{MARKER_DIR}:ro', api)
        self.assertIn('- api-data:/app/.local', api)
        self.assertFalse([v for v in api if v.startswith('- clamav-db:')])
        self.assertIn(f'Attachments__Scanning__FreshnessMarkerPath: {MARKER_DIR}/.swoovr-last-check', api)
        self.assertIn('  clamav-freshness: *volume', text.split('\nvolumes:\n', 1)[1])


if __name__ == '__main__':
    unittest.main()
