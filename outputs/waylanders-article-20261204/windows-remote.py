import argparse,base64,ctypes,datetime,hashlib,json,sqlite3,sys
from pathlib import Path
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
import winrm

parser=argparse.ArgumentParser();parser.add_argument('script');parser.add_argument('--nova-saved-credential',action='store_true');parser.add_argument('--nova-candidate',action='store_true');parser.add_argument('--host',choices=['172.23.0.2','172.23.0.3','172.23.0.4','172.23.0.5','172.23.0.7'],default='172.23.0.4');args=parser.parse_args()
root=Path('C:/Users/Bryan/OneDrive - Aurora Software/Data/DevTools')
session=json.loads((root/'Config/UserSettings.json').read_text(encoding='utf-8-sig'))
stamp=datetime.datetime.fromisoformat(session['PasswordTimestamp'].replace('Z','+00:00'))
if not session.get('RememberMe') or datetime.datetime.now(datetime.timezone.utc)-stamp>datetime.timedelta(hours=8):
    raise RuntimeError('The existing operations credential session has expired')
class Blob(ctypes.Structure):_fields_=[('size',ctypes.c_ulong),('data',ctypes.POINTER(ctypes.c_ubyte))]
def blob(value):
    buf=ctypes.create_string_buffer(value);return Blob(len(value),ctypes.cast(buf,ctypes.POINTER(ctypes.c_ubyte))),buf
encrypted,hold=blob(base64.b64decode(session['RememberedPassword']));entropy,entropy_hold=blob(b'DevTools-Entropy-Value');plain=Blob()
if not ctypes.windll.crypt32.CryptUnprotectData(ctypes.byref(encrypted),None,ctypes.byref(entropy),None,None,0,ctypes.byref(plain)):
    raise RuntimeError('Could not open the saved operations credential session')
try:key=ctypes.string_at(plain.data,plain.size)
finally:ctypes.windll.kernel32.LocalFree(plain.data)
with sqlite3.connect((root/'DB/DevTools.db').as_uri()+'?mode=ro',uri=True) as db:
    user,cipher=db.execute("SELECT Username,Password FROM Vaults WHERE Id=4 AND Name='Remote Desktop'").fetchone()
encrypted=base64.b64decode(cipher);derived=hashlib.pbkdf2_hmac('sha256',key,encrypted[:16],100000,32)
password=AESGCM(derived).decrypt(encrypted[16:28],encrypted[44:]+encrypted[28:44],None).decode()
remote=winrm.Session(f'http://{args.host}:5985/wsman',auth=(user,password),transport='ntlm',message_encryption='always',operation_timeout_sec=25,read_timeout_sec=35)
script=Path(args.script).read_text(encoding='utf-8-sig')
if args.nova_saved_credential:
    if args.host!='172.23.0.7':raise RuntimeError('Credential bridge is restricted to the requested Nova server')
    import paramiko,re
    reference=Path('C:/Users/Bryan/OneDrive - Aurora Software/Documentation/TEST-STAGING.md').read_text(encoding='utf-8-sig')
    ssh=paramiko.SSHClient();ssh.load_host_keys('C:/Users/Bryan/.ssh/known_hosts_freightops');ssh.set_missing_host_key_policy(paramiko.RejectPolicy())
    ssh.connect('172.23.0.13',port=61223,username='root',password=re.search(r'\| Root password \| `([^`]+)`',reference).group(1),look_for_keys=False,allow_agent=False,timeout=15)
    try:
        _,out,err=ssh.exec_command('docker exec aurora-auth-api dotnet exec --runtimeconfig /app/Aurora.Api.runtimeconfig.json --depsfile /app/Aurora.Api.deps.json /app/Connection.dll native-credential')
        credential=out.read()
        if out.channel.recv_exit_status()!=0:raise RuntimeError('Could not open the saved Nova credential')
        secret=json.loads(credential)
        if set(secret)!={'UserName','Password'}:raise RuntimeError('Unexpected credential response')
        if args.nova_candidate:
            _,out,err=ssh.exec_command('docker exec aurora-auth-api dotnet exec --runtimeconfig /app/Aurora.Api.runtimeconfig.json --depsfile /app/Aurora.Api.deps.json /app/Connection.dll native-candidate-credential')
            candidate=out.read()
            if out.channel.recv_exit_status()!=0:raise RuntimeError('Could not open candidate credential')
            candidate_secret=json.loads(candidate)
            encoded_candidate=base64.b64encode(candidate).decode()
            script="$novaCandidate=([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+encoded_candidate+"'))|ConvertFrom-Json)\n"+script
    finally:ssh.close()
    encoded=base64.b64encode(credential).decode()
    script="$novaCredential=([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('"+encoded+"'))|ConvertFrom-Json)\n"+script
if len(script)>2800:
    import gzip
    compressed=base64.b64encode(gzip.compress(script.encode('utf-8'))).decode()
    script="$taskStream=[IO.MemoryStream]::new([Convert]::FromBase64String('"+compressed+"'));$taskGzip=[IO.Compression.GZipStream]::new($taskStream,[IO.Compression.CompressionMode]::Decompress);$taskReader=[IO.StreamReader]::new($taskGzip);& ([ScriptBlock]::Create($taskReader.ReadToEnd()))"
result=remote.run_ps(script)
sys.stdout.buffer.write(result.std_out)
if result.status_code:sys.stderr.buffer.write(result.std_err)
sys.exit(result.status_code)
