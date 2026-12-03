"""Read-only Covan runtime inventory. Never emit credential values."""
from pathlib import Path
import argparse
import json
import paramiko

parser = argparse.ArgumentParser()
parser.add_argument('--convert', action='store_true')
args = parser.parse_args()

profile = Path('C:/Users/Bryan')
client = paramiko.SSHClient()
client.load_host_keys(str(profile / '.ssh/known_hosts_freightops'))
client.set_missing_host_key_policy(paramiko.RejectPolicy())
client.connect('172.23.0.12', port=61223, username='root',
               key_filename=str(profile / '.ssh/id_ed25519_freightops_publish'),
               look_for_keys=False, allow_agent=False, timeout=15)
code = r'''
import json, subprocess, urllib.request, urllib.error
info=json.loads(subprocess.check_output(['docker','inspect','fo-api-covan']))[0]
env=dict(x.split('=',1) for x in info['Config']['Env'] if '=' in x)
safe={k: (v if k.lower().endswith(('hubbaseurl','authority','clientid','audience','enabled','tenantid')) else bool(v))
      for k,v in env.items() if k.lower().startswith(('documentconversion','aurora','authentication'))}
print(json.dumps({'container':info['Name'],'image':info['Config']['Image'],'configuration':safe}))
cfg=json.loads(subprocess.check_output(['docker','exec','fo-api-covan','cat','/app/document-conversion.json']))
dc=cfg.get('DocumentConversion',{})
url=env.get('DocumentConversion__HubBaseUrl',dc.get('HubBaseUrl',''))
credential=env.get('DocumentConversion__ServiceCredential',dc.get('ServiceCredential',''))
print(json.dumps({'hubUrl':url,'hasCredential':bool(credential),'promptFile':dc.get('PromptFile')}))
if url and credential:
    req=urllib.request.Request(url.rstrip('/')+'/api/document-convert/service',data=b'',headers={'Authorization':'DocumentService '+credential,'Content-Type':'multipart/form-data; boundary=authprobe','User-Agent':'AuroraSupportAuthProbe/1.0'})
    try:
        with urllib.request.urlopen(req,timeout=30) as response: status=response.status
    except urllib.error.HTTPError as error: status=error.code
    print(json.dumps({'authenticatedEmptyDocumentProbe':status}))
'''
if args.convert:
    code += r'''
    prompt=subprocess.check_output(['docker','exec','fo-api-covan','cat','/app/'+dc['PromptFile']]).decode()
    document=''' + '"""' + r'''
SYNTHETIC CONFIGURATION CHECK - DO NOT DISPATCH
PRO Number: COVAN-CONVERSION-CHECK-20261202
Bill of lading: COVAN-CHECK-20261202
Shipper: Sample Origin
Shipper address: 100 Test Street, Tampa, FL 33602
Consignee: Sample Destination
Consignee address: 200 Example Street, Orlando, FL 32801
Freight: SKU TEST-CRATE-01, one crate, 125 pounds, 8 cubic feet.
''' + '"""' + r'''
    boundary='AuroraCovanConversionCheck20261202'
    data=('--'+boundary+'\r\nContent-Disposition: form-data; name="prompt"\r\n\r\n'+prompt+'\r\n--'+boundary+'\r\nContent-Disposition: form-data; name="file"; filename="synthetic-check.txt"\r\nContent-Type: text/plain\r\n\r\n'+document+'\r\n--'+boundary+'--\r\n').encode()
    req=urllib.request.Request(url.rstrip('/')+'/api/document-convert/service',data=data,headers={'Authorization':'DocumentService '+credential,'Content-Type':'multipart/form-data; boundary='+boundary,'User-Agent':'AuroraSupportAuthProbe/1.0'})
    try:
        with urllib.request.urlopen(req,timeout=240) as response:
            status=response.status
            result=json.load(response)
        if isinstance(result,str): result=json.loads(result)
        pros=result if isinstance(result,list) else [result]
        valid=len(pros)==1 and pros[0].get('proNumber')=='COVAN-CONVERSION-CHECK-20261202' and len(pros[0].get('lineItems',[]))==1
        print(json.dumps({'syntheticConversionStatus':status,'validExpectedShipment':valid,'ordersCreated':0}))
    except urllib.error.HTTPError as error:
        print(json.dumps({'syntheticConversionStatus':error.code,'response':error.read().decode()[:1000],'ordersCreated':0}))
'''
try:
    stdin, stdout, stderr = client.exec_command('python3 -', timeout=300)
    stdin.write(code)
    stdin.channel.shutdown_write()
    print(stdout.read().decode())
    error=stderr.read().decode()
    if error: print(error)
    raise SystemExit(stdout.channel.recv_exit_status())
finally:
    client.close()
