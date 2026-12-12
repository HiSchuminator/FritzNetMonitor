# FritzNetMonitor – Deinstallation
param([switch]$Silent)
Add-Type -AssemblyName System.Windows.Forms
function Ask($text) {
    if ($Silent) { return $false }
    return ([System.Windows.Forms.MessageBox]::Show($text, 'FritzNetMonitor entfernen', 'YesNo', 'Question') -eq 'Yes')
}
$target = Split-Path -Parent $MyInvocation.MyCommand.Path

if (-not $Silent -and -not (Ask 'FritzNetMonitor von diesem PC entfernen?')) { exit 0 }

Get-Process FritzNetMonitor -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

# Autostart, Verknüpfungen, Eintrag in „Apps & Features“
Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name FritzNetMonitor -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\FritzNetMonitor.lnk') -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'FritzNetMonitor.lnk') -ErrorAction SilentlyContinue
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FritzNetMonitor' -Recurse -ErrorAction SilentlyContinue

# Benutzerdaten und gespeicherte Kennwörter (nur auf Wunsch)
if (Ask "Auch alle gespeicherten Daten löschen?`n`n- Einstellungen, Namen, Räume, Verlauf (%AppData%\FritzNetMonitor)`n- gespeicherte Kennwörter im Windows-Tresor`n`n'Nein' behält sie für eine spätere Neuinstallation.") {
    Remove-Item (Join-Path $env:APPDATA 'FritzNetMonitor') -Recurse -Force -ErrorAction SilentlyContinue
    (cmdkey /list) | Select-String 'Target:.*(FritzNetMonitor[^\s]*)' | ForEach-Object {
        $t = $_.Matches[0].Groups[1].Value
        cmdkey /delete:$t | Out-Null
    }
}

# Programmordner nach Beenden dieses Skripts entfernen
Start-Process cmd.exe -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$target`"" -WindowStyle Hidden
if (-not $Silent) { [System.Windows.Forms.MessageBox]::Show('FritzNetMonitor wurde entfernt.', 'FritzNetMonitor', 'OK', 'Information') | Out-Null }
