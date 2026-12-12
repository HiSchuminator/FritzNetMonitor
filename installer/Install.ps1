# FritzNetMonitor – Installation für den aktuellen Benutzer (keine Administratorrechte nötig)
param([switch]$Silent)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
function Ask($text, $title = 'FritzNetMonitor Setup') {
    if ($Silent) { return $true }
    return ([System.Windows.Forms.MessageBox]::Show($text, $title, 'YesNo', 'Question') -eq 'Yes')
}
function Info($text, $icon = 'Information') {
    if (-not $Silent) { [System.Windows.Forms.MessageBox]::Show($text, 'FritzNetMonitor Setup', 'OK', $icon) | Out-Null }
}

$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$target = Join-Path $env:LOCALAPPDATA 'Programs\FritzNetMonitor'
$exeName = 'FritzNetMonitor.exe'

if (-not (Test-Path (Join-Path $src $exeName))) { Info "Die Programmdatei $exeName fehlt im Setup-Paket." 'Error'; exit 1 }

if (-not (Ask "FritzNetMonitor installieren nach:`n$target`n`nFortfahren?")) { exit 0 }

# .NET 8 Desktop Runtime prüfen
$hasRuntime = $false
try { $hasRuntime = [bool]((& dotnet --list-runtimes 2>$null) -match 'Microsoft\.WindowsDesktop\.App 8\.') } catch { }
if (-not $hasRuntime) {
    if (Ask "FritzNetMonitor benötigt die .NET 8 Desktop Runtime (kostenlos von Microsoft).`n`nJetzt über winget installieren?") {
        try {
            winget install --id Microsoft.DotNet.DesktopRuntime.8 --exact --accept-package-agreements --accept-source-agreements | Out-Null
        } catch { }
    }
    try { $hasRuntime = [bool]((& dotnet --list-runtimes 2>$null) -match 'Microsoft\.WindowsDesktop\.App 8\.') } catch { }
    if (-not $hasRuntime) {
        Info "Die .NET 8 Desktop Runtime wurde nicht gefunden.`nBitte installieren: https://dotnet.microsoft.com/download/dotnet/8.0 (Desktop Runtime, x64).`nDie App wird trotzdem kopiert und startet, sobald die Runtime vorhanden ist." 'Warning'
    }
}

# laufende Instanz beenden
Get-Process FritzNetMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

New-Item -ItemType Directory -Force -Path $target | Out-Null
foreach ($f in @($exeName, 'Uninstall.ps1', 'app.ico')) {
    $p = Join-Path $src $f
    if (Test-Path $p) { Copy-Item $p -Destination $target -Force }
}

# Startmenü-Verknüpfung
$ws = New-Object -ComObject WScript.Shell
$lnkDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$lnk = $ws.CreateShortcut((Join-Path $lnkDir 'FritzNetMonitor.lnk'))
$lnk.TargetPath = Join-Path $target $exeName
$lnk.WorkingDirectory = $target
$lnk.IconLocation = (Join-Path $target 'app.ico')
$lnk.Description = 'FRITZ!Box Netzwerkübersicht'
$lnk.Save()

if (Ask 'Verknüpfung auf dem Desktop anlegen?') {
    $d = $ws.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'FritzNetMonitor.lnk'))
    $d.TargetPath = Join-Path $target $exeName; $d.WorkingDirectory = $target; $d.IconLocation = (Join-Path $target 'app.ico'); $d.Save()
}

# Eintrag unter „Apps & Features“
$ver = (Get-Item (Join-Path $target $exeName)).VersionInfo.ProductVersion
$k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FritzNetMonitor'
New-Item -Path $k -Force | Out-Null
Set-ItemProperty $k DisplayName 'FritzNetMonitor'
Set-ItemProperty $k DisplayVersion ($ver -replace '\+.*$', '')
Set-ItemProperty $k Publisher 'FritzNetMonitor'
Set-ItemProperty $k InstallLocation $target
Set-ItemProperty $k DisplayIcon (Join-Path $target 'app.ico')
Set-ItemProperty $k UninstallString "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $target 'Uninstall.ps1')`""
Set-ItemProperty $k NoModify 1 -Type DWord
Set-ItemProperty $k NoRepair 1 -Type DWord

if (Ask 'Installation abgeschlossen. FritzNetMonitor jetzt starten?' 'Fertig') {
    Start-Process (Join-Path $target $exeName)
}
