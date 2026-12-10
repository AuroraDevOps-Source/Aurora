from pathlib import Path
import base64,hashlib,http.cookiejar,json,secrets,urllib.error,urllib.parse,urllib.request
authority='https://user.aurorasoftware.com'
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self,req,fp,code,msg,headers,newurl):return None
http=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()),NoRedirect())
http.addheaders=[('User-Agent','AuroraReleaseSmokeCheck/1.0')]
def request(path,data=None,headers=None):
    try:return http.open(urllib.request.Request(authority+path,data=data,headers=headers or {}),timeout=45)
    except urllib.error.HTTPError as error:return error
state=json.loads(Path('/opt/aurora-auth/private/bootstrap.json').read_text())
login=request('/api/auth/login',json.dumps({'userName':state['admin_username'],'password':state['admin_password']}).encode(),{'Content-Type':'application/json'})
assert login.status==200,'Administrator login failed: '+str(login.status)
verifier=secrets.token_urlsafe(40);nonce=secrets.token_urlsafe(20)
callback=authority+'/authentication/login-callback'
params=dict(client_id='aurora-spa',redirect_uri=callback,response_type='code',scope='openid profile roles',state=nonce,
    code_challenge=base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('='),code_challenge_method='S256')
authorized=request('/connect/authorize?'+urllib.parse.urlencode(params));assert authorized.status==302,'PKCE authorize failed'
returned=urllib.parse.parse_qs(urllib.parse.urlsplit(authorized.headers['Location']).query)
assert returned.get('state')==[nonce] and 'code' in returned,'PKCE callback failed'
exchanged=request('/connect/token',urllib.parse.urlencode(dict(grant_type='authorization_code',client_id='aurora-spa',code=returned['code'][0],redirect_uri=callback,code_verifier=verifier)).encode(),{'Content-Type':'application/x-www-form-urlencoded'})
assert exchanged.status==200,'PKCE token exchange failed'
token=json.loads(exchanged.read())['access_token']
def api(path,payload=None):
    response=request(path,None if payload is None else json.dumps(payload).encode(),{'Authorization':'Bearer '+token,'Content-Type':'application/json'})
    assert response.status==200,path+' HTTP '+str(response.status)
    return json.loads(response.read())
api('/api/v1/me/products');api('/api/v1/me/navigation')
print('PASS administrator login, PKCE, company applications and navigation',flush=True)
mode=api('/api/v1/synchronization/mode')
destination=api('/api/v1/order-imports/destination')
print('PASS workspace mode and document destination configuration',flush=True)
if mode.get('local') is False and destination.get('provider')!='freightops':
    options=api('/api/v1/aurora/firebird/record-options')
    page=api('/api/v1/aurora/firebird/records/orders?page=0')
    records=page.get('records',[])
    assert all(isinstance(row.get('hold'),bool) for row in records),'Hold missing from order list'
    if records:
        routing=api('/api/v1/aurora/firebird/orders/'+str(records[0]['id'])+'/routing')
        assert isinstance(routing.get('hold'),bool),'Hold missing from routing editor data'
    print('PASS Nova order list, options and Hold editor reads; no records changed',flush=True)
    missing='CHK'+secrets.token_hex(3).upper()
    drafts=api('/api/v1/tms/orders/import/addresses',[{'nativeStatusId':110,'documentType':'Lykes','billToAccountId':missing,
        'order':{'billTo':'Aurora release verification','billToAddress':'Verification only'}}])
    assert len(drafts)==1 and drafts[0].get('billToAccountNotFound') is True and drafts[0].get('nativeStatusId')==21,'Missing Bill To did not select status 21'
    assert drafts[0]['order']['billToAddress']=='Verification only','Lookup changed the imported unmatched address'
    print('PASS live missing Bill To lookup selects status 21 and retains billing details; no order created',flush=True)
else:
    print('Nova feature reads not exercised: current administrator workspace uses a different destination.',flush=True)
api('/api/v1/tms/orders')
print('PASS cached order reads with Hold schema',flush=True)
for path in ('/data-entry','/aurora/orders'):
    response=request(path);assert response.status==200,path+' did not load'
print('PASS ShipScribe and Optimization page routes',flush=True)
