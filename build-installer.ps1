param([string]$Iscc = "$PSScriptRoot/.tools/InnoSetup/ISCC.exe")
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Iscc)) { throw 'Укажите путь к ISCC.exe (Inno Setup 6.7.4) через -Iscc.' }
foreach ($file in @('iPhoneAppManager.exe','README_RU.txt','TEST_REPORT.md','THIRD_PARTY_NOTICES.txt','resources/tools-lock.json')) {
    if (-not (Test-Path -LiteralPath (Join-Path "$PSScriptRoot/RELEASE" $file))) { throw "Неполная RELEASE: отсутствует $file" }
}
$numericVersion=(Get-Content "$PSScriptRoot/VERSION" -Raw).Trim().Split('-')[0]
& $Iscc "/DAppNumericVersion=$numericVersion" "$PSScriptRoot/installer/iPhoneAppManager.iss"
if ($LASTEXITCODE) { throw "Ошибка компилятора Inno Setup: $LASTEXITCODE" }
$version=(Get-Content "$PSScriptRoot/VERSION" -Raw).Trim()
$setup = Join-Path $PSScriptRoot "DIST/iPhoneAppManager_Setup_${version}_Windows_x64.exe"
$hash = Get-FileHash -LiteralPath $setup -Algorithm SHA256
Set-Content -LiteralPath "$setup.sha256" -Value ($hash.Hash + '  ' + (Split-Path -Leaf $setup))
Get-Item -LiteralPath $setup | Select-Object Name,Length

