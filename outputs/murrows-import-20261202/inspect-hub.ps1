$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Import-Module WebAdministration
$v=Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter "system.applicationHost/applicationPools/add[@name='IHubApp']/environmentVariables/add[@name='HUB_SECRETS']" -Name value
$cfg=([string]$v.Value)|ConvertFrom-Json
if(!$cfg){$cfg=[Environment]::GetEnvironmentVariable('HUB_SECRETS','Machine')|ConvertFrom-Json}
$cfg.DocumentConversionServices.Credentials.PSObject.Properties | ForEach-Object { [pscustomobject]@{Id=$_.Name;ClientId=$_.Value.ClientId;Enabled=$_.Value.Enabled;Expires=$_.Value.ExpiresAtUtc} } | ConvertTo-Json -Compress
$parts=@{}
foreach($pair in $cfg.ConnectionStrings.DefaultConnection.Split(';')){if($pair -match '^\s*([^=]+)=(.*)$'){$parts[$matches[1].Trim()]=$matches[2].Trim()}}
$env:PGHOST=$parts.Server;if(!$env:PGHOST){$env:PGHOST=$parts.Host}
$env:PGUSER=$parts['User Id'];if(!$env:PGUSER){$env:PGUSER=$parts.Username}
$env:PGPASSWORD=$parts.Password;$env:PGDATABASE=$parts.Database;$env:PGCONNECT_TIMEOUT='5'
& 'C:\Program Files\PostgreSQL\18\bin\psql.exe' -X -w -t -A -v ON_ERROR_STOP=1 -c "SELECT id,company_name,is_active FROM clients WHERE company_name ILIKE '%murrow%';"
if($LASTEXITCODE -ne 0){throw 'Hub client inspection failed'}
