param([string]$Setup = "", [Guid]$RegistrationId = "895B1676-0138-44F6-9246-F3CBC8EE913E")
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
if(-not $Setup){$version=(Get-Content "$projectRoot/VERSION" -Raw).Trim();$Setup="$projectRoot/DIST/iPhoneAppManager_Setup_${version}_Windows_x64.exe"}
$testRoot = Join-Path $projectRoot ('.tools/installer-test/' + [Guid]::NewGuid().ToString('N'))
$target = [System.IO.Path]::GetFullPath((Join-Path $testRoot 'Program'))
if (-not $target.StartsWith($projectRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Test target escaped the workspace.' }
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{' + $RegistrationId.ToString().ToUpperInvariant() + '}_is1'
if (Test-Path -LiteralPath $uninstallKey) { throw 'An existing installation is registered. Test cancelled to preserve it.' }
New-Item -ItemType Directory -Force $testRoot | Out-Null
$setupPath = (Resolve-Path -LiteralPath $Setup).Path
$testGroupName = 'iPhone App Manager - installer test ' + [IO.Path]::GetFileName($testRoot)
$testGroup = Join-Path ([Environment]::GetFolderPath('Programs')) $testGroupName
$arguments = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-','/TASKS=',('/GROUP="' + $testGroupName + '"'),('/DIR="' + $target + '"'),('/LOG="' + (Join-Path $testRoot 'install.log') + '"'))
$setupProcess = Start-Process -FilePath $setupPath -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
if ($setupProcess.ExitCode -ne 0) { throw "Install exit code: $($setupProcess.ExitCode). Log: $testRoot" }
$registered = Get-ItemProperty -LiteralPath $uninstallKey
if ($registered.InstallLocation.TrimEnd('\') -ne $target.TrimEnd('\')) { throw 'Incorrect installation registration.' }
$release = Join-Path $projectRoot 'RELEASE'
$checkedFiles = 0
foreach ($file in Get-ChildItem -LiteralPath $release -File -Recurse) {
    $relative = [IO.Path]::GetRelativePath($release, $file.FullName)
    $installed = Join-Path $target $relative
    if (-not (Test-Path -LiteralPath $installed)) { throw "Missing installed file: $relative" }
    if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $installed).Hash) { throw "Installed hash mismatch: $relative" }
    $checkedFiles++
}
if (-not (Test-Path -LiteralPath (Join-Path $target 'unins000.exe'))) { throw 'Uninstaller is missing.' }
$links = @(Get-ChildItem -LiteralPath $testGroup -Filter '*.lnk')
if ($links.Count -ne 3) { throw 'Expected three Start menu shortcuts.' }
$shortcutReader = New-Object -ComObject WScript.Shell
$launchLink = $shortcutReader.CreateShortcut((Join-Path $testGroup 'iPhone App Manager.lnk'))
if ($launchLink.TargetPath -ne (Join-Path $target 'iPhoneAppManager.exe')) { throw 'Application shortcut has the wrong target.' }
$dataRoot = Join-Path $testRoot 'Data'
New-Item -ItemType Directory -Force $dataRoot | Out-Null
$marker = Join-Path $dataRoot 'preservation-marker.txt'
Set-Content -LiteralPath $marker -Value 'Installer preservation test; no user account data.'
$start = [Diagnostics.ProcessStartInfo]::new((Join-Path $target 'iPhoneAppManager.exe'))
$start.UseShellExecute = $false
$start.WorkingDirectory = $target
$start.Environment['IPHONE_APP_MANAGER_DATA'] = $dataRoot
$start.Environment.Remove('DOTNET_ROOT') | Out-Null
$start.Environment.Remove('DOTNET_ROOT_X64') | Out-Null
$appProcess = [Diagnostics.Process]::Start($start)
try {
    $ready = $appProcess.WaitForInputIdle(15000)
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $appProcess.Refresh()
        $window = $appProcess.MainWindowHandle
        if ($window -ne [IntPtr]::Zero -and (Test-Path -LiteralPath (Join-Path $dataRoot 'library.db'))) { break }
        Start-Sleep -Milliseconds 200
    } while (-not $appProcess.HasExited -and [DateTime]::UtcNow -lt $deadline)
    if (-not $ready -or $appProcess.HasExited -or $window -eq [IntPtr]::Zero -or -not (Test-Path -LiteralPath (Join-Path $dataRoot 'library.db'))) { throw 'Installed GUI did not create its window and isolated database.' }
} finally {
    if (-not $appProcess.HasExited) { $appProcess.Kill(); $appProcess.WaitForExit() }
    $appProcess.Dispose()
}
$uninstaller = Join-Path $target 'unins000.exe'
$uninstallArgs = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="' + (Join-Path $testRoot 'uninstall.log') + '"'))
$uninstallProcess = Start-Process -FilePath $uninstaller -ArgumentList $uninstallArgs -WindowStyle Hidden -Wait -PassThru
if ($uninstallProcess.ExitCode -ne 0) { throw "Uninstall exit code: $($uninstallProcess.ExitCode)" }
$deadline = [DateTime]::UtcNow.AddSeconds(15)
while ((Test-Path -LiteralPath (Join-Path $target 'iPhoneAppManager.exe')) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 200 }
if (Test-Path -LiteralPath (Join-Path $target 'iPhoneAppManager.exe')) { throw 'Uninstaller left the program executable.' }
if (Test-Path -LiteralPath $uninstallKey) { throw 'Uninstall registration was not removed.' }
if (Test-Path -LiteralPath $testGroup) { throw 'Test Start menu group was not removed.' }
if (-not (Test-Path -LiteralPath $marker)) { throw 'Uninstall deleted data outside the installation directory.' }
$result = [ordered]@{
    Timestamp = [DateTimeOffset]::Now.ToString('O')
    OS = [Runtime.InteropServices.RuntimeInformation]::OSDescription
    SetupSHA256 = (Get-FileHash -LiteralPath $setupPath).Hash
    InstallExitCode = $setupProcess.ExitCode
    PayloadFilesHashVerified = $checkedFiles
    InstalledGUIWindowAndDatabase = $true
    UninstallExitCode = $uninstallProcess.ExitCode
    RegistrationRemoved = $true
    ExternalDataPreserved = $true
    StartMenuShortcutsVerified = 3
    StartMenuGroupRemoved = $true
    DesktopShortcut = 'Optional desktop shortcut not exercised; empty /TASKS used.'
}
$result | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $testRoot 'result.json')
$result | ConvertTo-Json
Write-Output "Test evidence: $testRoot"


