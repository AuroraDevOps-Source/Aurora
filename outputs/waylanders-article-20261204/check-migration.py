from pathlib import Path
import subprocess

def sql(q):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()

body=Path('/tmp/0079_waylanders_article_accounts.sql').read_text().removeprefix('BEGIN;').removesuffix('COMMIT;\n')
check="""
DO $$ BEGIN
 IF (SELECT count(*) FROM tenant_settings s JOIN tenant t ON t.id=s.tenant_id CROSS JOIN LATERAL jsonb_array_elements(s.document_form_rules) r
 WHERE t.name='Waylanders' AND r->>'Issuer'='Article' AND (r->>'UseArticleTerminalAccounts')::boolean AND length(r->>'Instructions')<=4000)<>1 THEN RAISE EXCEPTION 'Article configuration failed';END IF;
 IF EXISTS(SELECT FROM tenant_settings s JOIN before b USING(tenant_id) JOIN tenant t ON t.id=s.tenant_id
 WHERE t.name<>'Waylanders' AND to_jsonb(s)<>b.row) THEN RAISE EXCEPTION 'Another tenant changed';END IF;
END $$;
"""
q='BEGIN; CREATE TEMP TABLE before AS SELECT tenant_id,to_jsonb(s) AS row FROM tenant_settings s;\n'+body+check
q+='CREATE TEMP TABLE first_pass AS SELECT * FROM tenant_settings;\n'+body
q+="DO $$ BEGIN IF EXISTS(SELECT FROM tenant_settings s JOIN first_pass f USING(tenant_id) WHERE to_jsonb(s)<>to_jsonb(f)) THEN RAISE EXCEPTION 'Migration is not idempotent';END IF;END $$; ROLLBACK;"
sql(q)
print('PASS Article rule, instruction limits, tenant isolation and idempotence; all changes rolled back.')
