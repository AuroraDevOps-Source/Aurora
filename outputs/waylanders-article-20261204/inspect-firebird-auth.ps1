$ErrorActionPreference='Stop'
$result=@(Get-CimInstance Win32_Service | Where-Object {$_.Name -match '^FirebirdServer'} | ForEach-Object {
    $service=$_
    $binary=if($service.PathName -match '^"([^"]+)"'){$Matches[1]}else{($service.PathName -split ' ')[0]}
    $folder=Split-Path -Parent $binary
    $config=Join-Path $folder 'firebird.conf'
    if(!(Test-Path -LiteralPath $config)){$folder=Split-Path -Parent $folder;$config=Join-Path $folder 'firebird.conf'}
    $aliases=Join-Path $folder 'databases.conf'
    [pscustomobject]@{Name=$service.Name;Path=$binary;Version=(Get-Item -LiteralPath $binary).VersionInfo.FileVersion;Config=$config;Settings=@(Get-Content -LiteralPath $config | Where-Object {$_ -match '^\s*(AuthServer|AuthClient|UserManager|WireCrypt|SecurityDatabase|ServerMode|RemoteServicePort)\s*='});DatabaseAliases=@(if(Test-Path -LiteralPath $aliases){Get-Content -LiteralPath $aliases | Where-Object {$_ -match '(?i)ilog|wayl|article|AuthServer|AuthClient|UserManager|WireCrypt|SecurityDatabase'}});HasIsql=Test-Path -LiteralPath (Join-Path $folder 'isql.exe')}
})
$result | ConvertTo-Json -Depth 4
