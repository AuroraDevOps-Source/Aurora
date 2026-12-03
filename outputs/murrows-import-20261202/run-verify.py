from pathlib import Path
import subprocess,base64,json
ssh=['ssh','-i','C:/Users/Bryan/.ssh/id_ed25519_freightops_publish','-o','UserKnownHostsFile=C:/Users/Bryan/.ssh/known_hosts_freightops','-o','StrictHostKeyChecking=yes','-o','BatchMode=yes','-p','61223','root@172.23.0.13']
f=Path(__file__).parent/'Verify/bin/Release/net10.0'
files={p.name:base64.b64encode(p.read_bytes()).decode() for p in f.iterdir() if p.is_file()}
code="""import pathlib,base64,subprocess,json,os
os.umask(0o077)
p=pathlib.Path('/opt/aurora-auth/private/murrows-verify');p.mkdir(exist_ok=True)
for name,data in json.loads(PAYLOAD).items():
 assert pathlib.Path(name).name==name
 (p/name).write_bytes(base64.b64decode(data))
d=json.loads(subprocess.run(['docker','inspect','aurora-auth-api'],capture_output=True,text=True,check=True).stdout)[0]
network=next(n for n in d['NetworkSettings']['Networks'] if n!='proxy')
r=subprocess.run(['docker','run','--rm','--network',network,'--env-file','/opt/aurora-auth/private/api.env','-v',str(p)+':/verify:ro','-v','aurora-auth_dataprotection:/keys:ro','--entrypoint','dotnet',d['Config']['Image'],'/verify/Verify.dll'],capture_output=True,text=True)
print(r.stdout);print(r.stderr);raise SystemExit(r.returncode)
""".replace('PAYLOAD',repr(json.dumps(files)))
r=subprocess.run(ssh+['python3 -'],input=code,text=True,capture_output=True)
print(r.stdout);print(r.stderr);raise SystemExit(r.returncode)
