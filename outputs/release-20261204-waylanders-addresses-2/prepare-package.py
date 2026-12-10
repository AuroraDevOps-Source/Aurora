from pathlib import Path
import hashlib,json,shutil,tarfile
base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
package=base/'package';package.mkdir(exist_ok=False)
shutil.copytree(base/'api',package/'api')
(package/'Dockerfile').write_text('FROM aurora-auth-api:20261204-waylanders-article-1\nCOPY api/ /app/\n')
paths=sorted(p.relative_to(package).as_posix() for p in (package/'api').glob('Aurora.*.dll'))
(package/'expected.json').write_text(json.dumps({p:hashlib.sha256((package/p).read_bytes()).hexdigest() for p in paths},indent=2))
archive=base/(release+'.tar.gz')
with tarfile.open(archive,'w:gz',compresslevel=1) as tar:
    for path in package.iterdir():tar.add(path,arcname=path.name)
digest=hashlib.sha256(archive.read_bytes()).hexdigest()
(base/(release+'.sha256')).write_text(digest+'\n')
print(f'Prepared {release}; {len(paths)} assembly hashes; SHA256 {digest}')
