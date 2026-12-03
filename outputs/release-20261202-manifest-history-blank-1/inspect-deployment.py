import json,subprocess,urllib.request,urllib.error
for name in ['aurora-auth-api','aurora-auth-web']:
    info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
    print(json.dumps({'name':name,'image':info['Config']['Image'],'state':info['State']['Status'],'health':info['State'].get('Health',{}).get('Status'),'networks':{k:v['IPAddress'] for k,v in info['NetworkSettings']['Networks'].items()}}))
    if name=='aurora-auth-api':
        ip=next(iter(info['NetworkSettings']['Networks'].values()))['IPAddress']
        urls=['http://'+ip+':8080/health/ready','https://user.aurorasoftware.com/health/ready']
        for url in urls:
            try:
                with urllib.request.urlopen(url,timeout=10) as response:print('READINESS',url,response.status,response.read(300).decode(errors='replace'))
            except Exception as error:print('READINESS',url,type(error).__name__,str(error))
text=subprocess.check_output(['docker','exec','aurora-auth-web','nginx','-T'],stderr=subprocess.STDOUT).decode()
print('\n'.join(line for line in text.splitlines() if any(word in line for word in ['upstream','proxy_pass','server api','resolver'])))
