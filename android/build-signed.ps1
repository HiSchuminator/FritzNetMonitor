# Baut die Android-App mit Ihrem eigenen Schlüssel (vorher make-keystore.ps1 einmal ausführen).
# Das Kennwort wird abgefragt und nur für diesen Build im Speicher gehalten.
$ks = Join-Path $env:USERPROFILE ".fritznetmonitor\release.jks"
if (-not (Test-Path $ks)) { Write-Host "Kein Schlüssel gefunden. Erst .\make-keystore.ps1 ausführen."; exit 1 }
$p = Read-Host "Kennwort des Schlüssels" -AsSecureString
$pw = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($p))
Push-Location "$PSScriptRoot\FritzNetMonitor.Android"
dotnet build -c Release "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk" "-p:JavaSdkDirectory=C:/Program Files/Microsoft/jdk-17.0.21.103-hotspot" `
  -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$ks" -p:AndroidSigningKeyAlias=fritznetmonitor "-p:AndroidSigningStorePass=$pw" "-p:AndroidSigningKeyPass=$pw"
Pop-Location
Write-Host "APK: $PSScriptRoot\FritzNetMonitor.Android\bin\Release\net8.0-android\android-arm64\de.fritznetmonitor.android-Signed.apk"
Write-Host "Hinweis: Beim ERSTEN Wechsel auf den neuen Schlüssel muss die alte App einmal deinstalliert werden (Anmeldung neu eingeben). Danach klappen Updates ohne Deinstallieren."
