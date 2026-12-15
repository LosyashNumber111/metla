# Публикация: репозиторий на GitHub + релиз со всеми сборками.
# Запуск: powershell -ExecutionPolicy Bypass -File installer\release.ps1 [-Tag v3.0.0]
param([string]$Tag = "v3.0.0", [string]$Repo = "metla")
$ErrorActionPreference = "Stop"
$gh = "C:\Program Files\GitHub CLI\gh.exe"
Set-Location (Split-Path $PSScriptRoot)

# репозиторий создаётся один раз; дальше просто push
if (-not (git remote 2>$null)) {
    & $gh repo create $Repo --public --source . --description "Метла — бесплатная очистка и защита диска для Windows, macOS, Linux и Android" --homepage "https://metla-cleaners.web.app" --push
} else { git push -u origin HEAD }

# Android ставится из APK напрямую; остальные — архивы
Copy-Item android\out\Metla-Android.apk "$env:TEMP\Metla-Android.apk" -Force
$assets = @("Metla-Setup.exe", "docs\Metla-Setup.zip", "$env:TEMP\Metla-Android.apk",
            "docs\Metla-macOS-arm64.zip", "docs\Metla-macOS-x64.zip", "docs\Metla-Linux-x64.tar.gz") | Where-Object { Test-Path $_ }
$notes = @"
Метла 3.0 — Windows, Android, macOS и Linux.

- **Windows:** Metla-Setup.exe (или Metla-Setup.zip). Нужен .NET Desktop Runtime 8.
- **Android 8+:** Metla-Android.apk — откройте на телефоне и разрешите установку из этого источника.
- **macOS 11+:** Metla-macOS-arm64.zip (Apple Silicon) или Metla-macOS-x64.zip (Intel). Первый запуск: правый щелчок → Открыть.
- **Linux x64:** Metla-Linux-x64.tar.gz — распакуйте и запустите install.sh.

Сайт: https://metla-cleaners.web.app · Поддержать автора: https://dalink.to/dokkitheone
"@
& $gh release create $Tag @assets --title "Метла 3.0" --notes $notes
& $gh release view $Tag --json url,assets --jq '.url, (.assets[] | .name + "  " + .url)'
