param([Parameter(Mandatory)][string]$OldDirectory,[Parameter(Mandatory)][string]$ExpectedOldVersion)
$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot/..").Path
$dotnet="$root/.tools/dotnet/dotnet.exe"
$env:DOTNET_ROOT=Split-Path $dotnet
$test=Join-Path $root ('.tools/stable-update-'+$ExpectedOldVersion+'/'+[Guid]::NewGuid().ToString('N'))
$target=Join-Path $test 'Program';$data=Join-Path $test 'Data';$work=Join-Path $data 'updates/test-run'
New-Item -ItemType Directory -Force $target,$work | Out-Null
foreach($name in @('iPhoneAppManager.exe','iPhoneAppManager.Updater.exe')){Copy-Item (Join-Path $OldDirectory $name) (Join-Path $target $name)}
if((Get-Item "$target/iPhoneAppManager.exe").VersionInfo.ProductVersion -ne $ExpectedOldVersion){throw 'Wrong legacy executable'}
& $dotnet "$root/.tools/stable030-data-check/ReleaseChecks.dll" seed $data
if($LASTEXITCODE){throw 'Profile seeding failed'}
Set-Content "$target/keep-user-data.txt" 'Must survive stable update'
Set-Content "$target/unins000.dat" 'Synthetic installer metadata must survive'
Copy-Item "$root/DIST/iPhoneAppManager_0.3.0_Windows_x64.zip" "$work/payload.zip"
Copy-Item "$root/DIST/update.json","$root/DIST/update.json.sig" $work
Copy-Item "$target/iPhoneAppManager.Updater.exe" "$work/iPhoneAppManager.Updater.exe"
$start=[Diagnostics.ProcessStartInfo]::new("$target/iPhoneAppManager.exe");$start.UseShellExecute=$false;$start.Environment['IPHONE_APP_MANAGER_DATA']=$data
$old=[Diagnostics.Process]::Start($start)
if(-not $old.WaitForInputIdle(15000)){throw 'Old GUI did not start'}
$readyDeadline=[DateTime]::UtcNow.AddSeconds(20)
do{$old.Refresh();if($old.MainWindowHandle -ne [IntPtr]::Zero){break};Start-Sleep -Milliseconds 200}while(-not $old.HasExited -and [DateTime]::UtcNow -lt $readyDeadline)
if($old.HasExited -or $old.MainWindowHandle -eq [IntPtr]::Zero){throw 'Old isolated GUI window not ready'}
Start-Sleep -Seconds 3
$old.Refresh()
$oldTicks=$old.StartTime.ToUniversalTime().Ticks
$helper=[Diagnostics.ProcessStartInfo]::new("$work/iPhoneAppManager.Updater.exe");$helper.UseShellExecute=$false;$helper.Environment['IPHONE_APP_MANAGER_DATA']=$data
foreach($a in @($work,$target,$old.Id.ToString(),$oldTicks.ToString())){$helper.ArgumentList.Add($a)}
$updater=[Diagnostics.Process]::Start($helper)
$closeDeadline=[DateTime]::UtcNow.AddSeconds(15)
do{$old.Refresh();if($old.HasExited){break};$old.CloseMainWindow() | Out-Null;Start-Sleep -Milliseconds 300}while([DateTime]::UtcNow -lt $closeDeadline)
if(-not $old.WaitForExit(1000)){throw 'Old isolated GUI refused normal close'}
$old.Dispose()
if(-not $updater.WaitForExit(60000)){throw "Original updater timeout: $test"}
if($updater.ExitCode){throw "Original updater failed: $test"}
$journal=Get-Content "$work/transaction.json" -Raw | ConvertFrom-Json
if($journal.State -ne 'Committed'){throw 'Stable update was not committed'}
if((Get-Content "$work/launch-ok.txt" -Raw).Trim() -ne '0.3.0'){throw 'Stable GUI did not acknowledge launch'}
if((Get-FileHash "$target/iPhoneAppManager.exe").Hash -ne (Get-FileHash "$root/RELEASE/iPhoneAppManager.exe").Hash){throw 'New GUI hash mismatch'}
$isolated=[IO.Path]::GetFullPath("$target/iPhoneAppManager.exe")
foreach($gui in (Get-Process | Where-Object {$_.Path -eq $isolated})){$gui.CloseMainWindow() | Out-Null;if(-not $gui.WaitForExit(15000)){throw 'New isolated GUI refused normal close'}}
& $dotnet "$root/.tools/stable030-data-check/ReleaseChecks.dll" check $data
if($LASTEXITCODE){throw 'User data preservation failed'}
if((Get-Content "$target/keep-user-data.txt" -Raw).Trim() -ne 'Must survive stable update'){throw 'Custom file lost'}
if((Get-Content "$target/unins000.dat" -Raw).Trim() -ne 'Synthetic installer metadata must survive'){throw 'Uninstaller metadata lost'}
[ordered]@{From=$ExpectedOldVersion;To='0.3.0';OriginalUpdater=(Get-Item "$work/iPhoneAppManager.Updater.exe").VersionInfo.ProductVersion;State=$journal.State;NewGuiAcknowledged=$true;PayloadHashMatched=$true;AccountsSettingsHistoryQueuePreserved=$true;CachedIpaAndDpapiSessionHashPreserved=$true;CustomFilesAndUninstallerPreserved=$true;BackupRetained=(Test-Path $journal.Backup)} | ConvertTo-Json | Tee-Object -FilePath "$test/result.json"
Write-Output "Evidence: $test"
