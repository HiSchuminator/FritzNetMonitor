# FritzNetMonitor Setup – prüft die .NET-Runtime und startet den Installations-Assistenten (FritzNetMonitor.exe --setup).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$src = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $src 'FritzNetMonitor.exe'
if (-not (Test-Path $exe)) { [System.Windows.Forms.MessageBox]::Show('Die Programmdatei FritzNetMonitor.exe fehlt im Setup-Paket.', 'FritzNetMonitor Setup', 'OK', 'Error') | Out-Null; exit 1 }

# .NET 8 Desktop Runtime prüfen (ohne sie startet die App nicht)
$hasRuntime = $false
try { $hasRuntime = [bool]((& dotnet --list-runtimes 2>$null) -match 'Microsoft\.WindowsDesktop\.App 8\.') } catch { }
if (-not $hasRuntime) {
    $a = [System.Windows.Forms.MessageBox]::Show("FritzNetMonitor benötigt die .NET 8 Desktop Runtime (kostenlos von Microsoft).`n`nJetzt über winget installieren?", 'FritzNetMonitor Setup', 'YesNo', 'Question')
    if ($a -eq 'Yes') {
        try { winget install --id Microsoft.DotNet.DesktopRuntime.8 --exact --accept-package-agreements --accept-source-agreements | Out-Null } catch { }
    }
}
Start-Process $exe -ArgumentList '--setup' -WorkingDirectory $src -Wait
