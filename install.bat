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
if defined PREBUILT (
  call :ensure_desktop_runtime
) else (
  call :ensure_dotnet
)
if errorlevel 1 (pause & exit /b 1)

if defined PREBUILT (
  echo [2/6] Version deja compilee : pas de compilation.
  set "BUILD=%~dp0."
) else (
  echo [2/6] Compilation...
  if exist "%BUILD%" rmdir /s /q "%BUILD%"
  "%DOTNET%" publish src -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "%BUILD%" --nologo -v q
  if errorlevel 1 (echo. & echo La compilation a echoue. & pause & exit /b 1)
  rem Reduction de bruit : rnnoise.dll (compilee par native\build-rnnoise.sh, ou reprise de la version installee).
  if exist "native\bin\rnnoise.dll" (copy /y "native\bin\rnnoise.dll" "%BUILD%\" >nul) else if exist "%DEST%\rnnoise.dll" (copy /y "%DEST%\rnnoise.dll" "%BUILD%\" >nul) else (echo Note : rnnoise.dll absente, la reduction de bruit sera indisponible. Installe plutot la release GitHub.)
)
echo [3/6] Fermeture de la version en cours d'execution...
taskkill /IM Echobox.exe /F >nul 2>&1
taskkill /IM Soundboard.exe /F >nul 2>&1
timeout /t 1 /nobreak >nul
echo [4/6] Remplacement de la version precedente...
if defined PREBUILT (
  robocopy "%BUILD%" "%DEST%" /MIR /XF install.bat uninstall.bat install-vbcable.ps1 /NFL /NDL /NJH /NJS /NP >nul
) else (
  robocopy "%BUILD%" "%DEST%" /MIR /NFL /NDL /NJH /NJS /NP >nul
)
if errorlevel 8 (echo Copie impossible vers %DEST%. & pause & exit /b 1)
if not defined PREBUILT rmdir /s /q "%BUILD%" >nul 2>&1
if exist "%OLD%" rmdir /s /q "%OLD%"
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v SoundboardW11 /f >nul 2>&1
echo [5/6] Raccourcis menu Demarrer et Bureau...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = New-Object -ComObject WScript.Shell; foreach ($d in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) { Remove-Item -ErrorAction SilentlyContinue (Join-Path $d 'Soundboard.lnk'); $p = Join-Path $d 'Echobox.lnk'; Remove-Item -ErrorAction SilentlyContinue $p; $l = $s.CreateShortcut($p); $l.TargetPath = '%DEST%\Echobox.exe'; $l.IconLocation = '%DEST%\Echobox.exe,0'; $l.WorkingDirectory = '%DEST%'; $l.Save() }"
rem Rafraichit le cache des icones de Windows (sinon l'ancienne icone peut rester affichee).
ie4uinit.exe -show >nul 2>&1
echo [6/6] VB-Cable (micro virtuel pour Discord)...
set "REBOOT="
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-vbcable.ps1"
if errorlevel 2 (set "REBOOT=1") else if errorlevel 1 (echo Echobox fonctionnera, mais sans micro virtuel tant que VB-Cable n'est pas installe.)
echo.
echo Installation terminee. Tes sons et reglages sont dans %%APPDATA%%\Echobox
echo Pour reprendre ceux d'un autre PC : Echobox, Reglages, Sauvegarde, Importer.
if defined REBOOT (
  echo.
  echo VB-Cable vient d'etre installe : redemarre le PC pour qu'il fonctionne bien.
  echo Ensuite, verifie dans Parametres Windows, Son, que la sortie est ton casque
  echo et l'entree ton vrai micro, pas "CABLE Input" ni "CABLE Output".
)
start "" "%DEST%\Echobox.exe"
pause
exit /b 0

rem =====================================================================
rem Trouve le runtime .NET 8 Desktop (suffisant pour lancer la version deja compilee)
rem et l'installe s'il manque : winget, sinon script officiel dans le profil utilisateur.
:ensure_desktop_runtime
set "HAVE_RT="
for %%D in ("%ProgramFiles%\dotnet\dotnet.exe" "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe") do (
  if not defined HAVE_RT if exist "%%~D" ("%%~D" --list-runtimes 2>nul | findstr /B /C:"Microsoft.WindowsDesktop.App 8." >nul && set "HAVE_RT=1")
)
if defined HAVE_RT exit /b 0
echo Le runtime .NET 8 Desktop n'est pas installe : installation automatique...
where winget >nul 2>&1
if not errorlevel 1 (
  winget install --id Microsoft.DotNet.DesktopRuntime.8 -e --silent --accept-source-agreements --accept-package-agreements
  if exist "%ProgramFiles%\dotnet\dotnet.exe" ("%ProgramFiles%\dotnet\dotnet.exe" --list-runtimes 2>nul | findstr /B /C:"Microsoft.WindowsDesktop.App 8." >nul && set "HAVE_RT=1")
)
if defined HAVE_RT exit /b 0
echo winget indisponible ou en echec : installation dans le profil utilisateur...
powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol='Tls12'; $f=Join-Path $env:TEMP 'dotnet-install.ps1'; Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $f; & $f -Channel 8.0 -Runtime windowsdesktop -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')"
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
  rem Pour que l'appli trouve ce .NET au lancement.
  setx DOTNET_ROOT "%LOCALAPPDATA%\Microsoft\dotnet" >nul
  set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
  exit /b 0
)
echo.
echo Impossible d'installer .NET 8 automatiquement. Installe-le a la main :
echo https://dotnet.microsoft.com/download/dotnet/8.0  (".NET Desktop Runtime", Windows x64), puis relance ce fichier.
exit /b 1

rem =====================================================================
rem Trouve le SDK .NET 8 (necessaire pour compiler) et l'installe s'il manque :
rem d'abord avec winget, sinon avec le script officiel dans le profil utilisateur.
rem Resultat : la variable DOTNET contient le chemin de dotnet.exe.
:ensure_dotnet
set "DOTNET="
for %%D in ("%ProgramFiles%\dotnet\dotnet.exe" "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe") do (
  if not defined DOTNET if exist "%%~D" ("%%~D" --list-sdks 2>nul | findstr /B /C:"8." >nul && set "DOTNET=%%~D")
)
if not defined DOTNET (
  for /f "delims=" %%D in ('where dotnet 2^>nul') do if not defined DOTNET ("%%D" --list-sdks 2>nul | findstr /B /C:"8." >nul && set "DOTNET=%%D")
)
if defined DOTNET exit /b 0
echo Le SDK .NET 8 n'est pas installe : installation automatique (quelques minutes)...
where winget >nul 2>&1
if not errorlevel 1 (
  winget install --id Microsoft.DotNet.SDK.8 -e --silent --accept-source-agreements --accept-package-agreements
  if exist "%ProgramFiles%\dotnet\dotnet.exe" ("%ProgramFiles%\dotnet\dotnet.exe" --list-sdks 2>nul | findstr /B /C:"8." >nul && set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe")
)
if defined DOTNET exit /b 0
echo winget indisponible ou en echec : installation dans le profil utilisateur...
powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol='Tls12'; $f=Join-Path $env:TEMP 'dotnet-install.ps1'; Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $f; & $f -Channel 8.0 -InstallDir (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet')"
if exist "%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe" (
  set "DOTNET=%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe"
  rem Pour que l'appli trouve ce .NET au lancement.
  setx DOTNET_ROOT "%LOCALAPPDATA%\Microsoft\dotnet" >nul
  set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
  exit /b 0
)
echo.
echo Impossible d'installer .NET 8 automatiquement. Installe-le a la main :
echo https://dotnet.microsoft.com/download/dotnet/8.0  ("SDK", Windows x64), puis relance ce fichier.
exit /b 1
