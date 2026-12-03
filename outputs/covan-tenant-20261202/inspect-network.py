import json,subprocess,socket,ssl
print(subprocess.check_output(['docker','ps','--format','{{.Names}} {{.Ports}}'],text=True))
for host in ('covan.freightopsconnect.com','172.23.0.12'):
 print(json.dumps({'host':host,'addresses':sorted(set(x[4][0] for x in socket.getaddrinfo(host,443)))}))
 try:
  with socket.create_connection((host,443),timeout=6) as s:
   with ssl.create_default_context().wrap_socket(s,server_hostname='covan.freightopsconnect.com') as tls:
    print(json.dumps({'connect':host,'tls':tls.version()}))
 except Exception as e:print(json.dumps({'connect':host,'error':str(e)}))
