from pathlib import Path
import shutil, hashlib, json, tarfile

base = Path(__file__).resolve().parent
release = base.name.removeprefix('release-')
package = base / 'package'
package.mkdir(exist_ok=False)
shutil.copytree(base / 'client/wwwroot', package / 'web')
web = package / 'web'
(web / 'BUILD_RELEASE.txt').write_text(release + '\n')
(package / 'Dockerfile').write_text('FROM aurora-auth-web:20261202-covan-data-entry-1\nCOPY web/ /usr/share/nginx/html/\n')
paths = ['index.html', 'BUILD_RELEASE.txt', 'Aurora.Client.styles.css']
paths += [p.relative_to(web).as_posix() for p in (web / '_framework').glob('Aurora.Client*.wasm')]
assert len(paths) > 3
styles = (web / 'Aurora.Client.styles.css').read_text()
for name in ['DocumentImportInput', 'DocumentImportHistory', 'FreightOpsDocumentReview']:
    assert name + '.razor.rz.scp.css' in styles
assert 'FreightOpsDocumentImport.razor.rz.scp.css' not in styles
source = base / 'source/src/Aurora.Client'
assert not list(source.rglob('FreightOpsDocumentImport.*'))
page = (source / 'Pages/Navigation/DataEntry.razor').read_text(encoding='utf-8')
assert '<OrderDocumentImportDialog FreightOpsWorkspace=' in page
(package / 'expected.json').write_text(json.dumps({p: hashlib.sha256((web / p).read_bytes()).hexdigest() for p in paths}))
archive = base / (release + '.tar.gz')
with tarfile.open(archive, 'w:gz', compresslevel=1) as tar:
    for p in package.iterdir(): tar.add(p, arcname=p.name)
(base / (release + '.sha256')).write_text(hashlib.sha256(archive.read_bytes()).hexdigest())
template = Path('D:/Development/Aurora/artifacts/release-20261201-equipment-plan-rows-1/deploy.py').read_text()
template = template.replace('20261201-equipment-plan-rows-1', release).replace('20261201-equipment-type-delete-2', '20261202-covan-data-entry-1')
(base / 'deploy.py').write_text(template)
print('Prepared web release with ' + str(len(paths)) + ' public asset checks; standalone screen absent.')
