# FritzNetMonitor

Windows-App (WPF, .NET 8) zur Überwachung des Heimnetzes einer FRITZ!Box (getestet mit FRITZ!Box 6690 Pro).

## Funktionen
- Seitenleisten-Navigation: Netzwerk-Karte, Raumplan, Geräte, Smart Home, Internet & Kabel, Verlauf, Analyse, Laufwerke
- Netzwerkgeräte mit Status, automatische Aktualisierung alle 5 Minuten
- Grafische Netzwerk-Karte (Mesh, Powerline, Zigbee/DECT) mit flexiblen Verbindungsarten
- **Raumplan**: Grundriss hochladen, Geräte positionieren, Verbindungslinien, WLAN-Kreise, Maßstab, Messpunkte → WLAN-Heatmap
- Detailfenster je Gerät, WLAN-Signal und -Band, eigene Namen/Räume/Notizen, „Neu“- und „Wichtig“-Markierung
- Gerät identifizieren (Hersteller, offene Dienste, Namenshinweise)
- Smart Home (Zigbee/DECT) inkl. Steckdose/Heizkörper schalten (mit Rückfrage)
- Internet- und Kabelstatus (DOCSIS) mit Verlauf der Signalwerte, Geräte-Verlauf
- Analyse: automatische Problemübersicht, optionale KI-Auswertung über lokales Ollama, Powerline-Adapter mit angeschlossenen Geräten (Spalte „Angeschlossen an“), WLAN-Auswertung, Sicherheitsüberblick
- Windows-Benachrichtigungen (ruhiger, Stille Zeiten), Infobereich mit Schnellzugriff und Gastzugang
- Schwebendes Mini-Widget, wöchentlicher HTML-Bericht, mehrere FRITZ!Boxen (Profile)
- Integrierte Hilfe mit Suche (F1), globale Schnellsuche (Strg+K)
- Ereignisprotokoll (Störungen, 90 Tage, CSV), Geschwindigkeitstest, Stromverbrauch der DECT-Steckdosen mit Kosten
- Raumplan: Zoom, Messpunkte bearbeiten, Repeater-Tipp; Geräteliste mit Spaltenauswahl und Raum-Gruppierung
- Helles/dunkles Design (Einstellungen), Update-Prüfung über Ordner/Freigabe/https (`version.json` neben dem Setup)
- Netzlaufwerke und SMB-Freigaben mit Zugangsdaten je Gerät
- Export: PNG, CSV, HTML-Bericht
- Kennwörter im Windows-Tresor, optional mit Master-Kennwort (AES-GCM)

## Bauen
```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```
Voraussetzung: .NET 8 SDK; zum Ausführen die .NET 8 Desktop Runtime.

## Installer
```powershell
powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
```
Erzeugt `installer\Output\FritzNetMonitor-Setup.exe` (IExpress) und ein ZIP. Installation pro Benutzer nach `%LocalAppData%\Programs\FritzNetMonitor`, Startmenü, Eintrag in „Apps & Features“, Deinstallation mit Wahl, ob Daten bleiben.

## Testhilfen
- `--demo` startet mit Beispieldaten (ohne FRITZ!Box); `--tab <TabName>` wählt den Bereich (z. B. `PlanTab`)
- `--demo --png <Datei>` rendert die Karte in ein Bild
- `--profile <Name>` startet mit einem eigenen Datenprofil (weitere FRITZ!Box)
- `--tray` startet ohne Fenster im Infobereich

In der FRITZ!Box muss unter Heimnetz → Netzwerk → Netzwerkeinstellungen „Zugriff für Anwendungen zulassen“ aktiv sein.
Zugangsdaten und Verlaufsdaten liegen nur lokal unter `%AppData%\FritzNetMonitor` und gehören nicht ins Repository.
