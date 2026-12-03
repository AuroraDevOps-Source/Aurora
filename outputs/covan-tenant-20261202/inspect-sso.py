import json,subprocess,shutil
from pathlib import Path
for name in ('fo-api-covan','fo-dashboard-covan'):
 info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
 env=dict(x.split('=',1) for x in info['Config']['Env'] if '=' in x)
 print(json.dumps({'container':name,'image':info['Config']['Image'],'config':{k:v for k,v in env.items() if k.startswith(('Aurora__','VITE_AURORA','VITE_API'))},'mounts':[(m['Source'],m['Destination']) for m in info['Mounts']]}))
 if name=='fo-api-covan':
  print(json.dumps({'connectionKeys':[k for k in env if 'Connection' in k],'workingDir':info['Config']['WorkingDir']}))
  settings=json.loads(subprocess.check_output(['docker','exec',name,'cat','/app/appsettings.json']))
  print(json.dumps({'fileAurora':settings.get('Aurora'),'connectionNames':list(settings.get('ConnectionStrings',{}))}))
 else:
  result=subprocess.run(['docker','exec',name,'cat','/usr/share/nginx/html/config.js'],capture_output=True,text=True)
  print(result.stdout[:2500])
print(json.dumps({'psql':shutil.which('psql'),'files':[p.name for p in Path('/home/docker').iterdir() if 'compose' in p.name]}))
print(subprocess.check_output(['docker','images','--format','{{.Repository}}:{{.Tag}}']).decode())
