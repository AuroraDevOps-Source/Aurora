python3 - <<'PY'
from pathlib import Path
import json,subprocess,urllib.request
root=Path('/opt/aurora-auth');backup=root/'backups/20261209-optimization-requirements-1'
for path,name in ((root/'compose.yml','compose.yml'),(root/'private/api.env','api.env'),(root/'.env','release.env')):
    assert path.read_bytes()==(backup/name).read_bytes(),name+' differs from original backup'
print('Deployment and runtime configuration match the original backup exactly.')
config=json.loads(subprocess.check_output(['docker','compose','--ansi','never','-p','aurora-auth','-f',str(root/'compose.yml'),'config','--format','json'],cwd=root))
for name in ('api','web'):
    info=json.loads(subprocess.check_output(['docker','inspect','aurora-auth-'+name]))[0]
    print(json.dumps({'service':name,'image':info['Config']['Image'],'running':info['State']['Running'],'mounts':info['Mounts'],'configuredVolumes':config['services'][name].get('volumes',[])}))
    for volume in config['services'][name].get('volumes',[]):
        mounts=[m for m in info['Mounts'] if m['Destination']==volume['target']]
        assert len(mounts)==1
        mount=mounts[0];assert mount['Type']==volume['type'] and mount['RW']==(not volume.get('read_only',False))
        if mount['Type']=='volume':assert mount['Name']==config['volumes'][volume['source']]['name']
        elif mount['Type']=='bind':assert mount['Source']==volume['source']
print('All configured persistent mounts map to their original storage with expected permissions.')
req=urllib.request.Request('https://user.aurorasoftware.com/health/ready',headers={'User-Agent':'AuroraDeployVerification/1.0'})
with urllib.request.urlopen(req,timeout=15) as response:assert response.status==200;print('Restored application readiness:',response.status)
PY
