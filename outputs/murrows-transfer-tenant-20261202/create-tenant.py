"""Create Murrow's Transfer and verify Aurora tenant selection and isolation."""
import json
import os
from pathlib import Path
import subprocess
import uuid

TENANT = str(uuid.uuid4())
NAME_SQL = "'Murrow''s Transfer'"
SLUG = 'murrows-transfer'
os.umask(0o077)

def sql(query):
    result = subprocess.run(
        ['docker', 'exec', '-i', 'aurora-auth-db', 'psql', '-XqAt',
         '-U', 'postgres', '-d', 'aurora', '-v', 'ON_ERROR_STOP=1'],
        input=query, text=True, capture_output=True)
    if result.returncode:
        raise RuntimeError(result.stderr.strip())
    return result.stdout.strip()

staff = sql('''SELECT "Id" FROM "AspNetUsers" WHERE lower("UserName")='bbatts' AND "Aurora_User";''')
uuid.UUID(staff)
created = sql(f"""
BEGIN;
SET LOCAL lock_timeout = '10s';
SET LOCAL statement_timeout = '30s';
DO $$
BEGIN
  PERFORM pg_advisory_xact_lock(hashtextextended('tenant-provision:{SLUG}',0));
  IF EXISTS(SELECT 1 FROM tenant
      WHERE regexp_replace(lower(name),'[^a-z0-9]','','g')='murrowstransfer' OR lower(slug)='{SLUG}') THEN
    RAISE EXCEPTION 'Tenant already exists; refusing to create a duplicate';
  END IF;
END $$;
INSERT INTO tenant(id,name,slug,is_active) VALUES('{TENANT}',{NAME_SQL},'{SLUG}',true);
INSERT INTO tenant_settings(tenant_id) VALUES('{TENANT}');
INSERT INTO tenant_product(tenant_id,product_code,is_active) VALUES('{TENANT}','aurora',true);
SELECT json_build_object('tenantId',id,'name',name,'slug',slug,'active',is_active,'createdUtc',created_utc)
FROM tenant WHERE id='{TENANT}';
COMMIT;
""")
receipt = json.loads(created)
receipt['verified'] = False
receipt_dir = Path('/opt/aurora-auth/private/tenant-provisioning')
receipt_dir.mkdir(parents=True, exist_ok=True)
receipt_path = receipt_dir / f'{SLUG}-{TENANT}.json'
receipt_path.write_text(json.dumps(receipt, indent=2) + '\n')
print(json.dumps(receipt), flush=True)

# Exercise the login functions under the actual restricted runtime role.
# Roll back the temporary staff membership created by selection.
verification = sql(f"""
BEGIN;
SET LOCAL statement_timeout = '30s';
SET LOCAL ROLE aurora_app;
SET LOCAL app.user_id = '{staff}';
SET LOCAL app.tenant_id = '';
DO $$
BEGIN
  IF NOT EXISTS(SELECT 1 FROM aurora_login_tenants() WHERE id='{TENANT}' AND name={NAME_SQL}) THEN
    RAISE EXCEPTION 'Tenant missing from staff company selector';
  END IF;
  IF NOT aurora_select_login_tenant('{TENANT}') THEN
    RAISE EXCEPTION 'Staff tenant selection failed';
  END IF;
END $$;
SET LOCAL app.tenant_id = '{TENANT}';
DO $$
BEGIN
  IF (SELECT count(*) FROM tenant) <> 1 OR
     NOT EXISTS(SELECT 1 FROM tenant WHERE id='{TENANT}' AND name={NAME_SQL} AND is_active) THEN
    RAISE EXCEPTION 'Tenant identity or row isolation failed';
  END IF;
  IF NOT EXISTS(SELECT 1 FROM tenant_product WHERE tenant_id='{TENANT}' AND product_code='aurora' AND is_active) THEN
    RAISE EXCEPTION 'Aurora entitlement unavailable';
  END IF;
  IF NOT EXISTS(SELECT 1 FROM "AspNetUserRoles" ur JOIN "AspNetRoles" r ON r."Id"=ur."RoleId"
    WHERE ur."UserId"='{staff}' AND ur."TenantId"='{TENANT}' AND r."Name"='aurora:Admin') THEN
    RAISE EXCEPTION 'Staff administrator access unavailable';
  END IF;
  IF NOT EXISTS(SELECT 1 FROM tenant_settings WHERE tenant_id='{TENANT}' AND revision=0
    AND nova IS NULL AND freightops IS NULL AND dispatchtrack IS NULL AND zenventory IS NULL) THEN
    RAISE EXCEPTION 'Default settings unavailable';
  END IF;
  IF aurora_tenant_navigation()::jsonb IS DISTINCT FROM '{{}}'::jsonb THEN
    RAISE EXCEPTION 'Default navigation unavailable';
  END IF;
END $$;
SELECT 'PASS staff company selector, tenant selection, administrator role, Aurora access, default settings, navigation, and row isolation';
ROLLBACK;
""")
receipt.update(verified=True, checks=['staff company selector', 'tenant selection',
    'staff administrator role', 'Aurora entitlement', 'default settings', 'navigation', 'row isolation'],
    verificationMethod='Aurora database functions under aurora_app role; temporary staff membership rolled back')
receipt_path.write_text(json.dumps(receipt, indent=2) + '\n')
print(verification, flush=True)
print(json.dumps(receipt), flush=True)
