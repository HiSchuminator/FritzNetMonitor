# FritzNetMonitor

Windows-App (WPF, .NET 8) zur Überwachung des Heimnetzes einer FRITZ!Box (getestet mit FRITZ!Box 6690 Pro).

## Funktionen
- Netzwerkgeräte mit Status, automatische Aktualisierung alle 5 Minuten
- Grafische Netzwerk-Karte (Mesh, Powerline, Zigbee/DECT) mit flexiblen Verbindungsarten
- Detailfenster je Gerät, WLAN-Signal und -Band, eigene Namen/Räume/Notizen, „Neu“-Erkennung
- Gerät identifizieren (Hersteller, offene Dienste, Namenshinweise)
- Smart Home (Zigbee/DECT) inkl. Steckdose/Heizkörper schalten (mit Rückfrage)
- Internet- und Kabelstatus (DOCSIS), Verlauf, Windows-Benachrichtigungen, Infobereich
- Netzlaufwerke und SMB-Freigaben mit Zugangsdaten je Gerät
- Export: PNG, CSV, HTML-Bericht
- Kennwörter im Windows-Tresor, optional mit Master-Kennwort (AES-GCM)

## Bauen
```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
Voraussetzung: .NET 8 SDK; zum Ausführen die .NET 8 Desktop Runtime.

## Testhilfen
- `--demo` startet mit Beispieldaten (ohne FRITZ!Box)
- `--demo --png <Datei>` rendert die Karte in ein Bild
- `--profile <Name>` startet mit einem eigenen Datenprofil (weitere FRITZ!Box)

In der FRITZ!Box muss unter Heimnetz → Netzwerk → Netzwerkeinstellungen „Zugriff für Anwendungen zulassen“ aktiv sein.
Zugangsdaten und Verlaufsdaten liegen nur lokal unter `%AppData%\FritzNetMonitor` und gehören nicht ins Repository.
