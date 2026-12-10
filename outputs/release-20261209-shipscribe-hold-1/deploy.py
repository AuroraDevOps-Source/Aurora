from pathlib import Path
import fcntl,hashlib,json,subprocess,tarfile,time,urllib.request

root=Path('/opt/aurora-auth');release='20261209-shipscribe-hold-1';source=root/'releases'/release
lock=(root/'dispatch-deploy.lock').open('w');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
def run(*args,**kwargs):return subprocess.run(args,check=True,**kwargs)
def inspect(name):return json.loads(subprocess.check_output(['docker','inspect',name]))[0]
def sql(q):return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()
def fetch(path):
    req=urllib.request.Request('https://user.aurorasoftware.com/'+path+'?verify='+release,headers={'User-Agent':'AuroraDeployVerification/1.0'})
    with urllib.request.urlopen(req,timeout=15) as response:
        assert response.status==200
        return response.read()
old={name:inspect('aurora-auth-'+name) for name in ('api','web')}
previous={'api':'20261204-waylanders-addresses-2','web':'20261204-waylanders-article-1'}
for name,tag in previous.items():assert old[name]['Config']['Image']==f'aurora-auth-{name}:{tag}','Release advanced: '+name
protected={n:inspect(n)['Id'] for n in ('aurora-auth-db','fo-staging-api','fo-staging-daemon','fo-staging-dashboard')}
archive=root/'releases'/(release+'.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest()==(root/'releases'/(release+'.sha256')).read_text().strip(),'Archive hash mismatch'
source.mkdir(exist_ok=False)
with tarfile.open(archive) as tar:
    for member in tar.getmembers():assert (source/member.name).resolve().is_relative_to(source.resolve()) and (member.isfile() or member.isdir())
    tar.extractall(source)
for name in old:run('docker','build','-q','-f',str(source/('Dockerfile.'+name)),'-t',f'aurora-auth-{name}:{release}',str(source))
print('API and web images built.',flush=True)
backup=root/'backups'/release;backup.mkdir(mode=0o700,exist_ok=False)
env=root/'.env';api_env=root/'private/api.env';original=env.read_bytes();settings=api_env.read_bytes();compose=(root/'compose.yml').read_bytes()
for path,name in ((env,'release.env'),(api_env,'api.env'),(root/'compose.yml','compose.yml')):
    target=backup/name;target.write_bytes(path.read_bytes());target.chmod(0o600)
for name,info in old.items():
    run('docker','tag',info['Image'],f'aurora-auth-{name}:rollback-{release}')
    assert inspect('aurora-auth-'+name)['Id']==info['Id'],'Concurrent deployment'
rollback=backup/'rollback-images.json'
rollback.write_text(json.dumps({'services':{name:{'image':f'aurora-auth-{name}:rollback-{release}'} for name in old}}));rollback.chmod(0o600)
dump=backup/'aurora-before-hold.dump'
with dump.open('wb') as output:run('docker','exec','aurora-auth-db','pg_dump','-U','postgres','-d','aurora','-Fc',stdout=output)
dump.chmod(0o600);assert dump.stat().st_size>1000,'Database backup is empty'
with dump.open('rb') as saved:run('docker','exec','-i','aurora-auth-db','pg_restore','--list',stdin=saved,stdout=subprocess.DEVNULL)
print('Database dump and configuration backups verified: '+str(backup),flush=True)
migration='Aurora.Migrations.Scripts.0080_order_routing_hold.sql'
before=sql('SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions')
assert migration not in before.splitlines(),'Hold migration already applied'
assert sql("SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND ((table_name='aurora_order' AND column_name='routing_hold') OR (table_name='aurora_order_routing' AND column_name='hold'))")=='0','Unexpected Hold schema'
assert sql("SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'")=='0','A document is converting; postpone API restart'
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
applied=False;restarted=False
try:
    sql("BEGIN; SET LOCAL lock_timeout='10s'; SET LOCAL statement_timeout='60s';\n"+(source/'0080_order_routing_hold.sql').read_text()+f"\nINSERT INTO schemaversions(scriptname,applied) VALUES('{migration}',now()); COMMIT;")
    applied=True
    assert sql(f"SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions WHERE scriptname<>'{migration}'")==before,'Unrelated migrations changed'
    assert sql("SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND is_nullable='NO' AND column_default='false' AND ((table_name='aurora_order' AND column_name='routing_hold') OR (table_name='aurora_order_routing' AND column_name='hold'))")=='2','Hold column defaults invalid'
    assert sql('SELECT (SELECT count(*) FROM aurora_order WHERE routing_hold)+(SELECT count(*) FROM aurora_order_routing WHERE hold)')=='0','Existing orders unexpectedly held'
    print('Migration 0080 applied and verified; existing orders remain unheld.',flush=True)
    env.write_text('\n'.join(line for line in original.decode().splitlines() if not line.startswith(('RELEASE_TAG=','WEB_RELEASE_TAG=')))+f'\nRELEASE_TAG={release}\nWEB_RELEASE_TAG={release}\n');env.chmod(0o600)
    restarted=True
    run(*command,'up','-d','--no-deps','api','web',cwd=root)
    for attempt in range(25):
        try:fetch('health/ready');assert fetch('BUILD_RELEASE.txt').decode().strip()==release;break
        except Exception:time.sleep(2)
    else:raise RuntimeError('Public readiness/release marker failed')
    assert api_env.read_bytes()==settings and (root/'compose.yml').read_bytes()==compose,'Runtime configuration changed'
    assert sorted(inspect('aurora-auth-api')['Config']['Env'])==sorted(old['api']['Config']['Env']),'API environment changed'
    assert set(inspect('aurora-auth-api')['HostConfig']['ExtraHosts'])==set(old['api']['HostConfig']['ExtraHosts']),'Nova/FreightOps host mappings changed'
    for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
    expected=json.loads((source/'expected.json').read_text())
    for path,digest in expected.items():
        name,relative=path.split('/',1);target=('/app/' if name=='api' else '/usr/share/nginx/html/')+relative
        assert subprocess.check_output(['docker','exec','aurora-auth-'+name,'sha256sum',target]).decode().split()[0]==digest,path
        if name=='web':assert hashlib.sha256(fetch(relative)).hexdigest()==digest,path+' public hash'
    print(f'DEPLOYED {release}; {len(expected)} artifact hashes, public readiness and marker passed; migration 0080 applied; database/FreightOps containers and runtime configuration preserved.',flush=True)
except Exception:
    if restarted:
        env.write_bytes(original);env.chmod(0o600)
        run(*command,'-f',str(rollback),'up','-d','--no-deps','api','web',cwd=root)
        print('ROLLED BACK API and web to their exact prior images.',flush=True)
    if applied:print('Additive Hold columns retained for compatibility; no business-data restore was attempted.',flush=True)
    raise
