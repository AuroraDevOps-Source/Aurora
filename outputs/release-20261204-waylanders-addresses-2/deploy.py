from pathlib import Path
import fcntl,hashlib,json,subprocess,tarfile,time,urllib.request

root=Path('/opt/aurora-auth');release='20261204-waylanders-addresses-2';source=root/'releases'/release
lock=(root/'dispatch-deploy.lock').open('w');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
def run(*args,**kwargs):return subprocess.run(args,check=True,**kwargs)
def inspect(name):return json.loads(subprocess.check_output(['docker','inspect',name]))[0]
old=inspect('aurora-auth-api')
assert old['Config']['Image']=='aurora-auth-api:20261204-waylanders-article-1','API advanced'
protected={n:inspect(n)['Id'] for n in ('aurora-auth-web','aurora-auth-db','fo-staging-api','fo-staging-daemon','fo-staging-dashboard')}
archive=root/'releases'/(release+'.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest()==(root/'releases'/(release+'.sha256')).read_text().strip()
source.mkdir(exist_ok=True)
with tarfile.open(archive) as tar:
    for member in tar.getmembers():assert (source/member.name).resolve().is_relative_to(source.resolve()) and (member.isfile() or member.isdir())
    tar.extractall(source)
run('docker','build','-q','-t','aurora-auth-api:'+release,str(source))
backup=root/'backups'/release;backup.mkdir(mode=0o700,exist_ok=True)
env=root/'.env';api_env=root/'private/api.env';original=env.read_bytes();settings=api_env.read_bytes();compose=(root/'compose.yml').read_bytes()
for path,name in ((env,'release.env'),(api_env,'api.env'),(root/'compose.yml','compose.yml')):
    target=backup/name
    if target.exists():assert target.read_bytes()==path.read_bytes(),'Existing backup differs from restored configuration'
    else:target.write_bytes(path.read_bytes())
    target.chmod(0o600)
run('docker','tag',old['Image'],'aurora-auth-api:rollback-'+release)
assert inspect('aurora-auth-api')['Id']==old['Id'],'Concurrent deployment'
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
active=subprocess.check_output(['docker','exec','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-c',"SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'"]).decode().strip()
assert active=='0','A document is converting; postpone the restart until it finishes'
try:
    env.write_text('\n'.join(x for x in original.decode().splitlines() if not x.startswith('RELEASE_TAG='))+'\nRELEASE_TAG='+release+'\n');env.chmod(0o600)
    run(*command,'up','-d','--no-deps','api',cwd=root)
    for attempt in range(25):
        try:
            request=urllib.request.Request('https://user.aurorasoftware.com/health/ready',headers={'User-Agent':'AuroraDeployVerification/1.0'})
            with urllib.request.urlopen(request,timeout=5) as response:assert response.status==200
            break
        except Exception:time.sleep(2)
    else:raise RuntimeError('Readiness failed')
    assert api_env.read_bytes()==settings and (root/'compose.yml').read_bytes()==compose
    assert sorted(inspect('aurora-auth-api')['Config']['Env'])==sorted(old['Config']['Env'])
    assert set(inspect('aurora-auth-api')['HostConfig']['ExtraHosts'])==set(old['HostConfig']['ExtraHosts'])
    for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
    expected=json.loads((source/'expected.json').read_text())
    for path,digest in expected.items():
        relative=path.split('/',1)[1]
        assert subprocess.check_output(['docker','exec','aurora-auth-api','sha256sum','/app/'+relative]).decode().split()[0]==digest,path
    print(f'DEPLOYED {release}; {len(expected)} API artifact hashes and readiness passed. Web and other services unchanged; no data changes.',flush=True)
except Exception:
    env.write_bytes(original);env.chmod(0o600);run(*command,'up','-d','--no-deps','api',cwd=root)
    print('ROLLED BACK API.',flush=True);raise
