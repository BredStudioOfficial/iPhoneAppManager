"""Package source and its additive diff. Developer utility; not required by the EXE."""
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED
import difflib

root = Path(__file__).resolve().parents[1]
names = ['.gitignore', 'Directory.Build.props', 'global.json', 'iPhoneAppManager.slnx', 'VERSION', 'README.md', 'CHANGELOG.md', 'SECURITY.md', 'THIRD_PARTY_NOTICES.md',
         'build.ps1', 'build-installer.ps1', 'README_RU.txt', 'RESEARCH.md', 'ARCHITECTURE.md',
         'THIRD_PARTY_NOTICES.txt', 'TEST_REPORT.md', 'test-results/tests.trx']
files = [root / n for n in names]
for folder in ['src', 'tests', 'tools', 'docs', 'resources', 'installer', '.github']:
    files.extend(p for p in (root / folder).rglob('*')
                 if p.is_file() and not any(x.lower() in {'bin', 'obj', '__pycache__'}
                                           for x in p.relative_to(root).parts))
files = sorted(set(files))
diff = []
for path in files:
    name = path.relative_to(root).as_posix()
    diff.append(f'diff --git a/{name} b/{name}\nnew file mode 100644\n')
    try:
        value = path.read_text(encoding='utf-8-sig').splitlines(keepends=True)
    except UnicodeError:
        diff.append(f'Binary files /dev/null and b/{name} differ\n')
        continue
    diff.extend(difflib.unified_diff([], value, fromfile='/dev/null', tofile='b/' + name))
(root / 'CHANGES.patch').write_text(''.join(diff), encoding='utf-8')
with ZipFile(root / 'iPhoneAppManager_Source.zip', 'w', ZIP_DEFLATED) as archive:
    for path in files:
        archive.write(path, 'iPhoneAppManager_Source/' + path.relative_to(root).as_posix())
    archive.write(root / 'CHANGES.patch', 'iPhoneAppManager_Source/CHANGES.patch')
print(f'Source packaged: {len(files)} files')
