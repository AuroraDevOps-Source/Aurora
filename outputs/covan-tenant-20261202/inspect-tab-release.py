import json,subprocess
def sql(q):return subprocess.check_output(['docker','exec','aurora-auth-db','psql','-XAt','-U','postgres','-d','aurora','-c',q],text=True).strip()
for name in ('aurora-auth-api','aurora-auth-web'):
 info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
 env=dict(x.split('=',1) for x in info['Config']['Env'] if '=' in x)
 print(json.dumps({'name':name,'image':info['Config']['Image'],'products':{k:v for k,v in env.items() if k.startswith('Products__')}}))
print(sql("SELECT json_agg(x) FROM (SELECT t.name,p.product_code,p.instance_url FROM tenant_product p JOIN tenant t ON t.id=p.tenant_id WHERE p.product_code='hub') x"))
