@echo off
setlocal
cd /d "%~dp0"
set "DEST=%LOCALAPPDATA%\Programs\Echobox"
set "OLD=%LOCALAPPDATA%\Programs\SoundboardW11"
set "BUILD=%TEMP%\Echobox-build"
echo === Installation / mise a jour d'Echobox ===
echo Dossier d'installation : %DEST%
echo.
rem Deux cas : ce fichier est dans le zip de la release (Echobox.exe deja compile a cote),
rem ou dans le code source (il faut compiler, donc le SDK .NET 8).
if exist "%~dp0Echobox.exe" (set "PREBUILT=1") else (set "PREBUILT=")
if not defined PREBUILT if not exist "%~dp0src\Echobox.csproj" (echo Decompresse d'abord tout le zip dans un dossier, puis lance install.bat depuis ce dossier. & pause & exit /b 1)

echo [1/6] .NET 8...
set "NET_OK=1"
if defined PREBUILT (
  call :ensure_desktop_runtime
) else (
  call :ensure_dotnet
)
if errorlevel 1 set "NET_OK="
echo.
echo [2/6] VB-Cable (micro virtuel pour Discord)...
set "REBOOT="
set "CABLE_OK=1"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-vbcable.ps1"
if errorlevel 2 (set "REBOOT=1") else if errorlevel 1 (set "CABLE_OK=")
echo.
if not defined NET_OK (
  echo .NET 8 manque : Echobox ne peut pas etre installee pour l'instant.
  echo Installe .NET 8 avec le lien ci-dessus, puis relance install.bat.
  if defined REBOOT call :ask_reboot
  if not defined REBOOTING pause
  exit /b 1
)

if defined PREBUILT (
  echo [3/6] Version deja compilee : pas de compilation.
  set "BUILD=%~dp0."
) else (
  echo [3/6] Compilation...
  if exist "%BUILD%" rmdir /s /q "%BUILD%"
  "%DOTNET%" publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "%BUILD%" --nologo -v q
  if errorlevel 1 (echo. & echo La compilation a echoue. & pause & exit /b 1)
  rem Reduction de bruit : rnnoise.dll (compilee par native\build-rnnoise.sh, ou reprise de la version installee).
  if exist "native\bin\rnnoise.dll" (copy /y "native\bin\rnnoise.dll" "%BUILD%\" >nul) else if exist "%DEST%\rnnoise.dll" (copy /y "%DEST%\rnnoise.dll" "%BUILD%\" >nul) else (echo Note : rnnoise.dll absente, la reduction de bruit sera indisponible. Installe plutot la release GitHub.)
)
echo [4/6] Fermeture de la version en cours d'execution...
taskkill /IM Echobox.exe /F >nul 2>&1
taskkill /IM Soundboard.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul
echo [5/6] Remplacement de la version precedente...
if defined PREBUILT (
  robocopy "%BUILD%" "%DEST%" /MIR /XF install.bat uninstall.bat install-vbcable.ps1 install-dotnet.ps1 /NFL /NDL /NJH /NJS /NP >nul
) else (
  robocopy "%BUILD%" "%DEST%" /MIR /NFL /NDL /NJH /NJS /NP >nul
)
if errorlevel 8 (echo Copie impossible vers %DEST%. & pause & exit /b 1)
if not defined PREBUILT rmdir /s /q "%BUILD%" >nul 2>&1
if exist "%OLD%" rmdir /s /q "%OLD%"
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v SoundboardW11 /f >nul 2>&1
echo [6/6] Raccourcis menu Demarrer et Bureau...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = New-Object -ComObject WScript.Shell; foreach ($d in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) { Remove-Item -ErrorAction SilentlyContinue (Join-Path $d 'Soundboard.lnk'); $p = Join-Path $d 'Echobox.lnk'; Remove-Item -ErrorAction SilentlyContinue $p; $l = $s.CreateShortcut($p); $l.TargetPath = '%DEST%\Echobox.exe'; $l.IconLocation = '%DEST%\Echobox.exe,0'; $l.WorkingDirectory = '%DEST%'; $l.Save() }"
rem Rafraichit le cache des icones de Windows (sinon l'ancienne icone peut rester affichee).
ie4uinit.exe -show >nul 2>&1
echo.
echo Installation terminee. Tes sons et reglages sont dans %%APPDATA%%\Echobox
echo Pour reprendre ceux d'un autre PC : Echobox, Reglages, Sauvegarde, Importer.
if not defined CABLE_OK echo Echobox fonctionnera, mais sans micro virtuel tant que VB-Cable n'est pas installe.
if defined REBOOT (
  echo.
  echo Apres le redemarrage, verifie dans Parametres Windows, Son, que la sortie est ton casque
  echo et l'entree ton vrai micro, pas "CABLE Input" ni "CABLE Output".
  call :ask_reboot
)
if defined REBOOTING exit /b 0
start "" "%DEST%\Echobox.exe"
pause
exit /b 0

rem =====================================================================
rem VB-Cable vient d'etre installe : il ne marche bien qu'apres un redemarrage.
:ask_reboot
echo.
echo VB-Cable vient d'etre installe : il faut redemarrer le PC pour qu'il fonctionne.
choice /C MP /N /M "Redemarrer [M]aintenant ou [P]lus tard ? "
if errorlevel 2 (echo Pense a redemarrer avant d'utiliser Echobox dans Discord. & exit /b 0)
set "REBOOTING=1"
echo Redemarrage dans 10 secondes (enregistre ton travail ; "shutdown /a" pour annuler)...
shutdown /r /t 10 /c "Redemarrage pour terminer l'installation de VB-Cable (Echobox)"
exit /b 0

rem .NET 8 : installe s'il manque (install-dotnet.ps1), puis verifie qu'il fonctionne.
:ensure_desktop_runtime
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-dotnet.ps1"
if errorlevel 1 exit /b 1
rem Installation dans le profil utilisateur : la variable DOTNET_ROOT vient d'etre creee pour les
rem prochains lancements ; on la definit aussi pour Echobox lance a la fin de ce script.
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" if not exist "%ProgramFiles%\dotnet\dotnet.exe" set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
exit /b 0

rem Trouve le SDK .NET 8 (necessaire pour compiler depuis les sources) et l'installe s'il manque.
rem Resultat : la variable DOTNET contient le chemin de dotnet.exe.
:ensure_dotnet
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-dotnet.ps1" -Sdk
if errorlevel 1 exit /b 1
set "DOTNET="
for %%D in ("%ProgramFiles%\dotnet\dotnet.exe" "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe") do (
  if not defined DOTNET if exist "%%~D" ("%%~D" --list-sdks 2>nul | findstr /B /C:"8." >nul && set "DOTNET=%%~D")
)
if not defined DOTNET (echo SDK .NET 8 introuvable apres l'installation. & exit /b 1)
for %%D in ("%DOTNET%") do if /i "%%~dpD"=="%LOCALAPPDATA%\Microsoft\dotnet\" set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
exit /b 0
