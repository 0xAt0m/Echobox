# Installe VB-Cable (micro virtuel utilisé par Echobox) s'il n'est pas déjà présent.
# Appelé par install.bat. Codes de sortie : 0 = déjà installé, 2 = vient d'être installé
# (redémarrage conseillé), 1 = échec.
# VB-Cable est un logiciel gratuit (donationware) de VB-Audio : il est téléchargé depuis le site officiel.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest est très lent avec la barre de progression

function Test-VBCable {
    try {
        $dev = Get-CimInstance Win32_SoundDevice -ErrorAction Stop |
            Where-Object { $_.Name -like '*VB-Audio*Cable*' -or $_.ProductName -like '*VB-Audio*Cable*' }
        if ($dev) { return $true }
    } catch { }
    try {
        # Point de terminaison audio « CABLE Input » (sortie) déclaré par le pilote.
        $names = Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render' -ErrorAction Stop |
            ForEach-Object { (Get-ItemProperty (Join-Path $_.PSPath 'Properties') -ErrorAction SilentlyContinue).'{a45c254e-df1c-4efd-8020-67d146a850e0},2' }
        if ($names -contains 'CABLE Input') { return $true }
    } catch { }
    return $false
}

if (Test-VBCable) { Write-Host 'VB-Cable est deja installe.'; exit 0 }

Write-Host 'VB-Cable n''est pas installe : telechargement depuis vb-audio.com...'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$work = Join-Path $env:TEMP ('Echobox-vbcable-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $zip = Join-Path $work 'vbcable.zip'
    $ok = $false
    foreach ($pack in 'VBCABLE_Driver_Pack46.zip', 'VBCABLE_Driver_Pack45.zip', 'VBCABLE_Driver_Pack43.zip') {
        try {
            Invoke-WebRequest -UseBasicParsing "https://download.vb-audio.com/Download_CABLE/$pack" -OutFile $zip
            $ok = $true
            break
        } catch { }
    }
    if (-not $ok) { throw 'telechargement impossible' }
    Expand-Archive -Path $zip -DestinationPath $work -Force
    $setup = Get-ChildItem -Path $work -Recurse -Filter 'VBCABLE_Setup_x64.exe' | Select-Object -First 1
    if (-not $setup) { throw 'VBCABLE_Setup_x64.exe introuvable dans le paquet' }

    Write-Host ''
    Write-Host 'Windows va demander deux confirmations :'
    Write-Host '  1. l''autorisation administrateur (Oui) ;'
    Write-Host '  2. l''installation du pilote audio de VB-Audio (Installer).'
    # -i : installer, -h : sans fenetre. Le pilote demande toujours l'accord de Windows.
    $p = Start-Process -FilePath $setup.FullName -ArgumentList '-i', '-h' -WorkingDirectory $setup.DirectoryName `
        -Verb RunAs -Wait -PassThru
    # Le pilote peut finir de s'installer un peu après la fin du programme d'installation.
    for ($i = 0; $i -lt 30; $i++) {
        if (Test-VBCable) { Write-Host 'VB-Cable est installe.'; exit 2 }
        Start-Sleep -Seconds 2
    }
    throw "l'installation n'a pas abouti (code $($p.ExitCode))"
} catch {
    Write-Host ''
    Write-Host "Impossible d'installer VB-Cable automatiquement : $($_.Exception.Message)"
    Write-Host 'Installe-le a la main : https://vb-audio.com/Cable/ (extraire, puis VBCABLE_Setup_x64.exe en administrateur).'
    exit 1
} finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
