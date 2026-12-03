set -eu
docker exec -i aurora-auth-db psql -X -U postgres -d aurora -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT t.id,t.name,p.product_code,p.is_active,p.instance_url
FROM tenant t LEFT JOIN tenant_product p ON p.tenant_id=t.id WHERE t.slug='covan';
SELECT freightops->>'ApiUrl' AS freightops_url,freightops->>'UserName' <> '' AS has_user,
coalesce(freightops->>'ProtectedPassword','') <> '' AS has_password,revision,navigation
FROM tenant_settings WHERE tenant_id=(SELECT id FROM tenant WHERE slug='covan');
SELECT u."UserName",r."Name" FROM user_tenant m JOIN "AspNetUsers" u ON u."Id"=m.user_id
LEFT JOIN "AspNetUserRoles" ur ON ur."UserId"=u."Id" AND ur."TenantId"=m.tenant_id
LEFT JOIN "AspNetRoles" r ON r."Id"=ur."RoleId"
WHERE m.tenant_id=(SELECT id FROM tenant WHERE slug='covan');
SELECT code,role_prefix FROM product WHERE code='freightops';
SELECT "Id","Name" FROM "AspNetRoles" WHERE "Name" LIKE 'fo:%' ORDER BY "Name";
ROLLBACK;
SQL
