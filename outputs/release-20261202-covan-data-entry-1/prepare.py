from pathlib import Path
import hashlib,json,shutil,tarfile
base=Path(__file__).resolve().parent
release='20261202-covan-data-entry-1';package=base/'package';package.mkdir(exist_ok=False)
shutil.copytree(base/'api',package/'api');shutil.copytree(base/'client/wwwroot',package/'web')
(package/'web/BUILD_RELEASE.txt').write_text(release+'\n')
shutil.copyfile(base/'source/src/Aurora.Migrations/Scripts/0077_freightops_document_import.sql',package/'data-entry.sql')
for name in ('api','web'):
 target='/app/' if name=='api' else '/usr/share/nginx/html/'
 (package/('Dockerfile.'+name)).write_text(f'FROM aurora-auth-{name}:20261202-tenant-tabs-1\nCOPY {name}/ {target}\n')
paths=['web/index.html','web/BUILD_RELEASE.txt','web/Aurora.Client.styles.css']
paths += [p.relative_to(package).as_posix() for p in (package/'web/_framework').glob('Aurora.Client*.wasm')]
paths += [p.relative_to(package).as_posix() for p in (package/'api').glob('Aurora.*.dll')]
(package/'expected.json').write_text(json.dumps({p:hashlib.sha256((package/p).read_bytes()).hexdigest() for p in paths},indent=2))
archive=base/(release+'.tar.gz')
with tarfile.open(archive,'w:gz',compresslevel=1) as tar:
 for path in package.iterdir():tar.add(path,arcname=path.name)
digest=hashlib.sha256(archive.read_bytes()).hexdigest();(base/(release+'.sha256')).write_text(digest+'\n')
print(f'Prepared {release}; {len(paths)} hashes; {archive.stat().st_size//1024//1024} MB; SHA256 {digest}')
