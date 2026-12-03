"""Task-local authenticated API helper. Never print tokens or credentials."""
import sys
sys.path.insert(0, r'D:\Development\Aurora\artifacts\hub-winrm-deps')
import base64, hashlib, json, secrets, subprocess
from pathlib import Path
from urllib.parse import urlsplit, parse_qs
import requests

ROOT = Path(r'D:\Development\Aurora')
TENANT = '59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0'
BASE = 'https://user.aurorasoftware.com'
OUT = Path(__file__).parent
SSH = ['ssh','-i','C:/Users/Bryan/.ssh/id_ed25519_freightops_publish',
       '-o','UserKnownHostsFile=C:/Users/Bryan/.ssh/known_hosts_freightops',
       '-o','StrictHostKeyChecking=yes','-o','BatchMode=yes',
       '-p','61223','root@172.23.0.13']

def login():
    result = subprocess.run(SSH+['cat /opt/aurora-auth/private/bootstrap.json'],
                            text=True,capture_output=True,check=True)
    values = json.loads(result.stdout)
    s = requests.Session()
    r = s.post(BASE+'/api/auth/login', json={'userName':values['admin_username'],
        'password':values['admin_password'], 'tenantId':TENANT}, timeout=30)
    if r.status_code != 200:
        raise RuntimeError(f'Login failed: HTTP {r.status_code}')
    verifier = secrets.token_urlsafe(40)
    callback = BASE+'/authentication/login-callback'
    r = s.get(BASE+'/connect/authorize', params=dict(client_id='aurora-spa',
        redirect_uri=callback, response_type='code', scope='openid profile roles',
        state='murrows-setup', code_challenge=base64.urlsafe_b64encode(
        hashlib.sha256(verifier.encode()).digest()).decode().rstrip('='),
        code_challenge_method='S256'), allow_redirects=False, timeout=30)
    code = parse_qs(urlsplit(r.headers.get('Location','')).query).get('code',[None])[0]
    if not code: raise RuntimeError(f'OIDC authorization failed: HTTP {r.status_code}')
    r = s.post(BASE+'/connect/token', data=dict(grant_type='authorization_code',
        client_id='aurora-spa', code=code, redirect_uri=callback,
        code_verifier=verifier), timeout=30)
    r.raise_for_status()
    s.headers['Authorization'] = 'Bearer '+r.json()['access_token']
    r = s.get(BASE+'/api/v1/me/tenant', timeout=30)
    r.raise_for_status()
    identity = r.json()
    assert identity['id'] == TENANT, 'Wrong authenticated tenant'
    cfg = s.get(BASE+'/api/v1/admin/settings', timeout=30)
    cfg.raise_for_status()
    cfg = cfg.json()
    assert cfg['nova']['host'] == '172.23.0.5'
    assert cfg['nova']['database'].lower() == r'd:\db\murrows\operations.fdb'
    return s, cfg

if __name__ == '__main__':
    s,cfg = login()
    r = s.post(BASE+'/api/v1/admin/settings/nova/test',json=cfg['nova'],timeout=40)
    print('Nova connection test:',r.status_code,r.text[:300])
    r.raise_for_status()
    for path in ['/api/v1/aurora/firebird/terminals',
                 '/api/v1/aurora/firebird/records/orders?search=28994945',
                 '/api/v1/aurora/firebird/records/orders?page=0']:
        r=s.get(BASE+path,timeout=50)
        print(path,r.status_code,r.text[:1200])
    (OUT/'settings-before.json').write_text(json.dumps(cfg,indent=2))
