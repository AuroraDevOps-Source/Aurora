$ErrorActionPreference='Stop'
$p=New-Object Diagnostics.Process
$p.StartInfo.FileName='C:\Program Files\Firebird\Firebird_5_0\isql.exe'
$p.StartInfo.Arguments='-bail -q "localhost/3050:D:\db\ilog\OPERATIONS.FDB"'
$p.StartInfo.UseShellExecute=$false
$p.StartInfo.CreateNoWindow=$true
$p.StartInfo.RedirectStandardInput=$true
$p.StartInfo.RedirectStandardOutput=$true
$p.StartInfo.RedirectStandardError=$true
$p.StartInfo.EnvironmentVariables['ISC_USER']=$novaCredential.UserName
$p.StartInfo.EnvironmentVariables['ISC_PASSWORD']=$novaCredential.Password
$null=$p.Start()
$p.StandardInput.WriteLine(@'
SET LIST ON;
SELECT CURRENT_USER AS CONNECTED_USER, MON$AUTH_METHOD FROM MON$ATTACHMENTS WHERE MON$ATTACHMENT_ID=CURRENT_CONNECTION;
SELECT SEC$USER_NAME, SEC$PLUGIN,SEC$ACTIVE,SEC$ADMIN FROM SEC$USERS WHERE SEC$USER_NAME=CURRENT_USER;
SELECT TRIM(RF.RDB$FIELD_NAME) AS FIELD_NAME, TRIM(CS.RDB$CHARACTER_SET_NAME) AS CHARSET FROM RDB$RELATION_FIELDS RF JOIN RDB$FIELDS F ON F.RDB$FIELD_NAME=RF.RDB$FIELD_SOURCE LEFT JOIN RDB$CHARACTER_SETS CS ON CS.RDB$CHARACTER_SET_ID=F.RDB$CHARACTER_SET_ID WHERE RF.RDB$RELATION_NAME='ACCOUNT' AND RF.RDB$FIELD_NAME IN ('AC_NAME','AC_CUST','AC_ADDR1','AC_CITY');
SELECT AC_CUST AS Code, AC_NAME AS Name, AC_ADDR1 AS Address, AC_ADDR2 AS Address2, AC_ADDR3 AS Address3, AC_CITY AS City, AC_STATE AS State, AC_ZIP AS Zip, AC_COUNTRY_CD AS Country, AC_LATITUDE AS Latitude, AC_LONGITUDE AS Longitude FROM ACCOUNT WHERE AC_CUST IN ('ARTICLE','ARTICLEJAX','ARTICLETLH');
QUIT;
'@)
$p.StandardInput.Close()
$output=$p.StandardOutput.ReadToEnd();$errors=$p.StandardError.ReadToEnd();$p.WaitForExit()
Write-Output $output
Write-Output $errors
exit $p.ExitCode
