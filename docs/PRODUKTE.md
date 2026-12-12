# Weitere FRITZ!-Produkte anbinden

Die App trennt **Erkennen** und **Steuern** (Datei `Products.cs`):

1. **Fähigkeiten (`Cap`)** werden aus den Elementen des AHA-XML der Box gelesen (`switch`, `hkr`, `levelcontrol`, `colorcontrol`, `blind`, …) – nicht aus Namen geraten. Ein neues Produkt wird dadurch automatisch mit seinen Fähigkeiten angezeigt (Detailbereich → „Fähigkeiten“).
2. **Treiber (`ProductDriver`)** bündeln die Aktionen einer Produktart. Ein Treiber liefert `Matches(gerät)` und `Actions(gerät)`; die Aktionen erscheinen im Detailbereich.
3. **Register (`Products.Drivers`)** listet alle Treiber. Ein neuer Treiber ist eine Klasse plus eine Zeile dort.

## Neuen Treiber hinzufügen

1. Falls nötig, in `FritzClient` den Befehl ergänzen (`AhaCommandAsync(ain, "befehl", ("param", "wert"))`) und das Fähigkeits-Flag in `Cap` / `Caps.From` ergänzen.
2. Klasse von `ProductDriver` ableiten: `Matches` prüft das Flag, `Actions` liefert `ProductAction(Beschriftung, h => …)`.
3. Jede Aktion fragt mit `h.Confirm(...)` nach und führt mit `h.RunAsync(logText, c => c.…)` aus (Fehlerbehandlung, Ereignisprotokoll und Aktualisierung übernimmt die App).
4. Solange der Treiber nicht an einem echten Gerät geprüft ist: `Experimental => true`. Die Aktionen erscheinen dann erst, wenn der Anwender in den Einstellungen die erweiterte Steuerung einschaltet.
5. Test in `RuleTests.cs` ergänzen (Beispiel-XML → Fähigkeiten → Aktionen) und `--demo --rule-test` ausführen.

## Stand

| Produkt | Erkennen | Steuern | Geprüft |
|---|---|---|---|
| Steckdose (DECT) | ja | an/aus | Test per Smart-Home-Test |
| Heizkörperregler | ja | Soll, aus, Boost, Lüften, Komfort/Absenk | Test per Smart-Home-Test |
| Lampe / An-Aus-Gerät | ja | an/aus | nein (experimentell) |
| Dimmer | ja | Helligkeit 25/50/100 % | nein (experimentell) |
| Rollladen | ja | auf/zu/stopp | nein (experimentell) |
| Repeater, Powerline | ja (Mesh) | nur Anzeige | – |
| Weitere FRITZ!Boxen | ja (mehrere Boxen) | nur lesend | – |
| Sensoren, Taster | ja | – (nichts zu steuern) | – |

## Repeater und Powerline

Sie werden in der Karte angezeigt, aber nicht gesteuert: Das ginge nur über eine eigene Anmeldung am Gerät (TR-064 am Repeater). Dafür ist `NetworkProducts` der Anknüpfungspunkt; ein Treiber dafür braucht gespeicherte Zugangsdaten je Gerät und ist bewusst noch nicht gebaut.
