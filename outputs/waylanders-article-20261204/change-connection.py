from pathlib import Path
import fcntl,json,os,subprocess
os.umask(0o077)
root=Path('/opt/aurora-auth')
lock=(root/'dispatch-deploy.lock').open('a');fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
tenant='56db9a70-6e6c-46df-8205-e5259e614567'
def sql(q):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()
backup=root/'backups/20261204-waylanders-ilog-server-7';backup.mkdir(mode=0o700,exist_ok=False)
before=json.loads(sql(f"SELECT to_jsonb(s) FROM tenant_settings s WHERE tenant_id='{tenant}'"))
(backup/'tenant-settings.json').write_text(json.dumps(before));(backup/'tenant-settings.json').chmod(0o600)
other=sql(f"SELECT md5(string_agg(to_jsonb(s)::text,',' ORDER BY tenant_id)) FROM tenant_settings s WHERE tenant_id<>'{tenant}'")
sync=sql(f"SELECT coalesce(json_agg(s ORDER BY id)::text,'[]') FROM aurora_sync_connection s WHERE tenant_id='{tenant}'")
subprocess.run(['docker','cp',str(root/'private/waylanders-article-probe/Connection.dll'),'aurora-auth-api:/app/Connection.dll'],check=True)
result=subprocess.run(['docker','exec','aurora-auth-api','dotnet','exec','--runtimeconfig','/app/Aurora.Api.runtimeconfig.json','--depsfile','/app/Aurora.Api.deps.json','/app/Connection.dll','switch'],capture_output=True,text=True)
(backup/'connection-test.log').write_text(result.stdout+'\n'+result.stderr)
print(result.stdout)
after=json.loads(sql(f"SELECT to_jsonb(s) FROM tenant_settings s WHERE tenant_id='{tenant}'"))
assert after['nova']['Host']=='172.23.0.7' and after['nova']['Database']==r'D:\db\ilog\OPERATIONS.FDB','Connection not saved'
assert after['revision']==before['revision']+1
assert {k:v for k,v in after.items() if k not in ('nova','revision')}=={k:v for k,v in before.items() if k not in ('nova','revision')},'Unrelated settings changed'
assert sql(f"SELECT md5(string_agg(to_jsonb(s)::text,',' ORDER BY tenant_id)) FROM tenant_settings s WHERE tenant_id<>'{tenant}'")==other
assert sql(f"SELECT coalesce(json_agg(s ORDER BY id)::text,'[]') FROM aurora_sync_connection s WHERE tenant_id='{tenant}'")==sync
print(json.dumps({'saved':True,'host':after['nova']['Host'],'database':after['nova']['Database'],'port':after['nova']['Port'],'otherSettingsAndSyncHistoryUnchanged':True,'backup':str(backup),'connectionTestPassed':result.returncode==0}))
if result.returncode:
    print('Connection test failed: '+('timeout connecting to Firebird' if 'Timeout while connecting' in result.stderr else 'see protected connection-test.log'))
