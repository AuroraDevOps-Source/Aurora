from pathlib import Path

root=Path('D:/Development/Aurora');base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
assert 'DEPLOYED '+release in (base/'deploy.log').read_text(encoding='utf-8-sig')
digest=(base/(release+'.sha256')).read_text().strip()
note=f'''

## 2026-12-02 - Blank previous manifest history status, release {release}

Removed the em-dash fallback from the Nova manifest history query's PreviousStatus field. The first history event has no prior status; the mixed-encoding source caused that placeholder to appear as garbled text in the From column. Missing previous statuses now return an empty string, while real status descriptions remain unchanged. The targeted byte replacement preserves unrelated source bytes.

Published API only from the previous live isolated source with this single query-literal change. Release build passed with existing dependency advisories; all seven API assembly hashes and readiness passed. Web, database and FreightOps containers and runtime configuration remained unchanged. No schema or business-data changes. The user is confirming the screens. Backup: /opt/aurora-auth/backups/{release}. Evidence: outputs/release-{release}. Archive SHA256: {digest}.
'''
with (root/'DEPLOYMENT-2026-09-13.md').open('ab') as target:target.write(note.encode('utf-8'))
(base/'verification.md').write_text(note,encoding='utf-8')
print('Recorded API publication.')
