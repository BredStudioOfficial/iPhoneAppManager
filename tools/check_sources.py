"""Fail closed on accidental user data or common credential formats in publishable Git files."""
import re
import subprocess
from pathlib import Path

root = Path(__file__).resolve().parents[1]
output = subprocess.check_output(['git', 'ls-files', '-z', '--cached', '--others', '--exclude-standard'], cwd=root)
paths = sorted(set(p.decode('utf-8') for p in output.split(b'\0') if p))
secrets = [re.compile(rb'gh[pousr]_[A-Za-z0-9_]{20,}'), re.compile(rb'github_pat_[A-Za-z0-9_]{20,}'),
           re.compile(rb'-----BEGIN (?:EC |RSA |OPENSSH )?PRIVATE KEY-----')]
blocked = {'.tools', 'research', 'RELEASE', 'DIST', 'test-results', 'accounts', 'updates', 'bin', 'obj'}
failures = []
for name in paths:
    path = root / name
    if not path.is_file():
        continue
    suffix = path.suffix.lower()
    if any(p in blocked for p in Path(name).parts) or suffix in {'.ipa', '.db', '.log', '.dpapi', '.pfx', '.p12', '.key'} or path.name.startswith('.env'):
        failures.append(name + ': forbidden data path')
        continue
    data = path.read_bytes()
    if len(data) > 10 * 1024 * 1024:
        failures.append(name + ': unexpected large source asset')
    if any(pattern.search(data) for pattern in secrets):
        failures.append(name + ': credential-like content (value hidden)')
if failures:
    raise SystemExit('\n'.join(failures))
print(f'Checked {len(paths)} publishable files: no forbidden data paths or recognized credentials.')
