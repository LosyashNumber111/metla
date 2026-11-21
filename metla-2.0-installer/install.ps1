# Установщик «Метлы»: ставит программу для текущего пользователя (без прав администратора).
$ErrorActionPreference = 'Stop'
$src  = Split-Path -Parent $MyInvocation.MyCommand.Path
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Metla'
$sh   = New-Object -ComObject WScript.Shell
$ru   = (Get-Culture).TwoLetterISOLanguageName -eq 'ru'
function Msg($ruText, $enText, $type = 64) { $sh.Popup($(if ($ru) { $ruText } else { $enText }), 0, $(if ($ru) { 'Установка Метлы' } else { 'Metla Setup' }), $type) }

try {
    # .NET Desktop Runtime 7+ (Метла собрана как framework-dependent)
    $hasRuntime = $false
    $key = 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App'
    if (Test-Path $key) { $hasRuntime = @((Get-Item $key).Property | Where-Object { [int]($_.Split('.')[0]) -ge 7 }).Count -gt 0 }
    if (-not $hasRuntime) {
        $r = Msg "Для работы нужен .NET Desktop Runtime 8 (бесплатно, от Microsoft).`nОткрыть страницу загрузки? Установка Метлы продолжится." "Metla needs .NET Desktop Runtime 8 (free, by Microsoft).`nOpen the download page? Setup will continue." 36
        if ($r -eq 6) { Start-Process 'https://dotnet.microsoft.com/download/dotnet/8.0' }
    }

    # если Метла запущена (обновление) — закрываем
    Get-Process Metla -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | ForEach-Object { $_.CloseMainWindow() | Out-Null; Start-Sleep 2; if (!$_.HasExited) { $_.Kill() } }

    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    Copy-Item (Join-Path $src 'Metla.exe') $dest -Force
    Copy-Item (Join-Path $src 'uninstall.ps1') $dest -Force
    $exe = Join-Path $dest 'Metla.exe'

    # ярлыки: меню «Пуск» и рабочий стол
    foreach ($dir in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('DesktopDirectory'))) {
        $lnk = $sh.CreateShortcut((Join-Path $dir $(if ($ru) { 'Метла.lnk' } else { 'Metla.lnk' })))
        $lnk.TargetPath = $exe; $lnk.WorkingDirectory = $dest; $lnk.IconLocation = "$exe,0"; $lnk.Description = 'Metla'; $lnk.Save()
    }

    # запись в «Приложения» Windows
    $u = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Metla'
    New-Item -Path $u -Force | Out-Null
    $ver = (Get-Item $exe).VersionInfo.ProductVersion
    $props = @{
        DisplayName = $(if ($ru) { 'Метла — уборка и защита диска' } else { 'Metla — disk cleanup & protection' })
        DisplayVersion = $ver; Publisher = 'Metla'; DisplayIcon = "$exe,0"; InstallLocation = $dest
        UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$dest\uninstall.ps1`""
        InstallDate = (Get-Date -Format 'yyyyMMdd')
    }
    foreach ($k in $props.Keys) { Set-ItemProperty -Path $u -Name $k -Value $props[$k] }
    Set-ItemProperty -Path $u -Name EstimatedSize -Value ([int]((Get-Item $exe).Length / 1KB)) -Type DWord
    Set-ItemProperty -Path $u -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $u -Name NoRepair -Value 1 -Type DWord

    $r = Msg "Метла установлена.`nЗапустить сейчас?" "Metla is installed.`nLaunch it now?" 36
    if ($r -eq 6) { Start-Process $exe }
}
catch {
    Msg "Установка не удалась:`n$($_.Exception.Message)" "Setup failed:`n$($_.Exception.Message)" 16 | Out-Null
    exit 1
}
