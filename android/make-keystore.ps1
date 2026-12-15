# Einmalig ausführen: erzeugt Ihren eigenen Signaturschlüssel für die Android-App.
# Das Kennwort geben SIE ein; es wird nirgends gespeichert. Datei und Kennwort gut aufheben (Passwortmanager, Sicherung):
# Geht der Schlüssel verloren, lässt sich die App nie wieder per Update aktualisieren.
$dir = Join-Path $env:USERPROFILE ".fritznetmonitor"
$ks  = Join-Path $dir "release.jks"
if (Test-Path $ks) { Write-Host "Es gibt schon einen Schlüssel: $ks (nicht überschrieben)."; exit 1 }
New-Item -ItemType Directory -Force $dir | Out-Null
$keytool = "C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot\bin\keytool.exe"
$p1 = Read-Host "Neues Kennwort für den Schlüssel (mind. 8 Zeichen)" -AsSecureString
$p2 = Read-Host "Kennwort wiederholen" -AsSecureString
$a = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p1))
$b = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p2))
if ($a -ne $b -or $a.Length -lt 8) { Write-Host "Kennwörter ungleich oder zu kurz."; exit 1 }
& $keytool -genkeypair -v -keystore $ks -alias fritznetmonitor -keyalg RSA -keysize 4096 -validity 10000 -storepass $a -keypass $a -dname "CN=FritzNetMonitor"
Write-Host "Fertig: $ks"
Write-Host "WICHTIG: Sichern Sie diese Datei UND das Kennwort. Danach bauen mit: .\build-signed.ps1"
