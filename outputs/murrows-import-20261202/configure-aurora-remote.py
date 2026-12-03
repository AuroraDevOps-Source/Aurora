import pathlib,json,os,subprocess,fcntl,datetime,shutil
os.umask(0o077)
root=pathlib.Path('/opt/aurora-auth');tenant='59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0'
lock=(root/'dispatch-deploy.lock').open('a');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
def run(args,inp=None):
 r=subprocess.run(args,input=inp,text=True,capture_output=True)
 if r.returncode: raise RuntimeError('Command failed: '+r.stderr[:500])
 return r.stdout.strip()
def sql(q): return run(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],q)
assert sql("SELECT count(*) FROM order_import_history WHERE status='Processing' AND created_at>now()-interval '1 hour'")=='0'
image=run(['docker','inspect','--format','{{.Config.Image}}','aurora-auth-api'])
compose=json.loads(run(['docker','compose','-f',str(root/'compose.yml'),'config','--format','json']))
assert compose['services']['api']['image']==image
backup=root/'private'/('murrows-setup-'+datetime.datetime.now().strftime('%Y%m%d-%H%M%S'));backup.mkdir(mode=0o700)
env=root/'private/api.env';shutil.copy2(env,backup/'api.env');os.chmod(backup/'api.env',0o600)
state=sql(f"SELECT json_build_object('products',(SELECT json_agg(tp) FROM tenant_product tp WHERE tenant_id='{tenant}'),'roles',(SELECT json_agg(ur) FROM \"AspNetUserRoles\" ur WHERE \"TenantId\"='{tenant}'))")
(backup/'tenant-state.json').write_text(state)
d=json.loads((root/'private/murrows-document-20261202.pending.json').read_text())
prefix='DocumentConversion__Tenants__'+tenant+'__'
old=env.read_text();assert not any(l.startswith(prefix) for l in old.splitlines())
new=old.rstrip()+'\n'+prefix+'BaseUrl=https://integration.novafreightops.com\n'+prefix+'ServiceCredential='+d['id']+'.'+d['secret']+'\n'
env.write_text(new);os.chmod(env,0o600)
sql(f"""BEGIN;
INSERT INTO tenant_product(tenant_id,product_code,is_active,instance_url)
VALUES('{tenant}','freightops',true,NULL),('{tenant}','hub',true,'https://integration.novafreightops.com/sso'),('{tenant}','nova',true,NULL)
ON CONFLICT(tenant_id,product_code) DO NOTHING;
INSERT INTO \"AspNetUserRoles\"(\"UserId\",\"RoleId\",\"TenantId\")
SELECT ur.\"UserId\",r.\"Id\",ur.\"TenantId\" FROM \"AspNetUserRoles\" ur
JOIN \"AspNetRoles\" ar ON ar.\"Id\"=ur.\"RoleId\"
JOIN \"AspNetRoles\" r ON r.\"Name\" IN (CASE WHEN ar.\"Name\"='aurora:Admin' THEN 'hub:Admin' ELSE 'hub:User' END,CASE WHEN ar.\"Name\"='aurora:Admin' THEN 'fo:Admin' ELSE 'fo:Manager' END)
WHERE ur.\"TenantId\"='{tenant}' AND ar.\"Name\" IN ('aurora:Admin','aurora:PowerUser') ON CONFLICT DO NOTHING;
COMMIT;""")
run(['docker','compose','-f',str(root/'compose.yml'),'up','-d','--no-deps','--force-recreate','api'])
assert run(['docker','inspect','--format','{{.Config.Image}}','aurora-auth-api'])==image
print(json.dumps({'configuredTenant':tenant,'conversionClientId':13,'imagePreserved':image,'backup':str(backup),'products':['aurora','freightops','hub','nova']}))
