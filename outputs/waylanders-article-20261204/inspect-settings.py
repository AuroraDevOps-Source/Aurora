import json, subprocess

def sql(q):
    return subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode().strip()

print(sql("""SELECT json_build_object('id',t.id,'name',t.name,'settingsRevision',s.revision,
 'instructions',s.document_extraction_instructions,'rules',s.document_form_rules,
 'users',(SELECT json_agg(json_build_object('id',u."Id",'name',u."UserName")) FROM user_tenant ut JOIN "AspNetUsers" u ON u."Id"=ut.user_id WHERE ut.tenant_id=t.id))
 FROM tenant t LEFT JOIN tenant_settings s ON s.tenant_id=t.id WHERE lower(t.name) LIKE '%wayland%';"""))
print('MIGRATIONS',sql("SELECT scriptname FROM schemaversions WHERE scriptname LIKE '%0072%'"))
