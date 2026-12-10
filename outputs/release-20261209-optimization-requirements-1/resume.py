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
prior_images={'api':'sha256:c2b15e4a75945f582980fa4ff6aae5f1cf5f502fabedd89be7ce006acfbbe456','web':'sha256:ed04c5bbe1906514bbf80240d73314591a2f87e0639db925d2f2265e568cf249'}
for name in old:assert old[name]['Image']==prior_images[name],'Prior release image changed: '+name
protected={'aurora-auth-db':'3ea88a1d1c8a119faa847613b30c7e2c0717b368a2c9a1dfbb5d5b9cb2f8e84f','fo-staging-api':'fd4b9b9f6f47cdf84662a09a5c4e202a27ae91117c9c4d1e62ac169c200255e9','fo-staging-daemon':'81b9d311704d0f4959b8461f5e040bc7cb51035fdcf7e749870ae4bd01dd3c49','fo-staging-dashboard':'027c2a841cc73b6a3686c2a4133037bf339061c003764aa66160b285bdab4964'}
for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
archive=root/'releases'/(release+'.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest()==(root/'releases'/(release+'.sha256')).read_text().strip()
backup=root/'backups'/release
env=root/'.env';api_env=root/'private/api.env';original=(backup/'release.env').read_bytes();settings=(backup/'api.env').read_bytes();compose=(backup/'compose.yml').read_bytes()
assert env.read_bytes()==original and api_env.read_bytes()==settings and (root/'compose.yml').read_bytes()==compose,'Configuration differs from original backup'
rollback=backup/'rollback-images.json'
assert rollback.exists() and (backup/'aurora-before-optimization-requirements.dump').stat().st_size>1000
for name in old:assert inspect(f'aurora-auth-{name}:rollback-{release}')['Id']==prior_images[name]
files=['0081_customer_dock_hours.sql','0082_order_routing_hot.sql','0083_order_appointment_required.sql']
migrations=['Aurora.Migrations.Scripts.'+name for name in files]
registered=sql('SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions').splitlines()
assert set(migrations).issubset(registered),'Migrations missing'
columns="table_schema='public' AND ((table_name='aurora_order' AND column_name IN ('routing_hot','routing_appointment_required')) OR (table_name='aurora_order_routing' AND column_name IN ('hot','appointment_required')))"
assert sql('SELECT count(*) FROM information_schema.columns WHERE '+columns+" AND is_nullable='NO' AND column_default='false'")=='4'
assert sql("SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid='aurora_customer_dock_hours'::regclass")=='t'
assert sql("SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'")=='0','A document is converting; postpone API restart'
print('Verified original backups, rollback images, existing migrations, preserved mounts and inactive document conversions.',flush=True)
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
applied=True;restarted=False
try:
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
