$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Import-Module WebAdministration
$v=Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter "system.applicationHost/applicationPools/add[@name='IHubApp']/environmentVariables/add[@name='HUB_SECRETS']" -Name value
$cfg=([string]$v.Value)|ConvertFrom-Json
if(!$cfg){$cfg=[Environment]::GetEnvironmentVariable('HUB_SECRETS','Machine')|ConvertFrom-Json}
$parts=@{}
foreach($pair in $cfg.ConnectionStrings.DefaultConnection.Split(';')){if($pair -match '^\s*([^=]+)=(.*)$'){$parts[$matches[1].Trim()]=$matches[2].Trim()}}
$env:PGHOST=$parts.Server;if(!$env:PGHOST){$env:PGHOST=$parts.Host}
$env:PGUSER=$parts['User Id'];if(!$env:PGUSER){$env:PGUSER=$parts.Username}
$env:PGPASSWORD=$parts.Password;$env:PGDATABASE=$parts.Database;$env:PGCONNECT_TIMEOUT='5'
$sql=@"
BEGIN;
SELECT pg_advisory_xact_lock(hashtextextended('murrows-aurora-provision',0));
INSERT INTO clients(company_name,is_active,aurora_tenant_id)
SELECT 'Murrow''s Transfer',true,'59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0'
WHERE NOT EXISTS(SELECT 1 FROM clients WHERE aurora_tenant_id='59bd6e9d-0f28-4a9a-9667-65f4c8b5fea0' OR company_name ILIKE '%murrow%');
SELECT json_build_object('id',id,'name',company_name,'tenant',aurora_tenant_id,'active',is_active) FROM clients WHERE company_name ILIKE '%murrow%';
COMMIT;
SELECT json_build_object('hubUser',username,'auroraUser',aurora_user_id) FROM users WHERE aurora_user_id IS NOT NULL;
"@
& 'C:\Program Files\PostgreSQL\18\bin\psql.exe' -X -w -t -A -v ON_ERROR_STOP=1 -c $sql
if($LASTEXITCODE -ne 0){throw 'Hub client provision failed'}
