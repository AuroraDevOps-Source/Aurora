import subprocess
q="""SELECT json_build_object('tenant',t.name,'host',s.nova->>'Host','database',s.nova->>'Database','source',s.nova->>'SourceKey')
FROM tenant t JOIN tenant_settings s ON s.tenant_id=t.id WHERE s.nova IS NOT NULL ORDER BY t.name;"""
print(subprocess.check_output(['docker','exec','-i','aurora-auth-db','psql','-XqAt','-U','postgres','-d','aurora','-v','ON_ERROR_STOP=1'],input=q.encode()).decode())
