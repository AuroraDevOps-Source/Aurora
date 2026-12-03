from pathlib import Path
import shutil

root=Path('D:/Development/Aurora');base=Path(__file__).resolve().parent
name='Aurora.Integrations.Nova/FirebirdRoutingSource.Dispatch.cs'
old="COALESCE(TRIM(prior.CTS_DESC),'—') AS PreviousStatus".encode('utf-8')
new=b"COALESCE(TRIM(prior.CTS_DESC),'') AS PreviousStatus"
current=root/'src'/name
before=current.read_bytes()
assert before.count(old)==1
current.write_bytes(before.replace(old,new))
previous=root/'outputs/release-20261202-manifest-times-search-1/source/src'
shutil.copytree(previous,base/'source/src',ignore=shutil.ignore_patterns('bin','obj','.vs','node_modules'))
path=base/'source/src'/name
before=path.read_bytes()
assert before.count(old)==1
after=before.replace(old,new)
assert after==current.read_bytes(),'Unexpected additional source changes'
path.write_bytes(after)
print('Prepared API-only release; one missing-history-status fallback changed.')
