$ErrorActionPreference='Stop'
$matches=@(if(Test-Path -LiteralPath 'D:\db'){Get-ChildItem -LiteralPath 'D:\db' -Force | Where-Object {$_.Name -match 'log|wayl|article'} | Select-Object Name,FullName,PSIsContainer})
$aliases=@(Get-CimInstance Win32_Service | Where-Object {$_.Name -match 'Firebird' -and $_.PathName} | ForEach-Object {
    $executable=if($_.PathName -match '^"([^"]+)"'){$matches[1]}else{($_.PathName -split ' ')[0]}
    $folder=Split-Path -Parent $executable
    foreach($config in @('databases.conf','aliases.conf')){
        $file=Join-Path $folder $config
        if(Test-Path -LiteralPath $file){Get-Content -LiteralPath $file | Where-Object {$_ -notmatch '^\s*#' -and $_ -match '(?i)ilog|wayl|article'}}
    }
})
[pscustomobject]@{Computer=$env:COMPUTERNAME;MatchingEntries=$matches;MatchingAliases=$aliases} | ConvertTo-Json -Depth 4
