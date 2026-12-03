from pathlib import Path
import json,subprocess
config=json.loads(subprocess.check_output(['docker','compose','-p','aurora-auth','-f','/opt/aurora-auth/compose.yml','config','--format','json']))
api=config['services']['api']
print(json.dumps({k:api.get(k) for k in ('container_name','network_mode','networks','extra_hosts','image')}))
text=Path('/opt/aurora-auth/compose.yml').read_text().splitlines()
for i,line in enumerate(text):
 if line.strip() in ('api:','web:','extra_hosts:','networks:') or 'network_mode:' in line:
  print(str(i+1)+':'+line)
