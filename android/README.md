# FritzNetMonitor für Android (Begleiter-App)

Kleine Android-App, die direkt mit der FRITZ!Box im Heimnetz spricht (kein PC nötig). Sie nutzt denselben Client-Code wie die Windows-App (`FritzClient.cs`, `Models.cs`, `Hkr.cs`, `Caps.cs` werden eingebunden, nicht kopiert).

## Funktionen (Version 0.2)

- **Übersicht**: Internet (verbunden, Adresse, Geschwindigkeit, Kabelkanäle), Geräte online/offline, Heizung.
- **Geräte**: online/offline; Tippen sperrt oder erlaubt den Internetzugang (mit Rückfrage).
- **Heizung**: Ist/Soll, Batterie, nächster Wechsel; Temperatur setzen, Heizung aus, Boost – jede Aktion mit Rückfrage.
- **Steckdosen**: Zustand, Leistung, ein-/ausschalten (mit Rückfrage).
- **Verlauf**: Diagramme der letzten 24 Stunden (Internet-Geschwindigkeit und Ausfälle, Geräte online, Heizung Ist/Soll). Die Messpunkte liegen als Textdatei im App-Speicher (ohne Zugangsdaten).
- **Warnungen** (optional, standardmäßig aus): etwa alle 15 Minuten prüft die App im Heimnetz und meldet per Benachrichtigung „Internet getrennt“ / „wieder verbunden“, neue Geräte, nicht erreichbare Heizkörperregler und schwache Batterien (jede Meldung nur einmal je Zustand). Außerhalb des Heimnetzes geschieht nichts. Umsetzung: `AlarmManager` mit ungenauem 15-Minuten-Takt, daher kann Android die Prüfung im Energiesparmodus verzögern.

Das Handy muss im Heimnetz sein (Adresse z. B. `fritz.box`). Von unterwegs geht es nur, wenn die Box per VPN erreichbar ist. Der Benutzername wird bei Bedarf automatisch erkannt. Das Kennwort wird mit einem Schlüssel im Android-Keystore verschlüsselt gespeichert; es gibt keine Cloud und keine Weitergabe.

## Nicht enthalten (gegenüber der Windows-App)

Analyse, Störungsprotokoll, Raumplan, Heizprofile, Anwesenheit, Sicherung. Die Windows-App bleibt die Hauptanwendung; Android ist ein Fernbedienungs- und Ansichtswerkzeug.

## Bauen

Voraussetzungen: .NET 8 SDK mit Workload `maui-android` (bzw. `android`), Android SDK (Plattform 34), JDK 17.

```powershell
cd android\FritzNetMonitor.Android
dotnet build -c Debug -p:AndroidSdkDirectory="$env:LOCALAPPDATA\Android\Sdk" -p:JavaSdkDirectory="C:\Program Files\Microsoft\jdk-17.0.21.103-hotspot"
```

Ergebnis: `bin\Debug\net8.0-android\de.fritznetmonitor.android-Signed.apk` (mit Debug-Schlüssel signiert). Installation auf dem Handy: APK übertragen und öffnen („Unbekannte Apps installieren“ erlauben) oder `adb install -r <apk>`.

## Stand der Prüfung

Gebaut, aber noch nicht auf einem Gerät oder Emulator gestartet. Ungeprüft: Anmeldung (TR-064-Digest über `SocketsHttpHandler`), alle Bildschirme und Aktionen. Für eine Veröffentlichung (Play Store) fehlen ein eigener Signaturschlüssel, ein Symbol und der Release-Build mit Verkleinerung (die Debug-APK ist noch groß).
