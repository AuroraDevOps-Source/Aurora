set -eu
docker exec -i aurora-auth-db psql -X -U postgres -d aurora -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT id,name,slug,is_active FROM tenant WHERE name ILIKE '%murrow%' OR slug ILIKE '%murrow%';
SELECT code,name FROM product WHERE code='aurora';
SELECT "Id","UserName","Aurora_User" FROM "AspNetUsers" WHERE lower("UserName")='bbatts';
COMMIT;
SQL
