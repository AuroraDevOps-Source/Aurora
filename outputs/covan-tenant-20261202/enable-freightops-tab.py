"""Enable Covan's requested FreightOps product using its saved connection URL."""
import json
import os
from pathlib import Path
import subprocess

os.umask(0o077)
TENANT = 'cad14e6a-f098-4718-ad64-a47b7d08fd46'

def sql(query):
    result = subprocess.run(['docker','exec','-i','aurora-auth-db','psql','-XqAt',
        '-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],
        input=query,text=True,capture_output=True)
    if result.returncode:
        raise RuntimeError(result.stderr.strip())
    return result.stdout.strip()

receipt_dir = Path('/opt/aurora-auth/private/tenant-provisioning')
receipt_dir.mkdir(parents=True,exist_ok=True)
before = json.loads(sql(f"""SELECT json_build_object('tenantId',t.id,'name',t.name,
    'products',(SELECT json_agg(p) FROM tenant_product p WHERE p.tenant_id=t.id),
    'settingsRevision',s.revision,'navigation',s.navigation,
    'freightopsUrl',s.freightops->>'ApiUrl')
    FROM tenant t JOIN tenant_settings s ON s.tenant_id=t.id
    WHERE t.id='{TENANT}' AND t.slug='covan' AND t.is_active"""))
assert before['freightopsUrl'] == 'https://covan.freightopsconnect.com/'
backup = receipt_dir / 'covan-freightops-tab-before-20261202.json'
with backup.open('x') as output:
    json.dump(before,output,indent=2)

result = sql(f"""
BEGIN;
SET LOCAL lock_timeout='10s';
SET LOCAL statement_timeout='30s';
SELECT pg_advisory_xact_lock(hashtextextended('tenant-provision:covan',0));
DO $$ BEGIN
 IF NOT EXISTS(SELECT 1 FROM tenant t JOIN tenant_settings s ON s.tenant_id=t.id
   WHERE t.id='{TENANT}' AND t.slug='covan' AND t.is_active
   AND s.freightops->>'ApiUrl'='https://covan.freightopsconnect.com/'
   AND s.navigation->>'FreightOps'='true') THEN
   RAISE EXCEPTION 'Covan connection or menu changed';
 END IF;
END $$;
INSERT INTO tenant_product(tenant_id,product_code,is_active,instance_url)
SELECT tenant_id,'freightops',true,freightops->>'ApiUrl' FROM tenant_settings WHERE tenant_id='{TENANT}'
ON CONFLICT(tenant_id,product_code) DO UPDATE SET is_active=true,instance_url=excluded.instance_url;
COMMIT;
SELECT json_build_object('tenantId',tenant_id,'product',product_code,'active',is_active,'url',instance_url)
FROM tenant_product WHERE tenant_id='{TENANT}' AND product_code='freightops';
""")
print(result.strip())
print('Saved previous product assignments: '+str(backup))

verification = sql(f"""
BEGIN READ ONLY;
SET LOCAL ROLE aurora_app;
SELECT set_config('app.user_id',(SELECT "Id"::text FROM "AspNetUsers" WHERE lower("UserName")='bbatts'),true);
SET LOCAL app.tenant_id='{TENANT}';
SELECT json_build_object('name',p.name,'url',tp.instance_url,
 'tabVisible',coalesce((aurora_tenant_navigation()::jsonb->>'FreightOps')::boolean,true),
 'hasProductRole',EXISTS(SELECT 1 FROM "AspNetUserRoles" ur JOIN "AspNetRoles" r ON r."Id"=ur."RoleId"
 WHERE ur."UserId"=current_setting('app.user_id')::uuid AND ur."TenantId"=tp.tenant_id AND r."Name" LIKE p.role_prefix||':%'))
FROM tenant_product tp JOIN product p ON p.code=tp.product_code
WHERE tp.tenant_id='{TENANT}' AND tp.is_active AND p.code='freightops';
ROLLBACK;
""")
print(verification)
