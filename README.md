# FritzNetMonitor

**Heimnetz-Überwachung und -Steuerung für die FRITZ!Box** – als Windows-App (WPF, .NET 8) und als Android-Begleiter-App. Entwickelt und getestet mit einer FRITZ!Box 6690 Pro Cable. Sie zeigt auf einen Blick, was im Netz los ist, warnt vor Problemen, steuert Heizung und Steckdosen und liefert Belege, wenn der Internetanbieter schwächelt.

| App | Zweck | Download |
|---|---|---|
| **Windows** | Hauptanwendung: Überwachung rund um die Uhr, Analyse, Verlauf, Steuerung | [Releases](https://github.com/HiSchuminator/FritzNetMonitor/releases/latest) (Setup, Portable) |
| **Android** (Vorabversion) | Fernbedienung und Ansicht im Heimnetz: Übersicht, Geräte, Heizung, Steckdosen, Verlauf mit Warnungen | [Android-Release](https://github.com/HiSchuminator/FritzNetMonitor/releases) (APK, `android-v…`) |

![Netzwerk-Karte (Demo-Daten)](docs/screenshot-karte.png)

*Netzwerk-Karte mit LAN, WLAN, Powerline, Zigbee und DECT – Beispieldaten aus dem Demo-Modus.*

## Highlights
- **Netzwerk-Karte & Geräteliste:** alle Geräte mit Status, Verbindungsart, WLAN-Signal, eigenen Namen, Räumen, Gruppen und Wichtig-Markierung; Geräte per Klick sperren, aufwecken (Wake-on-LAN), identifizieren
- **Internet & Kabel:** DOCSIS-Werte, Verlauf, Geschwindigkeitstest (auch nach Zeitplan)
- **Störungsprotokoll mit Beweiskraft:** Ausfälle mit Dauer, Verfügbarkeit und Einschätzung „Anbieter oder lokal“, Kabelwerte zum Zeitpunkt des Ausfalls, Beleg-Text und Provider-Bericht (HTML/PDF)
- **Langzeit-Trend:** Tageswerte 400 Tage, Wochenübersicht und Vorwarnung bei schleichender Verschlechterung der Leitung
- **Ursachen statt Einzelmeldungen:** fallen mehrere Geräte hinter demselben Adapter aus, meldet die App die gemeinsame Ursache
- **Analyse:** Problemübersicht nach festen Regeln, optionale KI-Auswertung mit lokalem Ollama, Firmware- und Sicherheitsprüfung, WLAN-Funkumgebung mit Kanalempfehlung, WLAN-Optimierung (schwache Geräte, Bandwahl, Bandsteuerung)
- **Heizung:** Übersicht je Raum (Ist/Soll, Batterie, Fenster offen), Temperaturverlauf, Heizprofile mit „Zurück“, Boost und Lüften, Hinweise und Spartipps, Vorschlag nach Anwesenheit (nur mit Rückfrage)
- **Kameras (ONVIF):** Suche im Heimnetz, Standbilder von Tapo, Reolink, Hikvision u. a. ohne Cloud, Zugangsdaten verschlüsselt (Livebild folgt)
- **Smart Home mit Sicherheitsnetz:** jede Schaltaktion mit Rückfrage, geführter Smart-Home-Test und vollständiger Schreibtest mit Zurücksetzen, Treiber-Schicht für weitere FRITZ!-Produkte (experimentelle Geräte erst auf Wunsch)
- **Benachrichtigungen** mit stillen Zeiten, Ausfall-Alarm für wichtige Geräte, Infobereich-Symbol, Mini-Widget

![Analyse mit Störungsprotokoll (Demo-Daten)](docs/screenshot-analyse.png)

*Analyse: Störungsprotokoll, Firmware & Sicherheit, Kabel-Trend (Demo-Daten).*

## Alle Funktionen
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
- Smart-Home-Geräte (Zigbee/DECT) und Stromverbrauch mit Kostenprognose
- Geräteverlauf (30 Tage × 24 Stunden), Sicherung und Wiederherstellung, mehrere FRITZ!Boxen mit Überblick
- Automatische Tagessicherung (Ordner/NAS) mit Aufbewahrung und Wiederherstellung, Diagnosepaket für die Fehlersuche
- Einrichtungsassistent, Selbsttest (auch nach App-Updates), Updates über GitHub-Releases, nur eine Instanz je Profil

## Android-App (Begleiter, Vorabversion)
Kleine App, die direkt mit der FRITZ!Box im Heimnetz spricht (kein PC nötig) und den Client-Code der Windows-App mitbenutzt.
- **Übersicht** mit Internetstatus, Geräten und Heizung
- **Geräte** online/offline, Internetzugang per Tipp sperren oder erlauben (mit Rückfrage)
- **Heizung:** Ist/Soll, Temperatur setzen, Heizung aus, Boost
- **Steckdosen:** Zustand, Leistung, schalten (mit Rückfrage)
- **Verlauf:** Diagramme der letzten 24 Stunden (Internet, Geräte online, Heizung) und optionale Warnungen im Hintergrund (Internet getrennt, neues Gerät, Regler ausgefallen/Batterie schwach)

Kennwort verschlüsselt im Android-Keystore, keine Cloud. Analyse, Störungsprotokoll und Heizprofile gibt es nur in der Windows-App. Einzelheiten und Bauanleitung: [android/README.md](android/README.md).

## Bauen (Windows)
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
- `--demo --rule-test` führt Regeltests mit erfundenen Daten aus (Ergebnis in `%TEMP%\rule-test.txt`)
- `--profile <Name>` startet mit einem eigenen Datenprofil (weitere FRITZ!Box)
- `--tray` startet ohne Fenster im Infobereich

In der FRITZ!Box muss unter Heimnetz → Netzwerk → Netzwerkeinstellungen „Zugriff für Anwendungen zulassen“ aktiv sein.
Zugangsdaten und Verlaufsdaten liegen nur lokal unter `%AppData%\FritzNetMonitor` und gehören nicht ins Repository.
