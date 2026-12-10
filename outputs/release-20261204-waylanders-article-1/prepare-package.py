from pathlib import Path
import hashlib,json,shutil,tarfile

base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
package=base/'package';package.mkdir(exist_ok=False)
shutil.copytree(base/'api',package/'api')
shutil.copytree(base/'client/wwwroot',package/'web')
(package/'web/BUILD_RELEASE.txt').write_text(release+'\n')
previous={'api':'20261202-manifest-history-blank-1','web':'20261202-manifest-times-search-1'}
for name,tag in previous.items():
    target='/app/' if name=='api' else '/usr/share/nginx/html/'
    (package/('Dockerfile.'+name)).write_text(f'FROM aurora-auth-{name}:{tag}\nCOPY {name}/ {target}\n')
paths=['web/index.html','web/BUILD_RELEASE.txt','web/Aurora.Client.styles.css']
paths += [p.relative_to(package).as_posix() for p in (package/'web/_framework').glob('Aurora.Client*.wasm')]
paths += [p.relative_to(package).as_posix() for p in (package/'api').glob('Aurora.*.dll')]
(package/'expected.json').write_text(json.dumps({p:hashlib.sha256((package/p).read_bytes()).hexdigest() for p in paths},indent=2))
shutil.copyfile(base/'source/src/Aurora.Migrations/Scripts/0079_waylanders_article_accounts.sql',package/'0079_waylanders_article_accounts.sql')
archive=base/(release+'.tar.gz')
with tarfile.open(archive,'w:gz',compresslevel=1) as tar:
    for path in package.iterdir():tar.add(path,arcname=path.name)
digest=hashlib.sha256(archive.read_bytes()).hexdigest()
(base/(release+'.sha256')).write_text(digest+'\n')
print(f'Prepared {release}; {len(paths)} hashes; SHA256 {digest}')
