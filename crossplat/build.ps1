# Пересобирает три архива Метлы для macOS и Linux в ..\docs:
#   Metla-macOS-arm64.zip, Metla-macOS-x64.zip, Metla-Linux-x64.tar.gz
# Нужны: .NET SDK 7, Python 3 с Pillow. Запуск: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$docs = Join-Path (Split-Path $root -Parent) 'docs'
$pub = Join-Path $root 'out\publish'
$version = '1.0.0'
$env:SOURCE_DATE_EPOCH = '1767225600'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

if (Test-Path $pub) { Remove-Item -Recurse -Force $pub }

$common = @('-c', 'Release', '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishTrimmed=true', '-p:TrimMode=partial',
            '-p:DebugType=none', "-p:Version=$version", '--nologo', '-v', 'quiet')

foreach ($rid in @('osx-arm64', 'osx-x64', 'linux-x64', 'win-x64')) {
    Write-Host "== dotnet publish $rid"
    & dotnet publish (Join-Path $root 'Metla.csproj') -r $rid -o (Join-Path $pub $rid) @common
    if ($LASTEXITCODE -ne 0) { throw "publish $rid failed" }
}

# Общая логика (категории, правила безопасности, разборщики) проверяется на Windows-сборке того же кода
Write-Host '== selftest (win-x64)'
$out = & (Join-Path $pub 'win-x64\Metla.exe') --selftest | Out-String
if ($LASTEXITCODE -ne 0) { Write-Host $out; throw 'selftest failed' }
Write-Host ($out.Trim().Split("`n") | Select-Object -Last 1)

Write-Host '== pack'
& python (Join-Path $root 'pack\pack.py') $pub $docs $version
if ($LASTEXITCODE -ne 0) { throw 'pack failed' }

Get-ChildItem (Join-Path $docs 'Metla-macOS-*.zip'), (Join-Path $docs 'Metla-Linux-x64.tar.gz') |
    ForEach-Object { '{0,-28} {1,12:N0} bytes' -f $_.Name, $_.Length }
