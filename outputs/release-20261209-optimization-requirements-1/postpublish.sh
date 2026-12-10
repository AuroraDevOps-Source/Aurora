python3 - <<'PY'
import hashlib,json,subprocess,urllib.request
from pathlib import Path
root=Path('/opt/aurora-auth/releases/20261209-optimization-requirements-1')
evidence=json.loads((root/'deployment-evidence.json').read_text())
def sql(q):return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()
registered=sql("SELECT string_agg(scriptname,chr(10) ORDER BY scriptname) FROM schemaversions WHERE scriptname LIKE 'Aurora.Migrations.Scripts.008%' ")
assert all(m in registered.splitlines() for m in evidence['migrations'])
print('Migration records:',registered)
# Read-only schema smoke checks under the restricted application role, without accessing business rows.
sql("""BEGIN READ ONLY; SET LOCAL ROLE aurora_app;
SELECT id,routing_hold,routing_hot,routing_appointment_required FROM aurora_order WHERE false;
SELECT order_id,hold,hot,appointment_required FROM aurora_order_routing WHERE false;
SELECT customer_code,settings,revision FROM aurora_customer_dock_hours WHERE false;
ROLLBACK;""")
print('Application-role schema reads passed.')
for path in ('health/live','health/ready','BUILD_RELEASE.txt'):
    req=urllib.request.Request('https://user.aurorasoftware.com/'+path+'?postverify='+evidence['release'],headers={'User-Agent':'AuroraDeployVerification/1.0'})
    with urllib.request.urlopen(req,timeout=15) as response:
        assert response.status==200
        body=response.read()
        if path=='BUILD_RELEASE.txt':assert body.decode().strip()==evidence['release']
        print(path,response.status,body.decode()[:100])
for name in ('api','web'):
    info=json.loads(subprocess.check_output(['docker','inspect','aurora-auth-'+name]))[0]
    assert info['State']['Running'] and info['RestartCount']==0
    assert info['Image']==evidence['images'][name]
    print(name,'running, zero restarts, expected image',info['Image'])
for name,identity in evidence['protectedContainers'].items():
    info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
    assert info['Id']==identity and info['State']['Running']
print('Database and FreightOps containers preserved and running.')
print('No operational records were created or edited for these checks.')
PY
