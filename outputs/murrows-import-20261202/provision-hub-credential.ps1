$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Import-Module WebAdministration
$v=Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter "system.applicationHost/applicationPools/add[@name='IHubApp']/environmentVariables/add[@name='HUB_SECRETS']" -Name value
$cfg=([string]$v.Value)|ConvertFrom-Json
if(!$cfg){$cfg=[Environment]::GetEnvironmentVariable('HUB_SECRETS','Machine')|ConvertFrom-Json}
$new='{"Id": "aurora-murrows-doc-20261202", "Config": {"Enabled": true, "ClientId": 13, "ExpiresAtUtc": "2027-03-02T16:10:47.321678+00:00", "Scopes": ["documents:convert"], "SecretSha256": "1955F0771F077E326FB3925B0D46D4CEB6FCD9D5959EF5C2B740940BC39C42A0"}}' | ConvertFrom-Json
if(!$cfg.DocumentConversionServices.Credentials){throw 'Expected existing service credential section'}
$existing=@($cfg.DocumentConversionServices.Credentials.PSObject.Properties.Name)
if($existing -contains $new.Id){throw 'Credential already provisioned; inspect before retry'}
$backupName='murrows-document-config-20261202-'+(Get-Date -Format 'HHmmss')
Backup-WebConfiguration -Name $backupName
$cfg.DocumentConversionServices.Credentials | Add-Member -MemberType NoteProperty -Name $new.Id -Value $new.Config
$merged=$cfg|ConvertTo-Json -Depth 100 -Compress
$filter="system.applicationHost/applicationPools/add[@name='IHubApp']/environmentVariables/add[@name='HUB_SECRETS']"
if(!$v.Value){throw 'Expected app pool configuration override; refusing to create implicitly'}
Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $filter -Name value -Value $merged
$verify=(Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter $filter -Name value).Value | ConvertFrom-Json
if(@($verify.DocumentConversionServices.Credentials.PSObject.Properties.Name).Count -ne ($existing.Count+1)){throw 'Credential preservation check failed'}
Restart-WebAppPool -Name 'IHubApp'
[pscustomobject]@{CredentialId=$new.Id;ClientId=$new.Config.ClientId;PriorCredentialsPreserved=$existing.Count;AppPoolState=(Get-WebAppPoolState 'IHubApp').Value;IisBackup=$backupName}|ConvertTo-Json -Compress
