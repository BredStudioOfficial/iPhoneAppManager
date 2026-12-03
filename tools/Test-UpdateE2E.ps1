param([string]$Dotnet="$PSScriptRoot/../.tools/dotnet/dotnet.exe")
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/..").Path
$version=(Get-Content "$root/VERSION" -Raw).Trim()
$test=Join-Path $root ('.tools/update-e2e/'+[Guid]::NewGuid().ToString('N'))
$target=Join-Path $test 'Program';$data=Join-Path $test 'Data';$work=Join-Path $data 'updates/test-run'
New-Item -ItemType Directory -Force $target,$work | Out-Null
Copy-Item "$root/.tools/update-e2e/old/iPhoneAppManager.exe" "$target/iPhoneAppManager.exe"
Set-Content "$target/keep-user-data.txt" 'Must survive update'
Set-Content "$data/preservation-marker.txt" 'Old profile must survive update'
Copy-Item "$root/DIST/iPhoneAppManager_${version}_Windows_x64.zip" "$work/payload.zip"
Copy-Item "$root/DIST/update.json","$root/DIST/update.json.sig" $work
Copy-Item "$root/RELEASE/iPhoneAppManager.Updater.exe" $work
$start=[Diagnostics.ProcessStartInfo]::new("$target/iPhoneAppManager.exe");$start.UseShellExecute=$false;$start.Environment['IPHONE_APP_MANAGER_DATA']=$data
$old=[Diagnostics.Process]::Start($start);$old.WaitForInputIdle(15000) | Out-Null
$oldTicks=$old.StartTime.ToUniversalTime().Ticks
$helper=[Diagnostics.ProcessStartInfo]::new("$work/iPhoneAppManager.Updater.exe");$helper.UseShellExecute=$false;$helper.Environment['IPHONE_APP_MANAGER_DATA']=$data
foreach($a in @($work,$target,$old.Id.ToString(),$oldTicks.ToString())){$helper.ArgumentList.Add($a)}
$updater=[Diagnostics.Process]::Start($helper)
# This is our isolated process with no accounts, device or install operation.
$old.Kill();$old.WaitForExit();$old.Dispose()
if(-not $updater.WaitForExit(60000)){throw "Updater timed out: $test"}
if($updater.ExitCode){throw "Updater failed: $test"}
$journal=Get-Content "$work/transaction.json" -Raw | ConvertFrom-Json
if($journal.State -ne 'Committed'){throw 'Update was not committed'}
if((Get-Content "$work/launch-ok.txt" -Raw).Trim() -ne $version){throw 'New GUI did not acknowledge the version'}
if((Get-FileHash "$target/iPhoneAppManager.exe").Hash -ne (Get-FileHash "$root/RELEASE/iPhoneAppManager.exe").Hash){throw 'Updated executable differs'}
if((Get-Content "$target/keep-user-data.txt" -Raw).Trim() -ne 'Must survive update'){throw 'User data was lost'}
if((Get-Content "$data/preservation-marker.txt" -Raw).Trim() -ne 'Old profile must survive update'){throw 'Profile marker was lost'}
$absoluteExe=[IO.Path]::GetFullPath("$target/iPhoneAppManager.exe")
Get-Process | Where-Object { $_.Path -eq $absoluteExe } | Stop-Process
[ordered]@{Version=$version;State=$journal.State;NewGuiAcknowledged=$true;PayloadHashMatched=$true;UserDataPreserved=$true;BackupRetained=(Test-Path $journal.Backup)} | ConvertTo-Json | Tee-Object -FilePath "$test/result.json"
Write-Output "Evidence: $test"
