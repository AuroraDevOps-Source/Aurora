from pathlib import Path
import shutil
root=Path(__file__).resolve().parents[2]
release=root/'outputs/release-20261204-waylanders-addresses-2'
release.mkdir(exist_ok=False)
shutil.copytree(root/'outputs/release-20261204-waylanders-article-1/source',release/'source',ignore=shutil.ignore_patterns('bin','obj','.git'))
relative=Path('src/Aurora.Integrations.Nova/FirebirdRoutingSource.ImportAddresses.cs')
shutil.copyfile(root/relative,release/'source'/relative)
print('Prepared isolated source with the address comparison fix.')
