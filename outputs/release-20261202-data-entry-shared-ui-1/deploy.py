from pathlib import Path
import subprocess, json, time, urllib.request, fcntl, hashlib, tarfile
root = Path('/opt/aurora-auth')
release = '20261202-data-entry-shared-ui-1'
source = root / 'releases' / release
lock = (root / 'dispatch-deploy.lock').open('w')
fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
def run(*args, **kwargs): return subprocess.run(args, check=True, **kwargs)
def inspect(name): return json.loads(subprocess.check_output(['docker', 'inspect', name]))[0]
old = inspect('aurora-auth-web')
assert old['Config']['Image'] == 'aurora-auth-web:20261202-covan-data-entry-1', 'Web advanced'
protected = {n: inspect(n)['Id'] for n in ['aurora-auth-api', 'aurora-auth-db', 'fo-staging-api', 'fo-staging-daemon', 'fo-staging-dashboard']}
archive = root / 'releases' / (release + '.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest() == (root / 'releases' / (release + '.sha256')).read_text().strip()
source.mkdir(exist_ok=False)
with tarfile.open(archive) as tar:
    for member in tar.getmembers():
        assert (source / member.name).resolve().is_relative_to(source.resolve()) and (member.isfile() or member.isdir())
    tar.extractall(source)
run('docker', 'build', '-q', '-t', 'aurora-auth-web:' + release, str(source))
backup = root / 'backups' / release
backup.mkdir(mode=0o700, exist_ok=False)
env = root / '.env'
original = env.read_bytes()
for path, name in [(env, 'release.env'), (root / 'compose.yml', 'compose.yml')]:
    target = backup / name
    target.write_bytes(path.read_bytes())
    target.chmod(0o600)
run('docker', 'tag', old['Image'], 'aurora-auth-web:rollback-' + release)
command = ['docker', 'compose', '--ansi', 'never', '-p', 'aurora-auth', '-f', str(root / 'compose.yml')]
assert inspect('aurora-auth-web')['Id'] == old['Id'], 'Concurrent deployment'
assert 'WEB_RELEASE_TAG' in (root / 'compose.yml').read_text()
def fetch(path):
    request = urllib.request.Request('https://user.aurorasoftware.com/' + path + '?verify=' + release, headers={'User-Agent': 'AuroraDeployVerification/1.0'})
    with urllib.request.urlopen(request, timeout=15) as response:
        assert response.status == 200
        return response.read()
try:
    env.write_text('\n'.join(x for x in original.decode().splitlines() if not x.startswith('WEB_RELEASE_TAG=')) + '\nWEB_RELEASE_TAG=' + release + '\n')
    env.chmod(0o600)
    run(*command, 'up', '-d', '--no-deps', 'web', cwd=root)
    expected = json.loads((source / 'expected.json').read_text())
    for attempt in range(15):
        try:
            assert fetch('BUILD_RELEASE.txt').decode().strip() == release
            break
        except Exception:
            if attempt == 14: raise
            time.sleep(2)
    for path, digest in expected.items():
        assert hashlib.sha256(fetch(path)).hexdigest() == digest, path
    fetch('health/ready')
    for name, identity in protected.items():
        assert inspect(name)['Id'] == identity, name + ' unexpectedly recreated'
    print('DEPLOYED ' + release + '; public client, styles, index, release marker and health verified; API and other services unchanged.', flush=True)
except Exception:
    env.write_bytes(original)
    env.chmod(0o600)
    run(*command, 'up', '-d', '--no-deps', 'web', cwd=root)
    print('ROLLED BACK web', flush=True)
    raise


