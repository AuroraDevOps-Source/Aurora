from pathlib import Path
import json,subprocess
for name in ['aurora-auth-api','aurora-auth-web']:
    info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
    print(json.dumps({'name':name,'image':info['Config']['Image'],'extraHosts':info['HostConfig']['ExtraHosts']}))
root=Path('/opt/aurora-auth')
backup=root/'backups/20261202-manifest-times-search-1'
print('compose_unchanged', (root/'compose.yml').read_bytes()==(backup/'compose.yml').read_bytes())
compose=json.loads(subprocess.check_output(['docker','compose','-p','aurora-auth','-f',str(root/'compose.yml'),'config','--format','json'],cwd=root))
print('configured_api_extra_hosts',json.dumps(compose['services']['api'].get('extra_hosts')))
