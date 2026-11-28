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
Vorbereitung wie S1 (Daemon in Terminal A, WPF-TestApp offen). Alle Befehle sind lesend und installieren keine Hooks.
`uix` steht für `artifacts\bin\Uix.Cli\debug\uix.exe`.

- [ ] S2-01 `uix tree` → Desktop plus Top-Level-Fenster plus je eine Ebene darunter; Ausgabe in < 2 s, keine Fehlermeldungen
- [ ] S2-02 `uix tree --process Uix.TestApp.Wpf.exe --depth 4` → Fenster `aid=MainWindow`, darin `button "Click me" aid=ClickTargetButton`, `list aid=BigList` mit „… more“-Hinweis
- [ ] S2-03 `uix tree --root <id von BigList> --depth 1 --limit 600` → 500 Zeilen „Zeile 001“ … „Zeile 500“, gefühlt sofort (< 0,5 s)
- [ ] S2-04 `uix tree --process Uix.TestApp.Wpf.exe --view raw --depth 3` → zusätzliche Elemente gegenüber der Control View (z. B. Text in Buttons, Rahmen)
- [ ] S2-05 `uix pick`, auf „Click me“ klicken → Ausgabe enthält `path:    window "Uix TestApp (WPF)" > button "Click me"`
- [ ] S2-06 `uix path <id aus S2-05>` → Kette Desktop → Fenster → Button, eingerückt; `uix props <id>` → `AutomationId ClickTargetButton`, `patterns: Invoke, …`
- [ ] S2-07 `uix props <id der Checkbox>` → `Toggle.ToggleState  Off`; Checkbox anklicken, erneut → `On`
- [ ] S2-08 `uix at <x> <y>` mit den Koordinaten eines Buttons (aus `tree`) → derselbe Button mit derselben elementId
- [ ] S2-09 **Stale:** `uix props <id>` merken, TestApp schließen, erneut `uix props <id>` → `ElementStale: The element is no longer available …`, Exit 1; noch einmal → `ElementStale: Unknown or expired elementId …`; Daemon läuft weiter (`uix status`)
- [ ] S2-10 **Timeout/Watchdog:** TestApp neu starten, `uix at` auf „Click me“ → id; Button „UI 10 s einfrieren“ klicken, sofort `uix props <id>` → nach ~5 s `Timeout: … may be hung`, Exit 1. Währenddessen in Terminal C `uix tree --depth 1` → antwortet sofort. Nach 10 s `uix props <id>` → wieder normal
- [ ] S2-11 Daemon-Log (Terminal A) nach S2-10 → `WRN element.properties (client #n) timed out`, kein Absturz
- [ ] S2-12 WinForms-TestApp starten, `uix tree --process Uix.TestApp.WinForms.exe --depth 3` → `aid=OkButton`, `aid=NameTextBox`, ListBox mit 5 `listitem`, TreeView mit „Dokumente“ → „Rechnungen“, „Gutschriften“
- [ ] S2-13 `uix pick` über WinForms-„OK“ → Rahmen um den **Button** (nicht um das Fenster), Pick liefert `aid=OkButton`
- [ ] S2-14 **UWP:** Rechner öffnen und einmal anklicken (Vordergrund), dann `uix pick` auf die Taste „7“ → `path:` beginnt mit `window "Rechner"` (Prozess `ApplicationFrameHost.exe`), danach `window "Rechner"` mit Prozess `CalculatorApp.exe`; `uix path <id>` zeigt beide Prozesse
- [ ] S2-15 Mit offenem Rechner: `dotnet test --project tests/Uix.Driver.Uia.Tests --filter-class "Uix.Driver.Uia.Tests.UiaUwpDesktopTests"` → bestanden (nicht übersprungen)
- [ ] S2-16 **Elevated:** Notepad als Administrator starten, `uix tree --process notepad.exe --depth 2` → Fenster erscheint, darunter `! AccessDenied: The target process runs with higher privileges …`; `uix pick` darüber → kein Absturz
- [ ] S2-17 Großer Container: Datei-Explorer mit einem Ordner mit vielen Dateien (≥ 300) in der Detailansicht, `uix tree --process explorer.exe --depth 6 --limit 1000 > tree.txt` → läuft durch, Zeit notieren
- [ ] S2-18 `uix tree --json --depth 1` → jede Zeile ist ein eigenes JSON-Objekt (`{"depth":…,"node":{…}}`)

## S3 – Selektoren
Vorbereitung wie S2 (Daemon in Terminal A, WPF- und WinForms-TestApp offen). Automatisch abgesichert sind Anzahl, Lage, Ablauf und
Ersetzen der Highlight-Rahmen (`CliSelectorDesktopTests`, `HighlightOverlayPoolDesktopTests`). Hier bleibt nur das **Visuelle**.

- [ ] S3-01 `uix highlight 'window[process="Uix.TestApp.Wpf.exe"] >> listitem[name=~"^Rechnung \d+$"]' --duration 10000` → drei **blaue**
  Rahmen exakt um die drei Rechnungs-Einträge, darüber je ein Label `listitem · Rechnung 100x`; nach 10 s weg
- [ ] S3-02 Wie S3-01 mit `--color #00C853 --label Treffer` → grüne Rahmen, Label „Treffer“, gut lesbar (Kontrast Text/Hintergrund)
- [ ] S3-03 `uix highlight 'window[process="Uix.TestApp.Wpf.exe"] >> list[aid="BigList"] > listitem'` → Meldung „first 50 of 500“;
  gerahmt sind nur die **sichtbaren** Zeilen der ListBox (offscreen-Einträge werden übersprungen), keine Rahmen außerhalb der Liste
- [ ] S3-04 Während ein Highlight steht: Maus über die Rahmen bewegen und in die TestApp klicken → Klicks gehen durch (Zähler steigt), kein Fokuswechsel zum Overlay, kein Flackern
- [ ] S3-05 Highlight stehen lassen und `uix pick` starten → Picker-Rahmen (orange) und Highlight (blau) sind unterscheidbar; das Highlight stört den Hit-Test nicht
- [ ] S3-06 `uix highlight --rect 100,100,300,150 --duration 5000` auf Monitor 1 (100 %) und `--rect` mit Koordinaten auf Monitor 2 (150 %) → Rahmenstärke und Label skalieren pro Monitor, Rahmen sitzt pixelgenau
- [ ] S3-07 TestApp mit Highlight verschieben → Rahmen bleibt an alter Stelle (kein Tracking, erwartet), `uix highlight --clear` entfernt ihn sofort
- [ ] S3-08 Element nahe der oberen Bildschirmkante highlighten (TestApp mit `--position 140,0`) → Label wandert in den Rahmen statt aus dem Bild
- [ ] S3-09 `uix validate '>> button[name="OK"]'` mit vielen offenen Apps (Explorer, Edge, VS Code) → Dauer notieren; mit `--timeout 500` → `Timeout`-Meldung statt Hänger, danach `uix status` sofort ok
- [ ] S3-10 `python tools/smoke.py 'window[process="notepad.exe"] >> document'` mit offenem Notepad → `count: 1`, Ausgabe lesbar (Umlaute korrekt)

## S4 – Generator & Modell
Automatisch abgesichert: AK3 auf beiden TestApps (`SelectorGeneratorDesktopTests`, `CliGeneratorDesktopTests`), UWP-Anker gegen
`FakeTree` (`UiaGeneratorProfileTests`). Hier bleibt der Picker (nicht automatisierbar) und die **übrige Testmatrix** für AK3 (≥ 90 %).

- [ ] S4-01 `uix pick` auf „Click me“ (WPF-TestApp) → Ausgabe enthält `selector: window[aid="MainWindow", process="Uix.TestApp.Wpf.exe"] > button[aid="ClickTargetButton"]`, ohne „(not unique)“; der Pick erscheint ohne spürbare Verzögerung (< 1 s nach dem Klick)
- [ ] S4-02 `uix pick` auf „Speichern“ (Gruppe „Generator“) → `selector:` endet auf `>> button[name="Speichern"]` (keine GUID); `uix pick --json` → `model.segments[-1].attributes` enthält `aid` mit `"volatile":true`
- [ ] S4-03 `uix pick` auf das rechte „Übernehmen“ → `>> group[aid="RightGroup"] > button[name="Übernehmen"]`; auf das dritte „Löschen“ → `:nth(3)`
- [ ] S4-04 TestApp schließen und neu starten, den Selektor aus S4-02 mit `uix validate` prüfen → `1 match` (GUID hat sich geändert, Selektor nicht)
- [ ] S4-05 **UWP:** Rechner im Vordergrund, `uix pick` auf „7“ → `selector: window[class="ApplicationFrameWindow"] > window[class="Windows.UI.Core.CoreWindow", process="CalculatorApp.exe"] >> button[aid="num7Button"]`; `uix validate` darauf → `1 match`
- [ ] S4-06 **AK3 Testmatrix:** Notepad, Datei-Explorer, Edge – je 20 sichtbare interaktive Elemente: `uix validate '<window-anker> >> button' --json` (bzw. `menuitem`, `tabitem`, `listitem`, `edit`) für Ids, dann `uix generate <id>` und `uix validate "<text>"` → Quote „1 match für genau dieses Element“ notieren (Ziel ≥ 90 %). Vorab gemessen (2026-11-28, Notepad mit 6 Tabs): 20/20.
- [ ] S4-07 `uix generate <id> --model` für ein Explorer-Element → Modellzeilen plausibel (`[x]` = verwendet), flüchtige Werte (z. B. numerische aids) mit „(volatile)“ markiert
- [ ] S4-08 Pick auf ein Element einer hängenden App (TestApp „UI 10 s einfrieren“, sofort danach picken) → Pick kommt nach spätestens ~3 s ohne Selektor („could not be generated in time“), kein Hänger des Pickers

## S5 – Inspector-Gerüst
Automatisch abgesichert: Start, Verbindung, `system.hello`-Anzeige, Abbruch und automatischer Reconnect der echten
`Uix.Inspector.exe` (`InspectorDesktopTests`, liest die Seite per UIA), Daemon-Autostart, Bridge-Regeln (Session-Wechsel, Navigation
→ Pipe zu → Picker endet), Dev-Bridge-Zugriffsregeln (Token, Origin, Host, 127.0.0.1) und das TS-Client-Interop mit dem echten
Daemon-RPC-Host. Hier bleibt die Optik und der Dev-Workflow im Browser.
`Inspector` steht für `artifacts\bin\Uix.Inspector\debug\Uix.Inspector.exe`.

- [ ] S5-01 `uix stop`, dann `Inspector` starten → Fenster „Uix Inspector“, kurz „Connecting…“, dann grünes „Connected“, Server-Version, Protokoll `v1`, Bridge „WebView2 bridge · daemon started by the Inspector“, Treiber `uia`, Capabilities als Chips; kein weißes Aufblitzen, kein Konsolenfenster
- [ ] S5-02 Optik hell/dunkel: Windows-Farbmodus umschalten → Seite folgt (Kontrast der Status-Pills und Chips gut lesbar); bei 150 % DPI scharf, Layout nicht abgeschnitten
- [ ] S5-03 Bei offenem Inspector `uix stop` → rotes „Disconnected“ mit Grund, „Retrying in N s (without starting the daemon)“ zählt herunter; der Daemon wird **nicht** neu gestartet (`uix status` → not running)
- [ ] S5-04 Danach „Reconnect“ klicken → Daemon startet, „Connected“; alternativ `uix daemon` in einem Terminal starten → der nächste automatische Versuch verbindet ohne Klick
- [ ] S5-05 Rechtsklick/F12 in Debug-Builds → DevTools gehen auf; Konsole ohne CSP-Fehler. Release-Build (`dotnet build -c Release`) → kein Kontextmenü, keine DevTools
- [ ] S5-06 Inspector schließen, während `uix status` läuft → Daemon läuft weiter, Daemon-Log zeigt `client #n ('uix-inspector') disconnected`
- [ ] S5-07 **Dev-Workflow:** Terminal A `npm --prefix src/inspector-web run dev`, Terminal B `Inspector --dev-ws` → Fenstertitel nennt die Bridge-Adresse, Seite kommt vom Vite-Server und ist verbunden; `%LOCALAPPDATA%\Uix\logs\inspector.log` enthält die Browser-URL (`http://localhost:5173/?bridge=…&token=…`)
- [ ] S5-08 Diese URL in Edge/Chrome öffnen → verbunden („Dev WebSocket bridge“); eine Änderung in `src/inspector-web/src/ui/StatusPanel.tsx` erscheint per HMR ohne Neuladen; nach einem vollen Reload verbindet die Seite neu
- [ ] S5-09 Dieselbe URL mit verändertem `token` → „Disconnected“ mit Hinweis auf die Bridge, `inspector.log` zeigt `refused a connection (403: missing or wrong token)`
- [ ] S5-10 `Inspector --dev-url http://example.com:5173/` → Meldungsfenster „must point to this machine“, danach Ende (kein Inspector-Fenster)
- [ ] S5-11 Frontend fehlt (`artifacts\bin\Uix.Inspector\debug\wwwroot` umbenennen) → Fenster zeigt den Hinweis zum Bauen statt einer leeren Seite

## S6 – Tree + Properties + Pick in der GUI
Automatisch abgesichert: Baum-Zustand, Filter, Tastaturnavigation, Abbruch veralteter Property-Requests und Pick-Ablauf (Vitest);
die echte `Uix.Inspector.exe` mit Pick über die Fake-Plattform (Pfad aufgeklappt, Properties, Selektor, Highlight, Abbruch;
`InspectorDesktopTests`); Hit-Test im Inspector-Fenster liefert einen Host-Prozess. Hier bleiben echte globale Hooks, Optik und Gefühl.
Vorbereitung: WPF-TestApp offen, `Inspector` gestartet (Daemon startet automatisch).

- [ ] S6-01 Baum: „Desktop 1“ aufklappen → Top-Level-Fenster erscheinen ohne spürbare Verzögerung; TestApp-Fenster aufklappen → Buttons, Liste; Scrollen in großen Listen (ListBox mit 500 Einträgen) bleibt flüssig, „Load … more“ erscheint erst bei mehr als 500 Kindern
- [ ] S6-02 Tastatur: in den Baum klicken, dann ↑/↓ (Auswahl wandert, bleibt im Sichtfeld), → (aufklappen, dann erstes Kind), ← (zuklappen, dann Elternteil), Pos1/Ende; der Fokusrahmen ist sichtbar
- [ ] S6-03 Schnell mit ↓ durch 20 Elemente blättern → das Property-Panel zeigt am Ende genau das ausgewählte Element (Name/AutomationId passen), kein Flackern alter Werte; Daemon-Log ohne Fehler
- [ ] S6-04 Umschalter Control → Raw → Content → aufgeklappte Pfade bleiben offen, wo die Elemente in der neuen Ansicht vorkommen; Raw zeigt zusätzliche Panes
- [ ] S6-05 Filter „Click“ → nur geladene Treffer samt Pfad, fett markiert, Zähler „n found“; nicht aufgeklappte Teile werden nicht durchsucht (Hinweis bei 0 Treffern); Filter leeren → normaler Baum
- [ ] S6-06 „Pick“ → Statusleiste gelb „Move the mouse…“, beim Hovern über die TestApp `button · Click me #ClickTargetButton · Uix.TestApp.Wpf.exe`; Klick → Inspector kommt nach vorn, Pfad aufgeklappt, „Click me“ markiert und sichtbar, Properties geladen, Selektor im Editor (ab S7) `window[aid="MainWindow", process="Uix.TestApp.Wpf.exe"] > button[aid="ClickTargetButton"]` mit „unique“; Zähler der TestApp bleibt 0
- [ ] S6-07 „Copy“ im Selektor-Panel → „Copied“, Zwischenablage enthält genau den Selektor
- [ ] S6-08 „Pick“, dann `Esc` → „Pick cancelled (Esc).“, kein Overlay, Hooks weg (normal klicken geht); „Pick“, dann in das Inspector-Fenster klicken → „Pick cancelled (clicked into the Inspector).“, nichts wird ausgewählt
- [ ] S6-09 „Pick“, dann per Tab auf „Cancel pick“ und Leertaste → „Pick cancelled.“ (Mausklick auf den Button würde vom Picker geschluckt)
- [ ] S6-10 Pick, während der Inspector minimiert ist (über die Taskleiste) → nach dem Klick ist der Inspector wiederhergestellt und vorn (Fokus evtl. nur blinkend in der Taskleiste: Windows-Regel, notieren)
- [ ] S6-11 „Highlight“ → blauer Rahmen um das gewählte Element für ~3 s; TestApp schließen, dann „Highlight“ bzw. ein anderes Element der TestApp wählen → rote Meldung „no longer exists. Refresh the tree.“, Property-Panel mit „Refresh tree“-Button, der den Baum neu lädt
- [ ] S6-12 Ein Fenster eines **als Administrator** gestarteten Programms aufklappen (Daemon nicht erhöht) → Fehlerzeile mit Hinweis auf den erhöhten Prozess und „Retry“, kein Absturz
- [ ] S6-13 Pick in einer Raw-Ansicht → Pfad der Raw-Ansicht wird aufgeklappt (inkl. Panes, die die Control View überspringt)
- [ ] S6-14 Daemon während der Arbeit stoppen (`uix stop`) → Ansicht wechselt auf den Verbindungsstatus; „Reconnect“ → Baum lädt neu (alte Auswahl ist weg)
- [ ] S6-15 Optik hell/dunkel und 150 % DPI: Baumzeilen nicht abgeschnitten, Auswahl gut sichtbar, Statusleiste lesbar

## S7 – Editor + Attribut-Panel
Automatisch abgesichert: Tokenizer/Highlighting-Klassen, Parse-Debounce und -Abbruch, „kein Validate beim Tippen“, Validate
(Abbruch, Stop, veraltet nach Edit, Syntaxfehler mit Position, Timeout), Panel → `selector.build` (Sequenzierung, späte Antworten,
`>` → `>>`, Operator/Wert/` i`/`:nth`, EmptyModel), Out-of-Sync → Relink (Warnungen, Fehler, Abbruch durch Tippen), Generate (Vitest);
die echte `Uix.Inspector.exe`: Pick → Editor + Panel exakt wie generiert, automatische Validierung mit Treffern pro Segment,
Panel-Checkboxen schreiben den Text um, Validate, „Highlight all“, Treffer im Baum zeigen, Edit → „out of sync“ → Relink,
„Generate selector“ (`InspectorDesktopTests`). Einmal im Browser gegen den echten Daemon und die WPF-TestApp geprüft (Rendering
im Shadow Root, Relink mit `*=`, ` i`, `:nth`). Hier bleiben Optik, Tastatur-Gefühl, Timing und das CSP-Verhalten im WebView2.
Vorbereitung: WPF-TestApp offen, `Inspector` gestartet (Build, nicht `--dev-ws`, damit die CSP gilt).

- [ ] S7-01 Editor ist farbig hervorgehoben (Rollen, `>`/`>>`, Keys, Operatoren, Strings, ` i`, `:nth(…)`, `uia::`), Rahmen/Cursor/Auswahl sichtbar, hell und dunkel; DevTools-Konsole (Debug-Build) ohne CSP-Fehler (CodeMirror-Styles kommen als adoptierte Stylesheets im Shadow Root)
- [ ] S7-02 Tippen `window[aid="MainWindow"] >> button[aid=` → innerhalb eines Augenblicks (≤ 300 ms) rote Wellenlinie/Punktmarke an der Fehlerstelle und Zeile „SyntaxError · col N …“; Hover über die Marke zeigt die Meldung; Weitertippen bis zum gültigen Selektor → „Syntax OK“; während des Tippens erscheint **kein** Highlight und keine Validierung (Daemon-Log: nur `selector.parse`)
- [ ] S7-03 `window >> button[colour="x"]` → `UnknownKey` als Fehler an `colour`; `window >> knopf` → Warnung `UnknownRole`
- [ ] S7-04 `Strg+Enter` bzw. „Validate“ → Trefferzahl und Dauer, Tabelle „Matches per segment“, alle Treffer (max. 50) kurz blau markiert; `window[process="Uix.TestApp.Wpf.exe"] >> list > button` → die Zeile, an der der Selektor bricht, ist rot („breaks here“)
- [ ] S7-05 Nach einem Validate ein Zeichen ändern → Ergebnis sofort grau mit Badge „outdated“ (kein grünes Ergebnis für den neuen Text); `Strg+Enter` → wieder aktuell
- [ ] S7-06 Breiter Selektor (`>> *`) → „first 50 listed“, Trefferzahl vollständig; „Stop“ während eines langen Laufs beendet ihn, das vorige Ergebnis bleibt; Baum-Ids bleiben gültig (danach im Baum weiterklicken → keine `ElementStale`-Fehler)
- [ ] S7-07 Trefferliste: „Show in the tree“ → Pfad klappt auf, Element markiert, Properties geladen; Highlighter-Symbol → nur dieser Treffer markiert; „Highlight all“ → alle Treffer erneut markiert
- [ ] S7-08 Pick auf „Click me“ → Attribut-Panel „in sync“, Segmente `window` und `button` angehakt, beim Button genau `aid` angehakt (AK7: entspricht dem generierten Selektor); automatische Validierung „1 match“
- [ ] S7-09 Im Panel `name` anhaken → Text sofort (≤ 100 ms, ohne Flackern) `… > button[aid="ClickTargetButton", name="Click me"]`, kurz danach automatische Validierung; Segment `window` abwählen → `>> button[…]`; ein Zwischensegment (z. B. bei einem ListBox-Eintrag die Liste) an- und wieder abwählen → `>` wird zu `>>` und zurück
- [ ] S7-10 Operator auf `^=` umstellen, Wert kürzen, „Aa“ anhaken, `:nth` = 2 setzen → Text folgt live (`name^="Cli" i` … `:nth(2)`), schnelles Tippen im Wertfeld hinterlässt den Text des letzten Werts; ein `volatile`-Badge erscheint bei generierten Werten (z. B. WinForms-Klassennamen) mit erklärendem Tooltip
- [ ] S7-11 Frei im Editor tippen → Panel sofort „out of sync“ (gelber Kasten, Panel ausgegraut, nicht bedienbar); „Relink“ → Panel übernimmt Operatoren/Werte/` i`/`:nth` aus dem Text, „in sync“; bei `window >> pane >> button[…]` erscheint die Warnung `UnmappedSegment`, bei einem Selektor auf ein anderes Element `TargetNotMapped`; mit Syntaxfehler bleibt es „out of sync“ mit Hinweis
- [ ] S7-12 „Reset text to panel“ → Text wird wieder aus dem Panel gebaut, „in sync“
- [ ] S7-13 Im Baum ein Element wählen (ohne Pick), „Generate selector“ → Editor und Panel gefüllt; für die Desktop-Wurzel → verständliche Meldung statt Fehler-Stacktrace
- [ ] S7-14 „Copy“ → Zwischenablage enthält genau den Editor-Text; `Strg+Z`/`Strg+Y` im Editor funktionieren, auch nach einem Panel-Update
- [ ] S7-15 Lange Selektoren (mehrere Zeilen umgebrochen) bleiben lesbar, der Editor scrollt ab ~6 Zeilen; Panel und Properties sind bei kleinem Fenster per Scrollen erreichbar; 150 % DPI ohne abgeschnittene Bedienelemente

## S8 – Härtung
_(noch keine Einträge)_

## S9 – MCP
_(noch keine Einträge)_
