from pathlib import Path
import json,paramiko,psycopg
profile=Path('C:/Users/Bryan')
c=paramiko.SSHClient();c.load_host_keys(str(profile/'.ssh/known_hosts_freightops'));c.set_missing_host_key_policy(paramiko.RejectPolicy())
c.connect('172.23.0.12',port=61223,username='root',key_filename=str(profile/'.ssh/id_ed25519_freightops_publish'),look_for_keys=False,allow_agent=False,timeout=15)
try:
 i,o,e=c.exec_command('docker inspect fo-api-covan');info=json.loads(o.read())[0]
 env=dict(x.split('=',1) for x in info['Config']['Env'] if '=' in x)
finally:c.close()
parts={k.strip().lower():v.strip() for k,v in (x.split('=',1) for x in env['ConnectionStrings__AuthConnection'].split(';') if '=' in x)}
with psycopg.connect(host=parts.get('host',parts.get('server')),port=int(parts.get('port',5432)),dbname=parts.get('database'),user=parts.get('username',parts.get('user id')),password=parts.get('password'),connect_timeout=10) as db:
 db.execute('SET TRANSACTION READ ONLY')
 print(json.dumps({'database':parts.get('database'),'accountMatches':db.execute('''SELECT u."Id",u."UserName",u."Email",u."AuroraUserId",u."HomeTerminal",array_agg(r."Name") FROM "AspNetUsers" u LEFT JOIN "AspNetUserRoles" ur ON ur."UserId"=u."Id" LEFT JOIN "AspNetRoles" r ON r."Id"=ur."RoleId" WHERE lower(u."UserName") IN ('bbatts','bryan','bryanbatts','mskinnell') OR lower(u."Email") LIKE 'bbatts@%' GROUP BY u."Id"''').fetchall()},default=str))
