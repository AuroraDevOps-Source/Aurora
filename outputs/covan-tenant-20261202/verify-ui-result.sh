set -eu
docker exec -i aurora-auth-db psql -X -U postgres -d aurora -v ON_ERROR_STOP=1 <<'SQL'
BEGIN READ ONLY;
SELECT h.id,h.file_name,h.status,h.destination,h.extracted_count,cardinality(h.created_pros) AS created_count,h.failure_reason
 FROM order_import_history h JOIN tenant t ON t.id=h.tenant_id WHERE t.slug='covan' ORDER BY h.created_at DESC LIMIT 3;
SELECT resource,status_code,duration_ms,detail FROM applog
 WHERE tenant_id='cad14e6a-f098-4718-ad64-a47b7d08fd46'
 AND occurred_utc>now()-interval '5 minutes' AND (resource LIKE '%order-imports%' OR resource LIKE '%import/history%')
 ORDER BY occurred_utc DESC LIMIT 8;
COMMIT;
SQL
