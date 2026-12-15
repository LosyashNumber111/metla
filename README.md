# Метла / Metla

Уборка и защита диска для Windows 10/11. Disk cleanup and protection for Windows 10/11.

**RU** · Очистка кэшей и временных файлов, анализ занятого места, поиск дубликатов, список давно не используемых программ и дополнительная антивирусная проверка поверх Защитника Windows (через AMSI): автозагрузка, службы, процессы, перехваты запуска, hosts, архивы, карантин. Тёмная и светлая тема, русский и английский язык.

**EN** · Cache and temp-file cleanup, disk usage analysis, duplicate finder, list of long-unused programs and an extra antivirus layer on top of Windows Defender (via AMSI): startup, services, processes, launch hijacks, hosts, archives, quarantine. Dark and light theme, Russian and English UI.

## Установка / Install

Скачайте `Metla-Setup.exe` в разделе **Releases** и запустите. Права администратора не нужны.
Требуется [.NET Desktop Runtime 8](https://dotnet.microsoft.com/download/dotnet/8.0) (установщик подскажет).

Download `Metla-Setup.exe` from **Releases** and run it. No admin rights needed.
Requires [.NET Desktop Runtime 8](https://dotnet.microsoft.com/download/dotnet/8.0) (the installer will tell you).

## Сборка / Build

```
dotnet build src -c Release
powershell -ExecutionPolicy Bypass -File installer\build-setup.ps1   # → Metla-Setup.exe
```

Нужен .NET SDK 7 или новее. Requires .NET SDK 7+.

## Безопасность / Safety

Метла удаляет только кэши и временные файлы; системные папки, профиль, документы, сохранения игр и миры Minecraft защищены. Своих вирусных баз нет — файлы проверяет движок, установленный в Windows.

Metla deletes only caches and temporary files; system folders, the user profile, documents, game saves and Minecraft worlds are protected. It has no virus database of its own — files are scanned by the engine installed in Windows.
