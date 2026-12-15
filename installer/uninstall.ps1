# Удаление «Метлы»: программа, ярлыки, расписание, пункт меню проводника. Карантин и настройки — по желанию.
$dest = Split-Path -Parent $MyInvocation.MyCommand.Path
$sh   = New-Object -ComObject WScript.Shell
$ru   = (Get-Culture).TwoLetterISOLanguageName -eq 'ru'
$title = if ($ru) { 'Удаление Метлы' } else { 'Uninstall Metla' }

if ($sh.Popup($(if ($ru) { 'Удалить Метлу с компьютера?' } else { 'Remove Metla from this computer?' }), 0, $title, 36) -ne 6) { exit }

Get-Process Metla -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest*" } | ForEach-Object { $_.Kill() }
schtasks.exe /delete /tn "Metla AutoClean" /f 2>$null | Out-Null
foreach ($k in 'HKCU:\Software\Classes\*\shell\MetlaScan', 'HKCU:\Software\Classes\Directory\shell\MetlaScan', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Metla') {
    Remove-Item -LiteralPath $k -Recurse -Force -ErrorAction SilentlyContinue
}
foreach ($dir in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('DesktopDirectory'))) {
    foreach ($n in 'Метла.lnk', 'Metla.lnk') { Remove-Item (Join-Path $dir $n) -Force -ErrorAction SilentlyContinue }
}

$data = Join-Path $env:LOCALAPPDATA 'Metla'
if (Test-Path $data) {
    $q = if ($ru) { "Удалить также настройки, историю и КАРАНТИН ($data)?`nФайлы из карантина будут удалены насовсем." } else { "Also delete settings, history and QUARANTINE ($data)?`nQuarantined files will be deleted permanently." }
    if ($sh.Popup($q, 0, $title, 292) -eq 6) { Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue }
}
Remove-Item -Path 'HKCU:\Software\Metla' -Recurse -Force -ErrorAction SilentlyContinue

# саму папку программы удаляем после выхода из скрипта
Start-Process cmd.exe -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$dest`"" -WindowStyle Hidden
$sh.Popup($(if ($ru) { 'Метла удалена.' } else { 'Metla has been removed.' }), 0, $title, 64) | Out-Null
