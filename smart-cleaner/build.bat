@echo off
chcp 65001 >nul
cd /d "%~dp0"
echo === Smart Cleaner: сборка EXE ===
python -m pip install --upgrade pyinstaller || goto :err
python -c "import smart_cleaner as s; s.write_ico('icon.ico')" || goto :err
python -m PyInstaller --noconfirm --clean --onefile --windowed --name SmartCleaner --icon icon.ico smart_cleaner.py || goto :err
copy /y dist\SmartCleaner.exe SmartCleaner.exe >nul
rmdir /s /q build 2>nul
del /q SmartCleaner.spec 2>nul
echo.
echo Готово: %~dp0SmartCleaner.exe
pause
exit /b 0
:err
echo ОШИБКА сборки
pause
exit /b 1
