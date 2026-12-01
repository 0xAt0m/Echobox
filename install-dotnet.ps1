# Installe .NET 8 pour Echobox s'il manque, puis vérifie qu'il fonctionne.
#   -Sdk : SDK .NET 8 (pour compiler depuis les sources) ; sinon runtime .NET 8 Desktop (pour lancer Echobox.exe).
# Appelé par install.bat. Code de sortie 0 = .NET 8 utilisable, 1 = échec.
# Méthode 1 : installeur officiel Microsoft, lancé en administrateur (une demande d'autorisation Windows),
#             installation pour tout le PC dans C:\Program Files\dotnet.
# Méthode 2 (si l'autorisation est refusée ou échoue) : script officiel dotnet-install.ps1, dans le profil
#             de l'utilisateur, sans droits administrateur.
param([switch]$Sdk)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest est très lent avec la barre de progression
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$machineDotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$userRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$userDotnet = Join-Path $userRoot 'dotnet.exe'
$what = if ($Sdk) { 'le SDK .NET 8' } else { 'le runtime .NET 8 Desktop' }

function Test-Dotnet([string]$exe) {
    if (-not (Test-Path $exe)) { return $false }
    try {
        if ($Sdk) {
            return [bool](& $exe --list-sdks 2>$null | Where-Object { $_ -match '^8\.' })
        }
        $rt = & $exe --list-runtimes 2>$null
        # Le runtime Desktop a besoin du runtime de base (Microsoft.NETCore.App) à côté de lui.
        return [bool]($rt | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 8\.' }) -and
               [bool]($rt | Where-Object { $_ -match '^Microsoft\.NETCore\.App 8\.' })
    } catch { return $false }
}

function Test-Any { (Test-Dotnet $machineDotnet) -or (Test-Dotnet $userDotnet) }

if (Test-Any) { Write-Host ".NET 8 est deja installe."; exit 0 }

Write-Host "$what n'est pas installe : installation automatique."
$work = Join-Path $env:TEMP ('Echobox-dotnet-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    # ---- Méthode 1 : installeur officiel, pour tout le PC ----
    try {
        $file = if ($Sdk) { 'dotnet-sdk-win-x64.exe' } else { 'windowsdesktop-runtime-win-x64.exe' }
        $exe = Join-Path $work $file
        Write-Host "Telechargement de l'installeur Microsoft ($file)..."
        Invoke-WebRequest -UseBasicParsing "https://aka.ms/dotnet/8.0/$file" -OutFile $exe
        Write-Host "Installation... Windows va demander l'autorisation administrateur : reponds Oui."
        $p = Start-Process -FilePath $exe -ArgumentList '/install', '/quiet', '/norestart' -Verb RunAs -Wait -PassThru
        # 0 = installé, 3010 = installé (redémarrage demandé), 1638 = déjà présent.
        Write-Host "Installeur termine (code $($p.ExitCode))."
        if (Test-Any) { Write-Host '.NET 8 est installe.'; exit 0 }
        Write-Host "L'installeur n'a pas abouti (code $($p.ExitCode))."
    } catch {
        Write-Host "Installation pour tout le PC impossible : $($_.Exception.Message)"
    }

    # ---- Méthode 2 : dans le profil de l'utilisateur, sans administrateur ----
    Write-Host "Installation dans ton profil utilisateur (sans droits administrateur)..."
    $script = Join-Path $work 'dotnet-install.ps1'
    Invoke-WebRequest -UseBasicParsing 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
    if ($Sdk) {
        & $script -Channel 8.0 -InstallDir $userRoot -NoPath
    } else {
        # Le runtime Desktop seul ne suffit pas : il faut aussi le runtime de base.
        & $script -Channel 8.0 -Runtime dotnet -InstallDir $userRoot -NoPath
    }
    & $script -Channel 8.0 -Runtime windowsdesktop -InstallDir $userRoot -NoPath
    if (Test-Dotnet $userDotnet) {
        # Pour que les applis trouvent ce .NET au lancement (Echobox.exe lit DOTNET_ROOT).
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $userRoot, 'User')
        Write-Host ".NET 8 est installe dans $userRoot."
        exit 0
    }
    throw "verification echouee apres l'installation"
} catch {
    Write-Host ''
    Write-Host "Impossible d'installer .NET 8 automatiquement : $($_.Exception.Message)"
    Write-Host 'Installe-le a la main : https://dotnet.microsoft.com/download/dotnet/8.0'
    if ($Sdk) { Write-Host '("SDK", Windows x64), puis relance install.bat.' }
    else { Write-Host '(".NET Desktop Runtime", Windows x64), puis relance install.bat.' }
    exit 1
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
