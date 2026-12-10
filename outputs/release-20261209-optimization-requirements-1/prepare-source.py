from pathlib import Path
import hashlib,json,shutil
base=Path(__file__).resolve().parent
root=base.parent.parent
source=base/'source'
source.mkdir(exist_ok=False)
excluded={'bin','obj','node_modules','App_Data','private','__pycache__'}
for name in ('src','tests'):
    shutil.copytree(root/name,source/name,ignore=lambda directory,names:[n for n in names if n in excluded])
for pattern in ('Directory.*','global.json','NuGet.Config','nuget.config','*.slnx'):
    for path in root.glob(pattern):
        if path.is_file():shutil.copy2(path,source/path.name)
files={p.relative_to(source).as_posix():hashlib.sha256(p.read_bytes()).hexdigest() for p in source.rglob('*') if p.is_file()}
(base/'source-hashes.json').write_text(json.dumps(files,indent=2))
print(f'Isolated source prepared: {len(files)} files; runtime data and build outputs excluded.')
