# Сборка Metla-Setup.exe: это сама Метла под другим именем — при запуске как Metla-Setup*.exe она ставит себя
# (см. src\Core\Setup.cs). Без IExpress и PowerShell-скриптов: на такие обёртки срабатывают эвристики антивирусов.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
dotnet publish (Join-Path $root 'src') -c Release -o (Join-Path $root 'app') -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

$setup = Join-Path $root 'Metla-Setup.exe'
Copy-Item (Join-Path $root 'app\Metla.exe') $setup -Force
$zip = Join-Path $root 'docs\Metla-Setup.zip'
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path $setup -DestinationPath $zip
Get-Item $setup, $zip | Select-Object Name, Length, @{n = 'SHA256'; e = { (Get-FileHash $_.FullName).Hash.ToLower() } }
