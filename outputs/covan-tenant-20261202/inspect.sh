set -eu
docker exec -i aurora-auth-db psql -X -U postgres -d aurora -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT id,name,slug,is_active FROM tenant ORDER BY name;
SELECT t.name,p.product_code,p.is_active FROM tenant_product p JOIN tenant t ON t.id=p.tenant_id ORDER BY t.name,p.product_code;
SELECT column_name,data_type,is_nullable,column_default FROM information_schema.columns WHERE table_schema='public' AND table_name='tenant_settings' ORDER BY ordinal_position;
SELECT t.name,s.revision,s.navigation,s.nova IS NOT NULL AS has_nova,s.freightops IS NOT NULL AS has_freightops FROM tenant_settings s JOIN tenant t ON t.id=s.tenant_id ORDER BY t.name;
SELECT "UserName","Aurora_User" FROM "AspNetUsers" WHERE "Aurora_User" ORDER BY "UserName";
COMMIT;
SQL
