"""Run on Aurora: normal login/PKCE and published conversion API; never print tokens."""
import base64,copy,hashlib,http.cookiejar,json,os,secrets,time,urllib.error,urllib.parse,urllib.request
from pathlib import Path
os.umask(0o077)
base='https://user.aurorasoftware.com'
tenant='56db9a70-6e6c-46df-8205-e5259e614567'
root=Path('/opt/aurora-auth/private/waylanders-article-probe')
state=json.loads(Path('/opt/aurora-auth/private/bootstrap.json').read_text())
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self,*args):return None
http=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()),NoRedirect())
http.addheaders=[('User-Agent','Mozilla/5.0 AuroraArticleVerification/1.0')]
def request(path,data=None,headers=None):
    try:return http.open(urllib.request.Request(base+path,data=data,headers=headers or {}),timeout=55)
    except urllib.error.HTTPError as error:return error
def jrequest(path,data=None,headers=None):
    r=request(path,None if data is None else json.dumps(data).encode(),{'Content-Type':'application/json',**(headers or {})})
    b=r.read()
    if b and 'json' not in r.headers.get('Content-Type',''):raise RuntimeError(f'{path}: HTTP {r.status}; {b[:150]!r}')
    obj=json.loads(b) if b else None
    if r.status not in (200,202,204):raise RuntimeError(f'{path}: HTTP {r.status}: {str(obj)[:400]}')
    return r.status,obj
login={'userName':state['admin_username'],'password':state['admin_password']}
status,tenants=jrequest('/api/auth/login',login)
if status==202:
    if not any(t['id']==tenant for t in tenants):raise RuntimeError('Saved account has no Waylanders membership')
    status,_=jrequest('/api/auth/login',{**login,'tenantId':tenant})
verifier=secrets.token_urlsafe(40);csrf=secrets.token_urlsafe(20)
params={'client_id':'aurora-spa','redirect_uri':base+'/authentication/login-callback','response_type':'code','scope':'openid profile roles','state':csrf,'code_challenge':base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('='),'code_challenge_method':'S256'}
r=request('/connect/authorize?'+urllib.parse.urlencode(params));returned=urllib.parse.parse_qs(urllib.parse.urlparse(r.headers.get('Location','')).query)
if r.status!=302 or returned.get('state')!=[csrf] or 'code' not in returned:raise RuntimeError('PKCE authorization failed')
r=request('/connect/token',urllib.parse.urlencode({'grant_type':'authorization_code','client_id':'aurora-spa','code':returned['code'][0],'redirect_uri':params['redirect_uri'],'code_verifier':verifier}).encode(),{'Content-Type':'application/x-www-form-urlencoded'})
if r.status!=200:raise RuntimeError('PKCE exchange failed')
token=json.loads(r.read())['access_token'];claims=json.loads(base64.urlsafe_b64decode(token.split('.')[1]+'=='))
if claims.get('tenant_id')!=tenant:raise RuntimeError('Login selected the wrong tenant')
auth={'Authorization':'Bearer '+token}
print('PASS Published API login and Waylanders tenant authorization',flush=True)
_,options=jrequest('/api/v1/aurora/firebird/record-options',headers=auth)
terminals={k:options['terminalNames'].get(k) for k in options['terminals'] if k in ('JAX','TLH')}
assert len(terminals)==2,terminals
print('PASS Review dropdown data: '+json.dumps(terminals),flush=True)
def convert(filename):
    boundary='AuroraArticle'+secrets.token_hex(12)
    data=('--'+boundary+'\r\nContent-Disposition: form-data; name="file"; filename="'+filename+'"\r\nContent-Type: application/pdf\r\n\r\n').encode()+(root/filename).read_bytes()+('\r\n--'+boundary+'--\r\n').encode()
    r=request('/api/v1/tms/orders/convert-document/jobs',data,{**auth,'Content-Type':'multipart/form-data; boundary='+boundary})
    if r.status!=202:raise RuntimeError('Conversion enqueue failed: '+str(r.status)+' '+r.read().decode()[:300])
    job=json.loads(r.read());last=None;deadline=time.monotonic()+360
    while time.monotonic()<deadline:
        _,job=jrequest('/api/v1/tms/orders/convert-document/jobs/'+job['id'],headers=auth)
        if job.get('progress')!=last:print(filename+': '+job['progress'],flush=True);last=job['progress']
        if job.get('error'):raise RuntimeError(job['error'])
        if job.get('orders') is not None:
            (root/(filename+'.review.json')).write_text(json.dumps(job))
            return job['orders']
        time.sleep(5)
    raise RuntimeError('Conversion still running: '+job['id'])
for filename,count in [('waylanders-article-sample.pdf',1),('Atlas.pdf',6)]:
    rows=convert(filename)
    assert len(rows)==count,(filename,len(rows))
    assert all(r['useArticleTerminalAccounts'] and not r.get('extractionError') and r['billToAccountId']=='ARTICLE' for r in rows)
    print('PASS '+filename+': '+str(count)+' Article orders extracted',flush=True)
    verified=[]
    for code,expected in [('JAX','ARTICLEJAX'),('TLH','ARTICLETLH'),('', '')]:
        drafts=copy.deepcopy(rows)
        for draft in drafts:draft['order']['terminalCode']=code;draft['order']['terminalId']=None
        _,resolved=jrequest('/api/v1/tms/orders/import/addresses',drafts,auth)
        for before,after in zip(drafts,resolved):
            assert after['shipperAccountId']==expected and after['billToAccountId']=='ARTICLE'
            assert after['order']['customer']==before['order']['customer']
            assert not any('unavailable' in x.lower() for x in after.get('addressLookupMessages',[]))
        verified.append({'terminal':code or '(blank)','shipperAccount':expected,'billToAccount':'ARTICLE','orders':len(resolved)})
    (root/(filename+'.checks.json')).write_text(json.dumps(verified))
    print('PASS '+filename+' branch selection, blank terminal, Bill To and consignee preservation: '+json.dumps(verified),flush=True)
print('PASS All published conversion and terminal-mapping checks. Review only; no real customer orders created.',flush=True)
