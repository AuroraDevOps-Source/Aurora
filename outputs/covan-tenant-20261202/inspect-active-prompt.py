import hashlib, json, subprocess

name='fo-api-covan'
info=json.loads(subprocess.check_output(['docker','inspect',name]))[0]
env=dict(x.split('=',1) for x in info['Config']['Env'] if '=' in x)
cfg=json.loads(subprocess.check_output(['docker','exec',name,'cat','/app/document-conversion.json']))
dc=cfg.get('DocumentConversion',{})
path=env.get('DocumentConversion__PromptFile',dc.get('PromptFile','Configuration/Prompts/pro-document.txt'))
if not path.startswith('/'): path='/app/'+path
prompt=subprocess.check_output(['docker','exec',name,'cat',path])
print(json.dumps({'image':info['Config']['Image'],'promptPath':path,'promptSha256':hashlib.sha256(prompt).hexdigest(),'hasServiceCredential':bool(env.get('DocumentConversion__ServiceCredential',dc.get('ServiceCredential')))}))
print(prompt.decode())
