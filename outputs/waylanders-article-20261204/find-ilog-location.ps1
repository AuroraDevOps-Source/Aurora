$ErrorActionPreference='Stop'
$roots=@('D:\db','D:\data','D:\databases','C:\db') | Where-Object {Test-Path -LiteralPath $_}
$matches=@(foreach($root in $roots){Get-ChildItem -LiteralPath $root -Directory | Where-Object {$_.Name -match 'log|wayland|^il'} | ForEach-Object { [pscustomobject]@{Directory=$_.FullName;Databases=@(Get-ChildItem -LiteralPath $_.FullName -File -Filter '*.FDB' | Select-Object -ExpandProperty Name)} }})
[pscustomobject]@{Computer=$env:COMPUTERNAME;Roots=$roots;Matches=$matches} | ConvertTo-Json -Depth 5
