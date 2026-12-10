$ErrorActionPreference='Stop'
Write-Output "Computer: $env:COMPUTERNAME"
Get-Item -LiteralPath 'D:\db\ilog\OPERATIONS.FDB' | Select-Object FullName,Length,LastWriteTime | ConvertTo-Json -Compress
Get-CimInstance Win32_Service | Where-Object {$_.Name -match '^FirebirdServer'} | Select-Object Name,State,ProcessId | ConvertTo-Json -Compress
Get-NetTCPConnection -State Listen | Where-Object {$_.LocalPort -in 3050,3051} | Select-Object LocalAddress,LocalPort,OwningProcess | ConvertTo-Json -Compress
$ErrorActionPreference='Continue'
@'
SET LIST ON;
SELECT CURRENT_USER AS CONNECTED_USER, RDB$GET_CONTEXT('SYSTEM','ENGINE_VERSION') AS ENGINE_VERSION FROM RDB$DATABASE;
SELECT SEC$USER_NAME,SEC$PLUGIN,SEC$ACTIVE,SEC$ADMIN FROM SEC$USERS;
QUIT;
'@ | & 'C:\Program Files\Firebird\Firebird_5_0\isql.exe' -bail -q -user SYSDBA 'D:\db\ilog\OPERATIONS.FDB' 2>&1 | ForEach-Object {"$_"}
exit $LASTEXITCODE
