@echo off
setlocal
set "DEST=%LOCALAPPDATA%\Programs\Echobox"
echo === Desinstallation d'Echobox ===
taskkill /IM Echobox.exe /F >nul 2>&1
taskkill /IM Soundboard.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v Echobox /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v SoundboardW11 /f >nul 2>&1
if exist "%DEST%" rmdir /s /q "%DEST%"
if exist "%LOCALAPPDATA%\Programs\SoundboardW11" rmdir /s /q "%LOCALAPPDATA%\Programs\SoundboardW11"
powershell -NoProfile -ExecutionPolicy Bypass -Command "foreach ($d in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) { foreach ($n in 'Echobox.lnk','Soundboard.lnk') { Remove-Item -ErrorAction SilentlyContinue (Join-Path $d $n) } }"
echo.
echo Echobox desinstallee. Tes sons et reglages sont gardes dans %APPDATA%\Echobox
echo (supprime ce dossier a la main si tu veux tout effacer).
pause
