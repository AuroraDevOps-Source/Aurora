from pathlib import Path
import fcntl,hashlib,json,subprocess,tarfile,time,urllib.request
root=Path('/opt/aurora-auth');release='20261202-covan-data-entry-1';source=root/'releases'/release
lock=(root/'dispatch-deploy.lock').open('w');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
def run(*args,**kwargs):return subprocess.run(args,check=True,**kwargs)
def inspect(name):return json.loads(subprocess.check_output(['docker','inspect',name]))[0]
def sql(query):
 return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=query,text=True).strip()
old={name:inspect('aurora-auth-'+name) for name in ('api','web')}
for name,info in old.items():assert info['Config']['Image']==f'aurora-auth-{name}:20261202-tenant-tabs-1','Release advanced'
protected={n:inspect(n)['Id'] for n in ('aurora-auth-db','fo-staging-api','fo-staging-daemon','fo-staging-dashboard')}
archive=root/'releases'/(release+'.tar.gz')
assert hashlib.sha256(archive.read_bytes()).hexdigest()==(root/'releases'/(release+'.sha256')).read_text().strip()
source.mkdir(exist_ok=False)
with tarfile.open(archive) as tar:
 for member in tar.getmembers():assert (source/member.name).resolve().is_relative_to(source.resolve()) and (member.isfile() or member.isdir())
 tar.extractall(source)
for name in old:run('docker','build','-q','-f',str(source/('Dockerfile.'+name)),'-t',f'aurora-auth-{name}:{release}',str(source))
backup=root/'backups'/release;backup.mkdir(mode=0o700,exist_ok=False)
env=root/'.env';api_env=root/'private/api.env';original=env.read_bytes();settings=api_env.read_bytes()
compose_path=root/'compose.yml';compose_original=compose_path.read_bytes()
host_anchor=b'    extra_hosts:\n      - "lykes.freightopsconnect.com:172.23.0.12"\n'
assert compose_original.count(host_anchor)==1 and b'covan.freightopsconnect.com' not in compose_original
compose_updated=compose_original.replace(host_anchor,host_anchor+b'      - "covan.freightopsconnect.com:172.23.0.12"\n')
for path,name in ((env,'release.env'),(api_env,'api.env'),(root/'compose.yml','compose.yml')):
 target=backup/name;target.write_bytes(path.read_bytes());target.chmod(0o600)
before=sql("SELECT json_agg(p ORDER BY tenant_id,product_code) FROM tenant_product p")
(backup/'tenant-products.json').write_text(before)
role_snapshot='SELECT md5(string_agg("TenantId"::text||\':\'||"UserId"::text||\':\'||"RoleId"::text,\',\' ORDER BY "TenantId","UserId","RoleId")) FROM "AspNetUserRoles"'
roles=sql(role_snapshot)
dump=backup/'aurora-before-data-entry.dump'
with dump.open('wb') as output:run('docker','exec','aurora-auth-db','pg_dump','-U','postgres','-d','aurora','-Fc',stdout=output)
dump.chmod(0o600)
migration='Aurora.Migrations.Scripts.0077_freightops_document_import.sql'
assert sql(f"SELECT count(*) FROM schemaversions WHERE scriptname='{migration}'")=='0'
sql("BEGIN; SET LOCAL lock_timeout='10s'; SET LOCAL ROLE aurora_owner;\n"+(source/'data-entry.sql').read_text()+f"\nINSERT INTO schemaversions(scriptname,applied) VALUES('{migration}',now()); COMMIT;")
for name,info in old.items():
 run('docker','tag',info['Image'],f'aurora-auth-{name}:rollback-{release}')
 assert inspect('aurora-auth-'+name)['Id']==info['Id'],'Concurrent deployment'
command=['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml')]
def fetch(path):
 req=urllib.request.Request('https://user.aurorasoftware.com/'+path+'?verify='+release,headers={'User-Agent':'AuroraDeployVerification/1.0'})
 with urllib.request.urlopen(req,timeout=15) as r:assert r.status==200;return r.read()
try:
 compose_path.write_bytes(compose_updated)
 env.write_text('\n'.join(x for x in original.decode().splitlines() if not x.startswith(('RELEASE_TAG=','WEB_RELEASE_TAG=')))+f'\nRELEASE_TAG={release}\nWEB_RELEASE_TAG={release}\n');env.chmod(0o600)
 run(*command,'up','-d','--no-deps','api','web',cwd=root)
 for attempt in range(25):
  try:fetch('health/ready');assert fetch('BUILD_RELEASE.txt').decode().strip()==release;break
  except Exception:time.sleep(2)
 else:raise RuntimeError('Readiness failed')
 assert api_env.read_bytes()==settings
 assert sorted(inspect('aurora-auth-api')['Config']['Env'])==sorted(old['api']['Config']['Env'])
 assert set(inspect('aurora-auth-api')['HostConfig']['ExtraHosts'])==set(old['api']['HostConfig']['ExtraHosts']+['covan.freightopsconnect.com:172.23.0.12'])
 for name,identity in protected.items():assert inspect(name)['Id']==identity,name+' changed'
 for path,digest in json.loads((source/'expected.json').read_text()).items():
  name,relative=path.split('/',1);target=('/app/' if name=='api' else '/usr/share/nginx/html/')+relative
  assert subprocess.check_output(['docker','exec','aurora-auth-'+name,'sha256sum',target]).decode().split()[0]==digest,path
  if name=='web':assert hashlib.sha256(fetch(relative)).hexdigest()==digest,path
 assert sql("SELECT json_agg(p ORDER BY tenant_id,product_code) FROM tenant_product p")==before
 assert sql(role_snapshot)==roles
 print('DEPLOYED '+release+'; Data Entry API/client hashes and readiness passed; user roles and product assignments unchanged. Backup: '+str(backup),flush=True)
except Exception:
 compose_path.write_bytes(compose_original)
 env.write_bytes(original);env.chmod(0o600);run(*command,'up','-d','--no-deps','api','web',cwd=root)
 print('ROLLED BACK API and web. Additive Data Entry schema retained.',flush=True);raise
