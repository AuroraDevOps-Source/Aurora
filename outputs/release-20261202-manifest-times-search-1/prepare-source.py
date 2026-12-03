from pathlib import Path
import shutil, difflib

root=Path('D:/Development/Aurora')
base=Path(__file__).resolve().parent
source=base/'source'
previous=root/'outputs/release-20261202-data-entry-shared-ui-1/source'
shutil.copytree(previous/'src',source/'src',ignore=shutil.ignore_patterns('bin','obj','.vs','node_modules'))
names=['Aurora.Api/Features/Routing/OrderWorkspaceEndpoints.cs','Aurora.Integrations.Nova/FirebirdRoutingSource.Manifests.cs','Aurora.Client/Pages/Manifests/NovaManifests.razor']
changes=[]
for name in names:
    old=source/'src'/name
    current=root/'src'/name
    changes.extend(difflib.unified_diff(old.read_text(encoding='utf-8').splitlines(True),current.read_text(encoding='utf-8').splitlines(True),fromfile='live/'+name,tofile=name))
    shutil.copyfile(current,old)
(base/'source-changes.diff').write_text(''.join(changes),encoding='utf-8')
print('Prepared isolated API/web source with three manifest files changed.')
