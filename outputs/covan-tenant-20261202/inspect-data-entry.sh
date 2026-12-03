set -eu
docker exec -i aurora-auth-db psql -X -U postgres -d aurora -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT t.name,s.revision,s.nova IS NOT NULL AS has_nova,s.freightops->>'ApiUrl' AS freightops_url,
 coalesce(length(s.freightops->>'UserName'),0)>0 AS has_freightops_user,
 coalesce(length(s.freightops->>'ProtectedPassword'),0)>0 AS has_freightops_password,
 s.freightops->>'UseForDataEntry' AS explicit_destination
FROM tenant_settings s JOIN tenant t ON t.id=s.tenant_id WHERE t.slug='covan';
SELECT column_name FROM information_schema.columns WHERE table_name='application_log' ORDER BY ordinal_position;
COMMIT;
SQL
