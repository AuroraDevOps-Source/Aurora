from pathlib import Path
import fcntl,hashlib,json,subprocess,tarfile,time,urllib.request

root=Path('/opt/aurora-auth');release='20261209-optimization-requirements-1';source=root/'releases'/release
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
for name in old:assert old[name]['Config']['Image']==f'aurora-auth-{name}:20261209-shipscribe-hold-1','Release advanced: '+name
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
dump=backup/'aurora-before-optimization-requirements.dump'
with dump.open('wb') as output:run('docker','exec','aurora-auth-db','pg_dump','-U','postgres','-d','aurora','-Fc',stdout=output)
dump.chmod(0o600);assert dump.stat().st_size>1000,'Database backup is empty'
with dump.open('rb') as saved:run('docker','exec','-i','aurora-auth-db','pg_restore','--list',stdin=saved,stdout=subprocess.DEVNULL)
print('Database dump and configuration backups verified: '+str(backup),flush=True)
files=['0081_customer_dock_hours.sql','0082_order_routing_hot.sql','0083_order_appointment_required.sql']
migrations=['Aurora.Migrations.Scripts.'+name for name in files]
before=sql('SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions')
assert 'Aurora.Migrations.Scripts.0080_order_routing_hold.sql' in before.splitlines(),'Hold prerequisite missing'
assert not set(migrations).intersection(before.splitlines()),'A requested migration is already applied'
columns="table_schema='public' AND ((table_name='aurora_order' AND column_name IN ('routing_hot','routing_appointment_required')) OR (table_name='aurora_order_routing' AND column_name IN ('hot','appointment_required')))"
assert sql('SELECT count(*) FROM information_schema.columns WHERE '+columns)=='0','Unexpected new routing columns'
assert sql("SELECT count(*) FROM pg_class WHERE oid=to_regclass('public.aurora_customer_dock_hours')")=='0','Unexpected dock hours table'
assert sql("SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'")=='0','A document is converting; postpone API restart'
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
applied=False;restarted=False
try:
    statements="BEGIN; SET LOCAL lock_timeout='10s'; SET LOCAL statement_timeout='60s';\n"
    for filename,migration in zip(files,migrations):
        statements+=(source/filename).read_text()+f"\nINSERT INTO schemaversions(scriptname,applied) VALUES('{migration}',now());\n"
    sql(statements+'COMMIT;');applied=True
    excluded=','.join("'"+name+"'" for name in migrations)
    assert sql(f'SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions WHERE scriptname NOT IN ({excluded})')==before,'Unrelated migrations changed'
    assert sql('SELECT count(*) FROM information_schema.columns WHERE '+columns+" AND is_nullable='NO' AND column_default='false'")=='4','Routing column defaults invalid'
    assert sql('SELECT (SELECT count(*) FROM aurora_order WHERE routing_hot OR routing_appointment_required)+(SELECT count(*) FROM aurora_order_routing WHERE hot OR appointment_required)')=='0','Existing orders unexpectedly flagged'
    assert sql("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='aurora_customer_dock_hours'::regclass")=='t','Dock hours RLS missing'
    assert sql("SELECT count(*) FROM pg_policies WHERE schemaname='public' AND tablename='aurora_customer_dock_hours' AND policyname='tenant_isolation'")=='1','Dock hours policy missing'
    assert sql("SELECT has_table_privilege('aurora_app','aurora_customer_dock_hours','SELECT,INSERT,UPDATE,DELETE')")=='t','Dock hours grants missing'
    assert sql('SELECT count(*) FROM aurora_customer_dock_hours')=='0','Unexpected dock hours rows'
    print('Migrations 0081, 0082 and 0083 applied and verified; existing orders retain default-false flags.',flush=True)
    env.write_text('\n'.join(line for line in original.decode().splitlines() if not line.startswith(('RELEASE_TAG=','WEB_RELEASE_TAG=')))+f'\nRELEASE_TAG={release}\nWEB_RELEASE_TAG={release}\n');env.chmod(0o600)
    restarted=True
    run(*command,'up','-d','--no-deps','api','web',cwd=root)
    for attempt in range(25):
        try:fetch('health/ready');assert fetch('BUILD_RELEASE.txt').decode().strip()==release;break
        except Exception:time.sleep(2)
    else:raise RuntimeError('Public readiness/release marker failed')
    assert api_env.read_bytes()==settings and (root/'compose.yml').read_bytes()==compose,'Runtime configuration changed'
    for name in old:
        current=inspect('aurora-auth-'+name)
        assert sorted(current['Config']['Env'])==sorted(old[name]['Config']['Env']),name+' environment changed'
        assert sorted(current['Mounts'],key=lambda m:m['Destination'])==sorted(old[name]['Mounts'],key=lambda m:m['Destination']),name+' persistent mounts changed'
        assert set(current['HostConfig']['ExtraHosts'] or [])==set(old[name]['HostConfig']['ExtraHosts'] or []),name+' host mappings changed'
    for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
    expected=json.loads((source/'expected.json').read_text())
    for path,digest in expected.items():
        name,relative=path.split('/',1);target=('/app/' if name=='api' else '/usr/share/nginx/html/')+relative
        assert subprocess.check_output(['docker','exec','aurora-auth-'+name,'sha256sum',target]).decode().split()[0]==digest,path
        if name=='web':assert hashlib.sha256(fetch(relative)).hexdigest()==digest,path+' public hash'
    evidence={'release':release,'archiveSha256':hashlib.sha256(archive.read_bytes()).hexdigest(),'migrations':migrations,'verifiedArtifactCount':len(expected),'backup':str(backup),'images':{name:inspect('aurora-auth-'+name)['Image'] for name in old},'protectedContainers':protected}
    (source/'deployment-evidence.json').write_text(json.dumps(evidence,indent=2))
    print('DEPLOYED '+json.dumps(evidence),flush=True)
except Exception:
    if restarted:
        env.write_bytes(original);env.chmod(0o600)
        run(*command,'-f',str(rollback),'up','-d','--no-deps','api','web',cwd=root)
        print('ROLLED BACK API and web to their exact prior images.',flush=True)
    if applied:print('Additive routing schema retained for compatibility; no business-data restore was attempted.',flush=True)
    raise
