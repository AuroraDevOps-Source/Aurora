from pathlib import Path
import fcntl,hashlib,json,subprocess,tarfile,time,urllib.request

root=Path('/opt/aurora-auth');release='20261204-waylanders-article-1';source=root/'releases'/release
lock=(root/'dispatch-deploy.lock').open('w');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
def run(*args,**kwargs):return subprocess.run(args,check=True,**kwargs)
def inspect(name):return json.loads(subprocess.check_output(['docker','inspect',name]))[0]
old={name:inspect('aurora-auth-'+name) for name in ('api','web')}
previous={'api':'20261202-manifest-history-blank-1','web':'20261202-manifest-times-search-1'}
for name,tag in previous.items():assert old[name]['Config']['Image']==f'aurora-auth-{name}:{tag}','Release advanced'
protected={n:inspect(n)['Id'] for n in ('aurora-auth-db','fo-staging-api','fo-staging-daemon','fo-staging-dashboard')}
archive=root/'releases'/(release+'.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest()==(root/'releases'/(release+'.sha256')).read_text().strip()
source.mkdir(exist_ok=True)
with tarfile.open(archive) as tar:
    for member in tar.getmembers():assert (source/member.name).resolve().is_relative_to(source.resolve()) and (member.isfile() or member.isdir())
    tar.extractall(source)
for name in old:run('docker','build','-q','-f',str(source/('Dockerfile.'+name)),'-t',f'aurora-auth-{name}:{release}',str(source))
backup=root/'backups'/release;backup.mkdir(mode=0o700,exist_ok=True)
env=root/'.env';api_env=root/'private/api.env';original=env.read_bytes();settings=api_env.read_bytes();compose=(root/'compose.yml').read_bytes()
for path,name in ((env,'release.env'),(api_env,'api.env'),(root/'compose.yml','compose.yml')):
    target=backup/name
    if target.exists():assert target.read_bytes()==path.read_bytes(),'Existing backup differs from restored configuration'
    else:target.write_bytes(path.read_bytes())
    target.chmod(0o600)
def sql(q):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()
tenant='56db9a70-6e6c-46df-8205-e5259e614567'
migration='Aurora.Migrations.Scripts.0079_waylanders_article_accounts.sql'
assert sql(f"SELECT count(*) FROM schemaversions WHERE scriptname='{migration}'")=='0'
# Retain rollback configuration privately; only company instructions/form rules change.
previous_settings=json.loads(sql(f"SELECT json_build_object('instructions',document_extraction_instructions,'rules',document_form_rules,'revision',revision) FROM tenant_settings WHERE tenant_id='{tenant}'"))
(backup/'waylanders-document-settings.json').write_text(json.dumps(previous_settings));(backup/'waylanders-document-settings.json').chmod(0o600)
with (backup/'aurora-before-article.dump').open('wb') as output:run('docker','exec','aurora-auth-db','pg_dump','-U','postgres','-d','aurora','-Fc',stdout=output)
(backup/'aurora-before-article.dump').chmod(0o600)
body=(source/'0079_waylanders_article_accounts.sql').read_text().removeprefix('BEGIN;').removesuffix('COMMIT;\n')
def quoted(value):return "'"+value.replace("'","''")+"'"
applied=False
for name,info in old.items():
    run('docker','tag',info['Image'],f'aurora-auth-{name}:rollback-{release}')
    assert inspect('aurora-auth-'+name)['Id']==info['Id'],'Concurrent deployment'
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
def fetch(path):
    req=urllib.request.Request('https://user.aurorasoftware.com/'+path+'?verify='+release,headers={'User-Agent':'AuroraDeployVerification/1.0'})
    with urllib.request.urlopen(req,timeout=15) as r:assert r.status==200;return r.read()
try:
    sql("BEGIN; SET LOCAL lock_timeout='10s';\n"+body+f"\nINSERT INTO schemaversions(scriptname,applied) VALUES('{migration}',now()); COMMIT;")
    applied=True
    env.write_text('\n'.join(x for x in original.decode().splitlines() if not x.startswith(('RELEASE_TAG=','WEB_RELEASE_TAG=')))+f'\nRELEASE_TAG={release}\nWEB_RELEASE_TAG={release}\n');env.chmod(0o600)
    run(*command,'up','-d','--no-deps','api','web',cwd=root)
    for attempt in range(25):
        try:fetch('health/ready');assert fetch('BUILD_RELEASE.txt').decode().strip()==release;break
        except Exception:time.sleep(2)
    else:raise RuntimeError('Readiness failed')
    assert api_env.read_bytes()==settings and (root/'compose.yml').read_bytes()==compose
    assert sorted(inspect('aurora-auth-api')['Config']['Env'])==sorted(old['api']['Config']['Env'])
    assert set(inspect('aurora-auth-api')['HostConfig']['ExtraHosts'])==set(old['api']['HostConfig']['ExtraHosts'])
    for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
    expected=json.loads((source/'expected.json').read_text())
    for path,digest in expected.items():
        name,relative=path.split('/',1);target=('/app/' if name=='api' else '/usr/share/nginx/html/')+relative
        assert subprocess.check_output(['docker','exec','aurora-auth-'+name,'sha256sum',target]).decode().split()[0]==digest,path
        if name=='web':assert hashlib.sha256(fetch(relative)).hexdigest()==digest,path
    print(f'DEPLOYED {release}; {len(expected)} API/public artifact hashes and readiness passed; configuration and other services unchanged; Waylanders Article mapping migration applied. Backup: {backup}',flush=True)
except Exception:
    if applied:
        sql(f"BEGIN; UPDATE tenant_settings SET document_extraction_instructions={quoted(previous_settings['instructions'])},document_form_rules={quoted(json.dumps(previous_settings['rules']))}::jsonb,revision={previous_settings['revision']} WHERE tenant_id='{tenant}'; DELETE FROM schemaversions WHERE scriptname='{migration}'; COMMIT;")
    env.write_bytes(original);env.chmod(0o600);run(*command,'up','-d','--no-deps','api','web',cwd=root)
    print('ROLLED BACK API and web.',flush=True);raise
