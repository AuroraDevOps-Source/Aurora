$ErrorActionPreference='Stop'
$services=Get-CimInstance Win32_Service | Where-Object {$_.Name -match 'Firebird|Interbase' -or $_.PathName -match 'firebird|fbserver|fb_inet_server'}
$pids=@($services.ProcessId | Where-Object {$_ -gt 0})
$listeners=Get-NetTCPConnection -State Listen | Where-Object {$_.LocalPort -eq 3050 -or $_.OwningProcess -in $pids} | Select-Object LocalAddress,LocalPort,OwningProcess
$rules=Get-NetFirewallRule -PolicyStore ActiveStore | Where-Object {$_.DisplayName -match 'Firebird|Interbase|Nova|3050'} | ForEach-Object {
    $rule=$_; $port=$rule | Get-NetFirewallPortFilter; $address=$rule | Get-NetFirewallAddressFilter
    [pscustomobject]@{Name=$rule.Name;DisplayName=$rule.DisplayName;Enabled=$rule.Enabled.ToString();Action=$rule.Action.ToString();Direction=$rule.Direction.ToString();Profile=$rule.Profile.ToString();Protocol=$port.Protocol;LocalPort=$port.LocalPort;RemoteAddress=$address.RemoteAddress}
}
[pscustomobject]@{Computer=$env:COMPUTERNAME;DatabaseExists=Test-Path -LiteralPath 'D:\db\ilog\OPERATIONS.FDB';Services=@($services|Select-Object Name,State,StartMode,ProcessId,PathName);Listeners=@($listeners);Firewall=@($rules);NetworkProfiles=@(Get-NetConnectionProfile|Select-Object InterfaceAlias,NetworkCategory)} | ConvertTo-Json -Depth 6
