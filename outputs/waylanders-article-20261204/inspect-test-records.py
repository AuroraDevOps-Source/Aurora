import json,subprocess
from pathlib import Path
def sql(query):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=query.encode()).decode().strip()
rows=json.loads(sql("""SELECT COALESCE(json_agg(h ORDER BY created_at),'[]') FROM
(SELECT id,user_id,file_name,created_at,status,extracted_count,created_pros FROM order_import_history
 WHERE tenant_id='56db9a70-6e6c-46df-8205-e5259e614567' AND created_at >= '2026-12-04T19:45:00Z'
 AND file_name IN ('Atlas.pdf','waylanders-article-sample.pdf')) h"""))
print(json.dumps(rows))
root=Path('/opt/aurora-auth/private/waylanders-article-probe')
review=subprocess.check_output(['docker','exec','aurora-auth-api','cat','/tmp/Atlas.pdf.review.json'])
(root/'Atlas.pdf.review.json').write_bytes(review)
(root/'Atlas.pdf.review.json').chmod(0o600)
drafts=json.loads(review)
print(json.dumps({'AtlasImportIds':list({r['importId'] for r in drafts}),'count':len(drafts),'bills':[r['billOfLading'] for r in drafts]}))
print('Active conversions',sql("SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'"))
