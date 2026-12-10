python3 - <<'PY'
import json,subprocess,urllib.request
def inspect(name):return json.loads(subprocess.check_output(['docker','inspect',name]))[0]
for name in ('aurora-auth-api','aurora-auth-web','aurora-auth-db','fo-staging-api','fo-staging-daemon','fo-staging-dashboard'):
    info=inspect(name)
    print(json.dumps({'service':name,'id':info['Id'],'image':info['Config']['Image'],'running':info['State']['Running']}))
def sql(q):return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()
print('Recent migrations:',sql("SELECT string_agg(scriptname,', ' ORDER BY scriptname) FROM schemaversions WHERE scriptname LIKE '%007%' OR scriptname LIKE '%0080%'") )
print('Active document conversions:',sql("SELECT count(*) FROM order_import_history WHERE status='Converting' AND created_at>now()-interval '7 minutes'"))
print('Hold columns present:',sql("SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND ((table_name='aurora_order' AND column_name='routing_hold') OR (table_name='aurora_order_routing' AND column_name='hold'))"))
for path in ('health/ready','BUILD_RELEASE.txt'):
    req=urllib.request.Request('https://user.aurorasoftware.com/'+path,headers={'User-Agent':'AuroraDeployVerification/1.0'})
    with urllib.request.urlopen(req,timeout=15) as response:
        print(path,response.status,response.read().decode()[:100])
PY
