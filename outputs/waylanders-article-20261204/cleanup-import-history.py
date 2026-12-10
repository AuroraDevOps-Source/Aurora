import json,subprocess
def sql(query):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=query.encode()).decode().strip()
print(sql("""
BEGIN;
SET LOCAL lock_timeout='5s';
DO $$
DECLARE matching integer;
BEGIN
 SELECT count(*) INTO matching FROM (
  SELECT id FROM order_import_history WHERE tenant_id='56db9a70-6e6c-46df-8205-e5259e614567'
  AND user_id='01a08138-7cb9-7a10-8bd8-450a7bfd755e' AND cardinality(created_pros)=0 AND status='Converted'
  AND ((id='2fc684a5-2724-4b39-8a6d-6a592f983cc2' AND file_name='waylanders-article-sample.pdf' AND created_at='2026-12-04T19:53:24.275746Z')
  OR (id='d07943d6-fc18-450c-8f87-990c3300a061' AND file_name='Atlas.pdf' AND created_at='2026-12-04T19:53:44.50708Z')) FOR UPDATE) h;
 IF matching<>2 THEN RAISE EXCEPTION 'Test imports changed; stop cleanup'; END IF;
END $$;
DELETE FROM order_import_history WHERE tenant_id='56db9a70-6e6c-46df-8205-e5259e614567' AND id IN ('2fc684a5-2724-4b39-8a6d-6a592f983cc2','d07943d6-fc18-450c-8f87-990c3300a061') RETURNING id,file_name;
COMMIT;
SELECT json_build_object('testHistoryRemaining',count(*)) FROM order_import_history WHERE id IN ('2fc684a5-2724-4b39-8a6d-6a592f983cc2','d07943d6-fc18-450c-8f87-990c3300a061');
"""))
