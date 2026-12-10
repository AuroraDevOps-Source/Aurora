import concurrent.futures,json,socket,subprocess
q="SELECT nova->>'Port' FROM tenant_settings WHERE tenant_id='56db9a70-6e6c-46df-8205-e5259e614567'"
port=int(subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora'],input=q.encode()).decode().strip())
def check(target):
    try:
        with socket.create_connection(target,timeout=4):return {'host':target[0],'port':target[1],'reachable':True}
    except OSError as e:return {'host':target[0],'port':target[1],'reachable':False,'reason':type(e).__name__}
targets=sorted({('172.23.0.4',port),('172.23.0.4',3050),('172.23.0.5',port)})
with concurrent.futures.ThreadPoolExecutor() as pool:print(json.dumps({'savedPort':port,'checks':list(pool.map(check,targets))}))
