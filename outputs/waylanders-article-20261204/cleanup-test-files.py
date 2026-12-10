from pathlib import Path
import json,shutil,subprocess
task=Path('/opt/aurora-auth/private/waylanders-article-probe')
expected=Path('/opt/aurora-auth/private/waylanders-article-probe')
assert task.resolve()==expected and task.parent.resolve()==Path('/opt/aurora-auth/private') and not task.is_symlink()
container=json.loads(subprocess.check_output(['docker','inspect','aurora-auth-api']))[0]
assert container['Config']['Image']=='aurora-auth-api:20261204-waylanders-addresses-2'
assert all(not str(m['Source']).startswith(str(task)) for m in container['Mounts'])
subprocess.run(['docker','exec','aurora-auth-api','rm','--','/app/Validation.dll','/tmp/Atlas.pdf.review.json'],check=True)
assert task.is_dir() and (task/'Validation.dll').is_file() and (task/'Atlas.pdf.review.json').is_file()
shutil.rmtree(task)
assert not task.exists()
subprocess.run(['docker','exec','aurora-auth-api','sh','-c','test ! -e /app/Validation.dll && test ! -e /tmp/Atlas.pdf.review.json && test ! -e /tmp/waylanders-address-verification && test ! -e /tmp/Atlas.pdf && test ! -e /tmp/waylanders-srp-candidate.json'],check=True)
print('PASS Removed task test documents, review data, credential candidate and diagnostic binaries from production. Persistent application settings and release rollback backups retained.')
