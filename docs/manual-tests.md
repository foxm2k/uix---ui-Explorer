# Manuelle Tests

Prüfungen, die nur auf einem echten Desktop möglich sind (Overlay, Picker, GUI, DPI, Multi-Monitor).
Jeder Slice ergänzt hier seine Einträge. Vor dem Abschluss einer Phase wird die Liste vollständig durchlaufen.

**Format:** `- [ ] <ID> <Was tun> → <Erwartung>` · optional mit Datum, Build und Ergebnis hinter dem Eintrag.

## Testumgebung
- Windows-Version:
- Monitore / DPI:
- Build / Commit:

## S1 – Skelett + Picker
Vorbereitung: `dotnet build Uix.slnx`; Terminal A: `artifacts\bin\Uix.Cli\debug\uix.exe daemon` (Log sichtbar);
TestApp: `artifacts\bin\Uix.TestApp.Wpf\debug\Uix.TestApp.Wpf.exe`; Terminal B für `uix pick`.

- [ ] S1-01 `uix status` ohne laufenden Daemon → „not running“, Exit 1
- [ ] S1-02 `uix pick`, Maus über TestApp bewegen → roter Rahmen folgt, Label „role · name“ über dem Element, Terminal B listet `hover`-Zeilen
- [ ] S1-03 Über „Click me“ hovern → Rahmen um den **Button** (nicht nur um den Text), Label `button · Click me`
- [ ] S1-04 Über einen ListBox-Eintrag hovern → `listitem · Rechnung 100x`
- [ ] S1-05 Maus in den Bereich des Labels bewegen → Label blockiert nicht, das Element darunter wird gefunden
- [ ] S1-06 Klick auf „Click me“ → `picked: button "Click me" …` + JSON, Exit 0; **Zähler bleibt „Clicks: 0“**, Rahmen verschwindet
- [ ] S1-07 Danach normal auf „Click me“ klicken → Zähler steigt (Hooks sind wirklich weg)
- [ ] S1-08 `uix pick`, dann `Esc` → `cancelled (user)`, Exit 2; Esc erreicht die Ziel-App nicht
- [ ] S1-09 `uix pick`, dann **Strg+C** in Terminal B → Daemon-Log: `picker ended … owner disconnected`, Rahmen weg, Maus/Klicks sofort wieder normal
- [ ] S1-10 `uix pick`, Terminal B-Fenster schließen bzw. Prozess im Task-Manager beenden → wie S1-09
- [ ] S1-11 Zweites `uix pick` in Terminal C, während B pickt → `already in use by another client`, Exit 1; B pickt weiter
- [ ] S1-12 Während `uix pick` Terminal A mit Strg+C beenden → B meldet `cancelled (shutdown)`, Hooks/Rahmen weg
- [ ] S1-13 Zweiter `uix daemon` → „already running“, Exit 3
- [ ] S1-14 Daemon stoppen (`uix stop`), dann `uix pick` → `uix: starting daemon …`, Picker funktioniert (Autostart), Log in `%LOCALAPPDATA%\Uix\logs\daemon.log`
- [ ] S1-15 DPI: TestApp auf Monitor mit 100 % und auf Monitor mit 150 % → Rahmen sitzt jeweils pixelgenau, Label skaliert mit
- [ ] S1-16 Monitorübergreifend hovern (Element auf Monitor 2, Daemon auf Monitor 1 gestartet) → Rahmen korrekt
- [ ] S1-17 Notepad, Rechner (UWP), Datei-Explorer, Edge: Hover zeigt plausible Elemente; Klick wird geschluckt
- [ ] S1-18 Hover über ein Fenster eines **als Administrator** gestarteten Programms → kein Absturz/Hänger (Ergebnis notieren; saubere `AccessDenied`-Meldung kommt erst mit S2)
- [ ] S1-19 Nach allen Tests: `uix stop`; `%LOCALAPPDATA%\Uix\daemon.json` ist entfernt

## S2 – Baum & Properties
_(noch keine Einträge)_

## S3 – Selektoren
_(noch keine Einträge)_

## S4 – Generator & Modell
_(noch keine Einträge)_

## S5 – Inspector-Gerüst
_(noch keine Einträge)_

## S6 – Tree + Properties + Pick in der GUI
_(noch keine Einträge)_

## S7 – Editor + Attribut-Panel
_(noch keine Einträge)_

## S8 – Härtung
_(noch keine Einträge)_

## S9 – MCP
_(noch keine Einträge)_
