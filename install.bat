@echo off
setlocal
cd /d "%~dp0"
set "DEST=%LOCALAPPDATA%\Programs\Echobox"
set "OLD=%LOCALAPPDATA%\Programs\SoundboardW11"
set "BUILD=%TEMP%\Echobox-build"
echo === Installation / mise a jour d'Echobox ===
echo Dossier d'installation : %DEST%
echo.
echo [1/5] Compilation...
if exist "%BUILD%" rmdir /s /q "%BUILD%"
dotnet publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "%BUILD%" --nologo -v q
if errorlevel 1 (echo. & echo La compilation a echoue. & pause & exit /b 1)
rem Reduction de bruit : rnnoise.dll (compilee par native\build-rnnoise.sh, ou reprise de la version installee).
if exist "native\bin\rnnoise.dll" (copy /y "native\bin\rnnoise.dll" "%BUILD%\" >nul) else if exist "%DEST%\rnnoise.dll" (copy /y "%DEST%\rnnoise.dll" "%BUILD%\" >nul) else (echo Note : rnnoise.dll absente, la reduction de bruit sera indisponible. Installe plutot la release GitHub.)
echo [2/5] Fermeture de la version en cours d'execution...
taskkill /IM Echobox.exe /F >nul 2>&1
taskkill /IM Soundboard.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul
echo [3/5] Remplacement de la version precedente...
robocopy "%BUILD%" "%DEST%" /MIR /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 (echo Copie impossible vers %DEST%. & pause & exit /b 1)
rmdir /s /q "%BUILD%" >nul 2>&1
echo [4/5] Nettoyage de l'ancienne version "Soundboard"...
if exist "%OLD%" rmdir /s /q "%OLD%"
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v SoundboardW11 /f >nul 2>&1
echo [5/5] Raccourcis menu Demarrer et Bureau...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = New-Object -ComObject WScript.Shell; foreach ($d in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) { Remove-Item -ErrorAction SilentlyContinue (Join-Path $d 'Soundboard.lnk'); $p = Join-Path $d 'Echobox.lnk'; Remove-Item -ErrorAction SilentlyContinue $p; $l = $s.CreateShortcut($p); $l.TargetPath = '%DEST%\Echobox.exe'; $l.IconLocation = '%DEST%\Echobox.exe,0'; $l.WorkingDirectory = '%DEST%'; $l.Save() }"
rem Rafraichit le cache des icones de Windows (sinon l'ancienne icone peut rester affichee).
ie4uinit.exe -show >nul 2>&1
echo.
echo Installation terminee. Tes sons et reglages sont dans %%APPDATA%%\Echobox
echo (ceux de l'ancienne Soundboard y sont repris automatiquement au premier lancement).
start "" "%DEST%\Echobox.exe"
pause
