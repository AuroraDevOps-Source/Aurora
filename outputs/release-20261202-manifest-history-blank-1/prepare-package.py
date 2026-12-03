from pathlib import Path
import hashlib,json,shutil,tarfile

base=Path(__file__).resolve().parent
release=base.name.removeprefix('release-')
package=base/'package';package.mkdir(exist_ok=False)
shutil.copytree(base/'api',package/'api')
(package/'Dockerfile').write_text('FROM aurora-auth-api:20261202-manifest-times-search-1\nCOPY api/ /app/\n')
paths=[p.relative_to(package).as_posix() for p in (package/'api').glob('Aurora.*.dll')]
(package/'expected.json').write_text(json.dumps({p:hashlib.sha256((package/p).read_bytes()).hexdigest() for p in paths},indent=2))
archive=base/(release+'.tar.gz')
with tarfile.open(archive,'w:gz',compresslevel=1) as tar:
    for path in package.iterdir():tar.add(path,arcname=path.name)
(base/(release+'.sha256')).write_text(hashlib.sha256(archive.read_bytes()).hexdigest()+'\n')
print(f'Prepared API-only release with {len(paths)} artifact checks.')
