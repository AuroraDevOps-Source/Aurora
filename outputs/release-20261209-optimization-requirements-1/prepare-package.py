from pathlib import Path
import hashlib,json,shutil,tarfile

base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
package=base/'package';package.mkdir(exist_ok=False)
shutil.copytree(base/'api',package/'api')
shutil.copytree(base/'client/wwwroot',package/'web')
assert not (package/'api/App_Data').exists(),'Runtime data must not be packaged'
(package/'web/BUILD_RELEASE.txt').write_text(release+'\n')
for name in ('api','web'):
    target='/app/' if name=='api' else '/usr/share/nginx/html/'
    (package/('Dockerfile.'+name)).write_text(f'FROM aurora-auth-{name}:20261209-shipscribe-hold-1\nCOPY {name}/ {target}\n')
paths=['web/index.html','web/BUILD_RELEASE.txt','web/Aurora.Client.styles.css','web/css/app.css']
paths += [p.relative_to(package).as_posix() for pattern in ('Aurora.Client*.wasm','Aurora.Contracts*.wasm') for p in (package/'web/_framework').glob(pattern)]
paths += [p.relative_to(package).as_posix() for p in (package/'api').glob('Aurora.*.dll')]
assert len(paths)>=13
(package/'expected.json').write_text(json.dumps({p:hashlib.sha256((package/p).read_bytes()).hexdigest() for p in paths},indent=2))
for migration in ('0081_customer_dock_hours.sql','0082_order_routing_hot.sql','0083_order_appointment_required.sql'):
    shutil.copyfile(base/'source/src/Aurora.Migrations/Scripts'/migration,package/migration)
archive=base/(release+'.tar.gz')
with tarfile.open(archive,'w:gz',compresslevel=1) as tar:
    for path in package.iterdir():tar.add(path,arcname=path.name)
digest=hashlib.sha256(archive.read_bytes()).hexdigest()
(base/(release+'.sha256')).write_text(digest+'\n')
print(f'Prepared {release}; {len(paths)} hashes; SHA256 {digest}')
