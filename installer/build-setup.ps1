# Сборка Metla-Setup.exe: публикует программу и упаковывает её встроенным в Windows IExpress.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1
$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$stage = Join-Path $env:SystemDrive 'MetlaBuild'   # IExpress не любит кириллицу в путях
dotnet publish (Join-Path $root 'src') -c Release -o (Join-Path $root 'app') -v q -nologo
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $root 'app\Metla.exe') $stage
foreach ($f in 'install.ps1', 'uninstall.ps1') {
    # PowerShell 5.1 понимает UTF-8 только с BOM
    $text = Get-Content (Join-Path $root "installer\$f") -Raw -Encoding UTF8
    [IO.File]::WriteAllText((Join-Path $stage $f), $text, (New-Object Text.UTF8Encoding($true)))
}
Set-Content (Join-Path $stage 'install.cmd') '@powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0install.ps1"' -Encoding ASCII

$target = Join-Path $stage 'Metla-Setup.exe'
@"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=1
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=%InstallPrompt%
DisplayLicense=%DisplayLicense%
FinishMessage=%FinishMessage%
TargetName=%TargetName%
FriendlyName=%FriendlyName%
AppLaunched=%AppLaunched%
PostInstallCmd=%PostInstallCmd%
AdminQuietInstCmd=%AdminQuietInstCmd%
UserQuietInstCmd=%UserQuietInstCmd%
SourceFiles=SourceFiles
[Strings]
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$target
FriendlyName=Metla Setup
AppLaunched=cmd.exe /c install.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
FILE0="Metla.exe"
FILE1="install.ps1"
FILE2="uninstall.ps1"
FILE3="install.cmd"
[SourceFiles]
SourceFiles0=$stage\
[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=
%FILE3%=
"@ | Set-Content (Join-Path $stage 'setup.sed') -Encoding ASCII

Start-Process "$env:WINDIR\System32\iexpress.exe" -ArgumentList '/N', '/Q', (Join-Path $stage 'setup.sed') -Wait
if (-not (Test-Path $target)) { throw 'IExpress did not produce Metla-Setup.exe' }
Copy-Item $target (Join-Path $root 'Metla-Setup.exe') -Force
Remove-Item $stage -Recurse -Force
Get-Item (Join-Path $root 'Metla-Setup.exe') | Select-Object FullName, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 2) } }
