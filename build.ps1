param([string]$Dotnet = "$PSScriptRoot/.tools/dotnet/dotnet.exe", [switch]$SkipTests, [switch]$Sign)
$ErrorActionPreference='Stop'
if(-not (Test-Path -LiteralPath $Dotnet)){throw 'Нужен .NET 10 SDK. Передайте путь к dotnet.exe через -Dotnet.'}
$Dotnet=(Resolve-Path -LiteralPath $Dotnet).Path
$env:DOTNET_CLI_HOME="$PSScriptRoot/.tools/dotnet-home"
$env:NUGET_PACKAGES="$PSScriptRoot/.tools/packages"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_ROOT=Split-Path -Parent $Dotnet
$version=(Get-Content -LiteralPath "$PSScriptRoot/VERSION" -Raw).Trim()
if($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-rc\.[1-9]\d*)?$'){throw 'Неверный VERSION'}
& $Dotnet restore "$PSScriptRoot/iPhoneAppManager.slnx"
if($LASTEXITCODE){throw 'Ошибка восстановления зависимостей'}
if(-not $SkipTests){& $Dotnet test "$PSScriptRoot/tests/App.Tests" -c Release --no-restore --logger "trx;LogFileName=tests.trx" --results-directory "$PSScriptRoot/test-results";if($LASTEXITCODE){throw 'Тесты завершились с ошибкой'}}
foreach($project in @('App.UI','App.Updater')) {
    & $Dotnet publish "$PSScriptRoot/src/$project" -c Release -r win-x64 --self-contained true -p:DebugType=None -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot/RELEASE"
    if($LASTEXITCODE){throw "Ошибка сборки $project"}
}
foreach($name in @('iPhoneAppManager.exe','iPhoneAppManager.Updater.exe')){
    if(-not(Test-Path -LiteralPath "$PSScriptRoot/RELEASE/$name")){throw "Нет $name"}
    $info=(Get-Item -LiteralPath "$PSScriptRoot/RELEASE/$name").VersionInfo
    $actual="$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
    if($actual -ne $version.Split('-')[0]){throw "Версия $name ($actual) не совпала с VERSION ($version)"}
}
New-Item -ItemType Directory -Force "$PSScriptRoot/RELEASE/components","$PSScriptRoot/RELEASE/resources","$PSScriptRoot/DIST" | Out-Null
Set-Content -LiteralPath "$PSScriptRoot/RELEASE/components/README_RU.txt" -Value 'USB-инструменты и ipatool подготавливаются самим приложением после проверки SHA-256. Закрытые компоненты Apple не включены.'
Copy-Item "$PSScriptRoot/resources/*" "$PSScriptRoot/RELEASE/resources" -Recurse -Force
Copy-Item "$PSScriptRoot/README_RU.txt","$PSScriptRoot/THIRD_PARTY_NOTICES.txt","$PSScriptRoot/TEST_REPORT.md" "$PSScriptRoot/RELEASE" -Force
Copy-Item "$PSScriptRoot/docs/HARDWARE_TESTS.md","$PSScriptRoot/docs/PRIVACY_RU.txt","$PSScriptRoot/docs/UPDATES.md","$PSScriptRoot/RESEARCH.md","$PSScriptRoot/ARCHITECTURE.md" "$PSScriptRoot/RELEASE/resources" -Force
$archive="$PSScriptRoot/DIST/iPhoneAppManager_${version}_Windows_x64.zip"
Compress-Archive -Path "$PSScriptRoot/RELEASE/*" -DestinationPath $archive -Force
$hash=Get-FileHash -LiteralPath $archive -Algorithm SHA256
Set-Content -LiteralPath "$archive.sha256" -Value ($hash.Hash+'  '+(Split-Path -Leaf $archive))
if($Sign){& $Dotnet run --project "$PSScriptRoot/tools/ReleaseTool" -c Release -- sign $archive "$PSScriptRoot/DIST";if($LASTEXITCODE){throw 'Ошибка подписи обновления'}}
Get-Item -LiteralPath $archive | Select-Object Name,Length
