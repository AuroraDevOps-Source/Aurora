import json,subprocess,urllib.request
from pathlib import Path

def sql(q):
 return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q,text=True).strip()

covan='cad14e6a-f098-4718-ad64-a47b7d08fd46'
members=json.loads(sql(f'''SELECT json_agg(x) FROM (
 SELECT u."Id" id,u."UserName" username,
 coalesce((SELECT json_agg(r."Name" ORDER BY r."Name") FROM "AspNetUserRoles" ur JOIN "AspNetRoles" r ON r."Id"=ur."RoleId" WHERE ur."UserId"=u."Id" AND ur."TenantId"=m.tenant_id),'[]'::json) roles
 FROM user_tenant m JOIN "AspNetUsers" u ON u."Id"=m.user_id WHERE m.tenant_id='{covan}') x'''))
assert members
for member in members:
 result=sql(f'''BEGIN; SET LOCAL ROLE aurora_app;
 SET LOCAL app.tenant_id='{covan}'; SET LOCAL app.user_id='{member['id']}';
 SELECT json_agg(x) FROM aurora_tenant_applications() x; ROLLBACK;''')
 products=json.loads(result)
 assert set(p['code'] for p in products)=={'aurora','freightops','hub'},member['username']
 assert next(p['url'] for p in products if p['code']=='freightops')=='https://covan.freightopsconnect.com/'
 print(json.dumps({'member':member['username'],'roles':member['roles'],'tabs':[p['code'] for p in products],'freightopsUrl':'https://covan.freightopsconnect.com/'}))
assert sql("SELECT count(*) FROM schemaversions WHERE scriptname='Aurora.Migrations.Scripts.0077_freightops_document_import.sql'")=='1'
for service in ('api','web'):
 info=json.loads(subprocess.check_output(['docker','inspect','aurora-auth-'+service]))[0]
 assert info['Config']['Image']==f'aurora-auth-{service}:20261202-covan-data-entry-1'
 print(service+' release: PASS')
req=urllib.request.Request('https://user.aurorasoftware.com/health/ready',headers={'User-Agent':'AuroraDeployVerification/1.0'})
with urllib.request.urlopen(req,timeout=20) as r:assert r.status==200
print('Covan member tab checks, migration and readiness: PASS')

entry=json.loads(sql(f"SELECT json_build_object('hasNova',nova IS NOT NULL,'hasUser',coalesce(length(freightops->>'UserName'),0)>0,'hasPassword',coalesce(length(freightops->>'ProtectedPassword'),0)>0,'url',freightops->>'ApiUrl') FROM tenant_settings WHERE tenant_id='{covan}'"))
assert not entry['hasNova'] and entry['hasUser'] and entry['hasPassword'] and entry['url']=='https://covan.freightopsconnect.com/'
print('Covan saved FreightOps connection ready; Nova absent: PASS')
print(sql(f"SELECT json_agg(x) FROM (SELECT occurred_utc,resource,status_code,detail FROM applog WHERE tenant_id='{covan}' AND resource LIKE '%record-options%' ORDER BY occurred_utc DESC LIMIT 3) x"))
