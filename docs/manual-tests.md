# Manuelle Tests

Prüfungen, die nur auf einem echten Desktop möglich sind (Overlay, Picker mit echten Hooks, GUI-Optik, DPI, Multi-Monitor,
Apps der Testmatrix). Alles, was sich automatisieren ließ, ist in Unit-, Contract-, Desktop- und CLI-Tests abgesichert (siehe
„Automatisiert abgedeckt“). Vor dem Abschluss einer Phase wird die Liste vollständig durchlaufen.

**Format:** `- [ ] <ID> <Was tun> → <Erwartung>` · optional mit Datum, Build und Ergebnis hinter dem Eintrag.
`uix` steht für `artifacts\bin\Uix.Cli\debug\uix.exe`, `Inspector` für `artifacts\bin\Uix.Inspector\debug\Uix.Inspector.exe`,
`TestApp` für `artifacts\bin\Uix.TestApp.Wpf\debug\Uix.TestApp.Wpf.exe` (WinForms: `…\Uix.TestApp.WinForms\debug\Uix.TestApp.WinForms.exe`).

## Testumgebung
- Windows-Version:
- Monitore / DPI:
- Build / Commit:

## Release-Endtest 1.0.0-rc.1 (S31, gegen `artifacts/release/`)
Der Gesamt-Endtest läuft gegen das gepackte Release, nicht gegen `artifacts\bin`. Danach folgt der Tag `v1.0.0`; Befunde gehen
in `CHANGELOG.md` „Unreleased“.

Vorbereitung:
- `pwsh tools/package.ps1` erzeugt die Artefakte und führt die Smoke-Tests aus (Ende: „All smoke checks passed“).
- `uix-1.0.0-rc.1-win-x64.zip` nach z. B. `C:\Tools\uix` entpacken; im Text unten steht `uix` dann für `C:\Tools\uix\uix.exe`,
  `Inspector` für `C:\Tools\uix\Uix.Inspector.exe`.
- Vorher laufende Daemons beenden: `artifacts\bin\Uix.Cli\debug\uix.exe stop`. Ein Daemon aus `artifacts\mcp` gehört zur
  MCP-Sitzung und wird beim Stoppen neu gestartet.
- Die TestApps kommen weiter aus dem Build (`artifacts\bin\Uix.TestApp.*`).

- [ ] R-01 `SHA256SUMS.txt` mit `Get-FileHash` gegen die Zips/Wheel prüfen → alle Hashes gleich
- [ ] R-02 Im Explorer „Eigenschaften“ von `uix.exe`/`Uix.Inspector.exe` → Produktversion `1.0.0-rc.1+<commit>`, Copyright „Uix contributors“
- [ ] R-03 `uix --version`, `uix status` (ohne Daemon: „not running“), `uix tree --depth 1` (startet den Daemon aus dem Release-Ordner) → `uix status` zeigt Version `1.0.0-rc.1` und Treiber
- [ ] R-04 `Inspector` aus dem Release-Ordner → verbindet sich mit dem laufenden bzw. startet `uix.exe` daneben; Oberfläche vollständig (kein leeres Fenster = `wwwroot` vorhanden); Pick, Baum, Editor wie im Schnelldurchlauf Phase 1
- [ ] R-05 Ohne installierte .NET 10 Desktop Runtime (z. B. frische VM): framework-abhängiges Paket meldet die fehlende Runtime verständlich; ein mit `pwsh tools/package.ps1 -SelfContained` (auf dem Entwicklungsrechner) gebautes Paket läuft dort ohne Runtime
- [ ] R-06 `uix ext install` (echtes HKCU, bewusst) → Ausgabe nennt `C:\Tools\uix\extension`; Extension aus diesem Ordner in Edge laden (Entwicklermodus) → Popup zeigt „Version 1.0.0-rc.1“, nach Freigabe einer Seite `uix ext status` mit verbundener Sitzung; danach `uix ext uninstall`
- [ ] R-07 `uix-extension-1.0.0-rc.1.zip` entpacken und laden → identisch zu R-06 (gleiche ID `ojlnpanoofjepfhkkehjgkmfeggbnkbn`)
- [ ] R-08 Python: frisches venv, `pip install uix_client-1.0.0rc1-py3-none-any.whl`, `UIX_EXE=C:\Tools\uix\uix.exe`, Beispiel aus `README.md` gegen die WPF-TestApp → Treffer, Screenshot geschrieben
- [ ] R-09 Claude Code mit `.mcp.json` auf `C:\Tools\uix\uix.exe mcp` → 14 Tools, `uix_tree_roots` zeigt die Treiberzeile
- [ ] R-10 `README.md` im Paket lesen: Quickstarts funktionieren wie beschrieben (Pfade, Befehle); fehlende Screenshots für die README aufnehmen (`docs/images/`)
- [ ] R-11 Danach die Schnelldurchläufe Phase 1–6 unten mit dem Release-`uix`/`Inspector` (Aktionen: `uix daemon --allow-actions …` aus dem Release-Ordner)
- [ ] R-12 GitHub (nach dem Push): CI-Lauf grün, Artefakt `uix-release` lädt herunter; ein Test-Tag auf einem Fork erzeugt nur ein **Entwurfs**-Release

## Schnelldurchlauf Phase 1 (≈ 10 min)
Für einen ersten Gesamteindruck; die Einträge unten sind die vollständige Checkliste.
Vorbereitung: `dotnet build Uix.slnx`, `uix stop`, beide TestApps starten, dann `Inspector` (startet den Daemon selbst).

1. Inspector zeigt „Connected“, Treiber `uia`, Capabilities inkl. `pause` (S5-01).
2. Baum: „Desktop 1“ → TestApp-Fenster aufklappen, ↑/↓/←/→, Filter „Click“ (S6-01, S6-02, S6-05).
3. „Pick“ → über die WPF-TestApp hovern (Rahmen + Statusleiste), auf „Click me“ klicken → Pfad aufgeklappt, Properties, Selektor
   „unique“, Attribut-Panel „in sync“, automatische Validierung „1 match“; Zähler der TestApp bleibt 0 (S6-06, S7-08).
4. Attribut-Panel: `name` anhaken, Segment `window` abwählen → Text folgt sofort, `>` wird `>>` (S7-09).
5. Editor: einen Tippfehler einbauen → rote Markierung; korrigieren, `Strg+Enter` → Treffer pro Segment, blaue Rahmen (S7-02, S7-04).
6. `F2`: Pick starten, im Datei-Explorer über das Menü „Ansicht“/„Sortieren“ hovern, `F2` → Countdown im Overlay und in der Statusleiste,
   Klick öffnet das Menü; nach 3 s einen Menüeintrag picken (S8-01, S8-02).
7. Hängende App: in der WPF-TestApp „UI 10 s einfrieren“, sofort im Inspector `>> button[aid="OkButton"]` validieren → Treffer in
   ~1 s mit Warnung `PartialResult`; WinForms-Fenster im Baum aufklappen → sofort (S8-04).
8. `Esc` während eines Picks, dann `uix stop` → „Disconnected“, „Reconnect“ verbindet wieder (S6-08, S5-03, S5-04).

## Schnelldurchlauf Phase 2 (≈ 10 min)
Vorbereitung: `dotnet build Uix.slnx`; läuft `uix mcp` aus Claude Code, MCP-Server neu starten (`/mcp`) und `uix stop`, damit
`artifacts/mcp` den neuen Build bekommt; WPF-TestApp starten. `$app` = `window[process="Uix.TestApp.Wpf.exe"]`.

1. **Screenshot CLI:** `uix screenshot "$app >> text[aid=\"ColorSwatch\"]" --out swatch.png --padding 4` → `wrote … (…)`, das Bild zeigt
   rot/grün oben, blau/gelb unten; mit `uix highlight "$app >> text[aid=\"ColorSwatch\"]" --duration 15000` davor wiederholen → kein
   blauer Rahmen im Bild (S10-01, AK-S1).
2. **Inspector-Vorschau:** Inspector starten, „Click me“ im Baum wählen → Vorschau im Detail-Panel, „Refresh“ nimmt neu auf (S10-05).
3. **MCP:** in Claude Code „Mach einen Screenshot vom Button ‚Click me‘ der Uix-TestApp und beschreibe ihn“ → `uix_element_screenshot`,
   Claude beschreibt den Button (S10-06, AK-S2).
4. **Fuzzy:** `uix validate "$app >> button[name~=\"Clik me\"]" --highlight` → 1 Treffer; mit `[name~="Clik me" 0.95]` → 0; im Inspector
   `~=` mit Schwellwertfeld im Attribut-Panel (S11-01, S11-03).
5. **Anker:** `uix validate "$app >> edit:right-of(text[name=\"IBAN:\"])" --highlight` → genau das IBAN-Feld; `uix pick` auf das Feld
   neben „Vorname:“ → Selektor endet auf `:right-of(text[name="Vorname:"])` (S12a-01, S12a-03).
6. **Anker-Pick im Inspector:** Feld neben „Vorname:“ picken, am letzten Segment „Pick anchor“ → „Nachname:“ klicken → zweiter Anker,
   Text sofort aktualisiert, Validierung folgt; erneut „Pick anchor“ und `Esc` → „… The selector is unchanged.“ (S12b-01, S12b-02).
7. **Python:** frisches venv, `pip install ./python`, `uix stop`, Beispielskript (S13-01, S13-02) → Autostart, Treffer, `button.png`,
   `SelectorSyntaxError` mit Position; `Strg+C` während eines langen `wait_for` kehrt sofort zurück (S13-03).

## Schnelldurchlauf Phase 3 (≈ 15 min)
Vorbereitung: `dotnet build Uix.slnx`, `uix stop`; MSAA-TestApp, Swing-TestApp (S17-01) und ein Edge mit eigenem Profil und
Debug-Port (S18-02) starten; dann `Inspector`.

1. Fußzeile: Chips `uia`, `cdp`, `msaa`, `java` (ohne Edge mit Debug-Port: `cdp – unavailable` mit Hinweis) (S18-01).
2. `uix validate "window[name=\"Uix MSAA TestApp\"] >> msaa::list-item[childid=\"2\"]" --highlight` → 1 Treffer, Rahmen sitzt (S16).
3. `uix pick` (kurz, mit Ankündigung) über „Tief“ der Swing-App → `java::push-button[name="Tief"]` (S17-01).
4. Inspector: „Pick driver“ = cdp über der Edge-Seite, danach „Inspect with msaa“ über der MSAA-TestApp (S18-02, S18-03).
5. CDP-Alternative und `exists` im Panel (S18-04, S18-05).
6. Claude Code mit `uix mcp`: Treiberstatus und ein Cross-Tech-Selektor (S18-06).

## Schnelldurchlauf Phase 4 (≈ 15 min)
Vorbereitung: `dotnet build Uix.slnx`, `uix stop` (läuft `uix mcp` aus Claude Code: vorher `/mcp` neu starten); WPF-TestApp mit
`--actions --action-log %TEMP%\wpf-actions.log` und `Uix.TestApp.Msaa.exe --actions` starten. `$w` =
`window[process="Uix.TestApp.Wpf.exe"]`. Nur die TestApps auf die Allowlist setzen (nie eigene Apps, Terminals oder den Browser).

1. **Default-Deny:** `uix tree --depth 1` (Autostart), dann `uix status` → `actions: disabled (read-only)`; `uix click "$w >> button[aid=\"InvokeButton\"]"`
   → Exit 4 mit Startbefehl; mit `--dry-run` → Plan `uia.invoke`, `policy: actionsDisabled` (S19, S22).
2. **Inspector read-only:** `Inspector` → Test-Action-Leiste mit „Read-only daemon“, Fußzeile „Actions read-only“; denselben Selektor in
   den Editor, „Dry run“ → Plan, Checks, `Policy: actionsDisabled` mit Startbefehl; „Execute“ ist ausgegraut (S23-02).
3. **Freischalten:** in einer eigenen Konsole `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --allow-process
   Uix.TestApp.Msaa.exe --replace` → Warnzeile `actions ENABLED …`; der Inspector verbindet neu und zeigt „Actions enabled for …“ (S19-02,
   S23-03).
4. **CLI semantisch:** `uix click "$w >> button[aid=\"InvokeButton\"]"` → grüner Flash `uix · click`, Log `click InvokeButton`, der
   Mauszeiger bleibt stehen (S20-01); `uix type "$w >> edit[aid=\"TextInput\"]" --text-stdin` mit Umlauten (S22-01).
5. **Inspector ausführen:** Test action `invoke`, `type` (Text maskiert), `select` (`ModeCombo`, „item by text“ `Experte`) → Ergebnis mit
   Modus, Methode, Wartezeit, `verified`; das Passwortfeld → `ActionDenied (sensitiveTarget)` (S23-03, S23-04).
6. **MSAA im Hintergrund:** ein anderes Fenster vor die MSAA-App legen, `uix click "window[name=\"Uix MSAA Actions\"] >>
   msaa::push-button[name=\"Ausführen\"]"` → Reaktion im Log, das Fenster bleibt hinten (S21b-01).
7. **Abbruch und Pick-Sperre:** im Inspector auf einen nicht existierenden Selektor mit Wartezeit 30000 „Execute“, dann „Cancel action“
   → sofort zurück, Audit `cancelled`; während eines Picks ist „Execute“ ausgegraut (S23-05, S23-06).
8. **Aufräumen:** Konsole des Daemons mit `Strg+C` beenden bzw. `uix stop`; der nächste Autostart (`uix tree`) ist wieder read-only.
   Mit Ankündigung und Zeit: UIPI (S19-01), Hardware-Abbruch (S20-02/S20-03), MCP-Opt-in (S22-02).

## Schnelldurchlauf Phase 5 (≈ 15 min)
Vorbereitung: `dotnet build Uix.slnx`, `uix stop`; WPF-TestApp mit `--live`, WinForms-TestApp mit `--ocr` und die WPF-TestApp ein
zweites Mal mit `--actions --action-log %TEMP%\wpf-actions.log` starten, dann `Inspector`.

1. **Live refresh:** im Inspector das Fenster „Uix Live TestApp“ aufklappen, in der TestApp `add Neu` / `remove Eintrag 2` (stdin) →
   der Baum folgt ohne „Refresh“, die Auswahl bleibt; `storm 5000` → Inspector bleibt bedienbar (S24-01…03, S24-06).
2. **OCR:** Pane `OcrCanvas` auswählen → „Inspect with ocr“ zeigt Zeilen und Wörter; Treiberwahl „ocr“ + Pick über ein Wort →
   Rahmen sitzt um das Wort; `cover on` → verdeckter Text verschwindet nach „Refresh“ (S25-01, S25-02, S25-04).
3. **Snapshot und Set-of-Mark:** `uix snapshot "window[process=\\"Uix.TestApp.Wpf.exe\\"]"` → lesbare Gliederung mit `e:N`;
   `uix screenshot … --annotate --out %TEMP%\marks.png` → Marken passen zur Legende (S26-01, S26-02).
4. **Recorder aufnehmen:** im Inspector „Start recording“ → `● REC` am Bildschirmrand, „Pick“ und „Execute“ ausgegraut; im
   Aktionsfenster der WPF-TestApp „Click me“, ins Textfeld „Grüße“ tippen, ins Passwortfeld etwas tippen, Checkbox anklicken →
   Schritte erscheinen live mit Selektoren, der Passwortschritt ist „redacted“ ohne Text (S27-01…03).
5. **Bearbeiten und Export:** einen Schritt verschieben, einen löschen, „Validate“ und „Highlight“ an einem Schritt; Tabs Python/C#/
   PowerShell → Code folgt jeder Änderung, „Copy“ legt ihn in die Zwischenablage (S27-05, S27-06).
6. **Stop und Wiedergabe:** „Stop“ → `● REC` verschwindet, Pick wieder frei; den PowerShell-Export als `rec.ps1` speichern, in einer
   eigenen Konsole `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --allow-sensitive-input --pipe uix.rec --replace`,
   dann `$env:UIX_PIPE="uix.rec"; $env:UIX_SECRET_1="…"; pwsh -File rec.ps1` → das Action-Log zeigt dieselben Aktionen (S27-07).
7. **Aufräumen:** Daemon-Konsole mit `Strg+C` beenden, `uix stop`.

## Schnelldurchlauf Phase 6 (≈ 20 min, SAP-Teil nur auf einer SAP-Workstation)
Vorbereitung: `dotnet build Uix.slnx`, `uix stop`; `uix ext install --browser edge` (schreibt HKCU), in Edge `edge://extensions` →
Entwicklermodus → „Entpackt laden“ → `artifacts\browser-extension\prod`; die Web-TestApp (`tests\TestApps\Web`) über `localhost`
ausliefern und `actions.html` öffnen.

1. **Extension verbunden:** Popup zeigt „Daemon verbunden“ (nach `uix status`), Site für `localhost` freigeben; `uix status` zeigt
   `web: ready – edge …` (S28-01, S28-02).
2. **Lesen und Highlight:** `uix validate "window[process=\"msedge.exe\"] >> web::button"` → Treffer; `uix highlight` auf einen Button
   → Rahmen sitzt genau, auch mit Zoom (S28-04).
3. **Inspector:** Treiberliste mit `web` und `sap` samt Hinweisen, Badge `web` im Baum, „Inspect with web“ auf dem Edge-Fenster
   (S29b-04, S30a-13).
4. **Aktionen über `web::`:** privaten Daemon mit Policy (`techs: ["web"]`, `allowedOrigins` = `http://localhost:…/`) starten,
   `uix click --pipe uix.manual …web::button[attr.id="go"]` → Seite reagiert; eine Seite außerhalb der Origins → `originNotAllowed`
   (S29a-01, S29a-04).
5. **Snapshot und Set-of-Mark:** `uix snapshot` und `uix screenshot --annotate` auf dem Edge-Fenster → Gliederung mit `web`-Elementen,
   Marken passen (S29b-02, S29b-03).
6. **SAP lesend:** `uix status` → `sap: ready`; Hover im Inspector über SAP ohne Scripting-Dialog, erst „Inspect with sap“ fragt;
   `uix validate "window[class=\"SAP_FRONTEND_SESSION\"] >> sap::text-field"` → Treffer, Passwortfeld ohne Text (S30a-03…05, S30a-10).
7. **SAP-Aktionen:** Aktions-Daemon wie im S30b-Prüfplan, Reiter anklicken und in ein Feld tippen (S30b-03, S30b-04); ins OK-Code-Feld
   tippen → `okCodeNotAllowed` (S30b-07).
8. **Aufräumen:** Daemon-Konsolen mit `Strg+C` beenden, `uix stop`, Extension entfernen, `uix ext uninstall`.

## Automatisiert abgedeckt (in S8 aus der Liste entfernt)
| Eintrag | abgesichert durch |
|---|---|
| S1-01 `uix status` ohne Daemon, S1-14 Autostart | `CliDesktopTests.Status_reflects_the_auto_started_daemon` |
| S1-13 zweiter Daemon → Exit 3 | `CliAutomationDesktopTests.Second_daemon_in_the_session_exits_with_3` |
| S1-18 Hover über erhöhte App | durch S2-16 ersetzt (dort inkl. `uix pick`) |
| S1-19 `daemon.json` entfernt | `DiscoveryFileTests`, `CliDesktopTests` (stop/status) |
| S2-01, S2-02, S2-18 `uix tree` (Text, `--process`, `--json`) | `CliDesktopTests.Tree_*`, `UiaTreeDesktopTests` |
| S2-03 500 Kinder | `UiaTreeDesktopTests.Children_of_a_500_item_list_cost_little_more_than_the_bare_UIA_call` |
| S2-04 Raw-Ansicht | `UiaTreeDesktopTests.Cached_children_match_the_tree_walker_of_the_same_view`, `Raw_path_…` |
| S2-06, S2-07, S2-08 `path`/`props`/`at`, Toggle als Enum | `CliDesktopTests.At_path_and_props_…`, `Toggle_state_is_reported_as_enum_name` |
| S2-09 Stale | `CliDesktopTests.Closed_app_yields_ElementStale_and_bad_ids_InvalidParams`, `UiaElementServiceDesktopTests` |
| S2-10, S2-11 Timeout/Watchdog | `CliDesktopTests.Hung_app_yields_Timeout_…`, `UiaHangDesktopTests`, `UiaWorkerLaneDesktopTests` |
| S2-12 WinForms-Baum | `UiaOtherFrameworksDesktopTests`, `CliGeneratorDesktopTests` |
| S3-10 `smoke.py` | `SmokeScriptDesktopTests` (inkl. Umlaute) |

## S1 – Skelett + Picker
Vorbereitung: `dotnet build Uix.slnx`; Terminal A: `uix daemon` (Log sichtbar); WPF-TestApp offen; Terminal B für `uix pick`.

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
- [ ] S1-15 DPI: TestApp auf Monitor mit 100 % und auf Monitor mit 150 % → Rahmen sitzt jeweils pixelgenau, Label skaliert mit
- [ ] S1-16 Monitorübergreifend hovern (Element auf Monitor 2, Daemon auf Monitor 1 gestartet) → Rahmen korrekt
- [ ] S1-17 Notepad, Rechner (UWP), Datei-Explorer, Edge: Hover zeigt plausible Elemente; Klick wird geschluckt

## S2 – Baum & Properties
Vorbereitung wie S1. Alle Befehle außer `uix pick` sind lesend und installieren keine Hooks.

- [ ] S2-05 `uix pick`, auf „Click me“ klicken → Ausgabe enthält `path:    window "Uix TestApp (WPF)" > button "Click me"`
- [ ] S2-13 `uix pick` über WinForms-„OK“ → Rahmen um den **Button** (nicht um das Fenster), Pick liefert `aid=OkButton`
- [ ] S2-14 **UWP:** Rechner öffnen und einmal anklicken (Vordergrund), dann `uix pick` auf die Taste „7“ → `path:` beginnt mit `window "Rechner"` (Prozess `ApplicationFrameHost.exe`), danach `window "Rechner"` mit Prozess `CalculatorApp.exe`; `uix path <id>` zeigt beide Prozesse
- [ ] S2-15 Mit offenem Rechner: `dotnet test --project tests/Uix.Driver.Uia.Tests --filter-class "Uix.Driver.Uia.Tests.UiaUwpDesktopTests"` → bestanden (nicht übersprungen)
- [ ] S2-16 **Elevated:** Notepad als Administrator starten, `uix tree --process notepad.exe --depth 2` → Fenster erscheint, darunter `! AccessDenied: The target process runs with higher privileges …`; `uix pick` darüber → kein Absturz/Hänger
- [ ] S2-17 Großer Container: Datei-Explorer mit einem Ordner mit vielen Dateien (≥ 300) in der Detailansicht, `uix tree --process explorer.exe --depth 6 --limit 1000 > tree.txt` → läuft durch, Zeit notieren

## S3 – Selektoren
Vorbereitung wie S2 (WPF- und WinForms-TestApp offen). Automatisch abgesichert sind Anzahl, Lage, Ablauf und Ersetzen der
Highlight-Rahmen (`CliSelectorDesktopTests`, `HighlightOverlayPoolDesktopTests`). Hier bleibt nur das **Visuelle**.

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
- [ ] S3-09 `uix validate '>> button[name="OK"]'` mit vielen offenen Apps (Explorer, Edge, VS Code) → Dauer notieren (ab S8 parallel pro Prozess); mit `--timeout 500` → `Timeout`-Meldung statt Hänger, danach `uix status` sofort ok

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
- [ ] S4-08 Pick auf ein Element einer hängenden App (TestApp „UI 10 s einfrieren“, sofort danach picken) → Pick kommt nach spätestens ~3 s ohne Selektor („could not be generated in time“), kein Hänger des Pickers (ab S8 gilt das Budget auch für `path:`)

## S5 – Inspector-Gerüst
Automatisch abgesichert: Start, Verbindung, `system.hello`-Anzeige, Abbruch und automatischer Reconnect der echten
`Uix.Inspector.exe` (`InspectorDesktopTests`, liest die Seite per UIA), Daemon-Autostart, Bridge-Regeln (Session-Wechsel, Navigation
→ Pipe zu → Picker endet), Dev-Bridge-Zugriffsregeln (Token, Origin, Host, 127.0.0.1) und das TS-Client-Interop mit dem echten
Daemon-RPC-Host. Hier bleibt die Optik und der Dev-Workflow im Browser.

- [ ] S5-01 `uix stop`, dann `Inspector` starten → Fenster „Uix Inspector“, kurz „Connecting…“, dann grünes „Connected“, Server-Version, Protokoll `v1`, Bridge „WebView2 bridge · daemon started by the Inspector“, Treiber `uia`, Capabilities als Chips (inkl. `pause`); kein weißes Aufblitzen, kein Konsolenfenster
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
die echte `Uix.Inspector.exe` mit Pick über die Fake-Plattform (Pfad aufgeklappt, Properties, Selektor, Highlight, Abbruch, F2-Pause;
`InspectorDesktopTests`); Hit-Test im Inspector-Fenster liefert einen Host-Prozess. Hier bleiben echte globale Hooks, Optik und Gefühl.
Vorbereitung: WPF-TestApp offen, `Inspector` gestartet (Daemon startet automatisch).

- [ ] S6-01 Baum: „Desktop 1“ aufklappen → Top-Level-Fenster erscheinen ohne spürbare Verzögerung; TestApp-Fenster aufklappen → Buttons, Liste; Scrollen in großen Listen (ListBox mit 500 Einträgen) bleibt flüssig, „Load … more“ erscheint erst bei mehr als 500 Kindern
- [ ] S6-02 Tastatur: in den Baum klicken, dann ↑/↓ (Auswahl wandert, bleibt im Sichtfeld), → (aufklappen, dann erstes Kind), ← (zuklappen, dann Elternteil), Pos1/Ende; der Fokusrahmen ist sichtbar
- [ ] S6-03 Schnell mit ↓ durch 20 Elemente blättern → das Property-Panel zeigt am Ende genau das ausgewählte Element (Name/AutomationId passen), kein Flackern alter Werte; Daemon-Log ohne Fehler
- [ ] S6-04 Umschalter Control → Raw → Content → aufgeklappte Pfade bleiben offen, wo die Elemente in der neuen Ansicht vorkommen; Raw zeigt zusätzliche Panes
- [ ] S6-05 Filter „Click“ → nur geladene Treffer samt Pfad, fett markiert, Zähler „n found“; nicht aufgeklappte Teile werden nicht durchsucht (Hinweis bei 0 Treffern); Filter leeren → normaler Baum
- [ ] S6-06 „Pick“ → Statusleiste gelb „Move the mouse…“, beim Hovern über die TestApp `button · Click me #ClickTargetButton · Uix.TestApp.Wpf.exe`; Klick → Inspector kommt nach vorn, Pfad aufgeklappt, „Click me“ markiert und sichtbar, Properties geladen, Selektor im Editor `window[aid="MainWindow", process="Uix.TestApp.Wpf.exe"] > button[aid="ClickTargetButton"]` mit „unique“; Zähler der TestApp bleibt 0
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
„Generate selector“ (`InspectorDesktopTests`). Hier bleiben Optik, Tastatur-Gefühl, Timing und das CSP-Verhalten im WebView2.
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
Automatisch abgesichert: Worker pro Prozess (hängende WPF-App blockiert weder einen parallelen Aufruf an WinForms noch `>> …`;
`UiaWorkerLaneDesktopTests`, `WorkerPoolTests`), Shutdown-Race (`DaemonRpcTests`), Pick-Budget für Pfad und Selektor
(`PickerServiceTests`), verschachtelte `>>`-Kontexte (`SelectorMatcherTests` gegen `FakeTree`), F2-Logik (`PickerInputFilterTests`,
`PickerServiceTests`, Vitest, `InspectorDesktopTests`), UIA2 (`UiaAutomation2DesktopTests`, `CliAutomationDesktopTests`), NFRs
(`NfrDesktopTests`: Overlay p95 35 ms; `CliNfrDesktopTests`: Start ~310 ms, Leerlauf 69 MB). Hier bleiben echte Hooks, Menüs der
Testmatrix und das Gefühl.

- [ ] S8-01 **F2 mit echtem Menü:** Datei-Explorer öffnen, `uix pick`, über das Menüband/die Schaltfläche „Sortieren“ (bzw. Notepad „Datei“)
  hovern, `F2` → Terminal `paused 3 s (F2)…`, Label des Rahmens zählt „Paused · 3 s … 2 s … 1 s · clicks go to the app“ herunter; währenddessen
  auf „Sortieren“ klicken → das Menü **öffnet sich** (Klick erreicht die App); nach 3 s über einen Menüeintrag hovern → Rahmen um den
  Eintrag, Klick → `picked: menuitem …` mit Selektor, der Klick wird geschluckt
- [ ] S8-02 **F2 im Inspector:** „Pick“, über die TestApp hovern, `F2` → Statusleiste „Paused (F2) · picking resumes in 3/2/1 s“ mit
  blauem Balken links und dem Hinweis „Clicks go to the app now…“; danach wieder die Hover-Anzeige, ohne die Maus zu bewegen
- [ ] S8-03 `F2` im Explorer, während ein Pick läuft → Explorer startet **kein** Umbenennen (F2 wird geschluckt); zweimal `F2` im Abstand
  von 2 s → Countdown beginnt neu bei 3; `Esc` während der Pause → „Pick cancelled (Esc).“, Rahmen weg
- [ ] S8-04 **Hängende App:** WPF- und WinForms-TestApp offen, in der WPF-TestApp „UI 10 s einfrieren“, sofort danach im Inspector
  `>> button[aid="OkButton"]` validieren → nach ~1 s „1 match“ mit Warnung `PartialResult … Uix.TestApp.Wpf.exe … did not respond`;
  das WinForms-Fenster im Baum aufklappen und Properties wählen → sofort; „Pick“ über die WinForms-App → Rahmen folgt flüssig,
  über der WPF-App erscheint kein neuer Rahmen (kein Hänger des Pickers)
- [ ] S8-05 **UIA2:** `uix stop`, `uix daemon --automation uia2` in Terminal A → Log `UI Automation backend: UIA2 (managed)`; `uix status`
  zeigt `uia2`; Inspector verbinden → Pick auf „Click me“ liefert denselben Selektor wie mit UIA3; Rechner/Explorer kurz hovern (Ergebnis
  notieren, UIA2 kennt manche moderne Provider schlechter); danach `uix stop`
- [ ] S8-06 Daemon-Log nach ≥ 60 s ohne Zugriff auf eine App → `UIA worker lane pNNN closed (idle)`; danach dieselbe App im Baum
  aufklappen → funktioniert ohne Fehler
- [ ] S8-07 Pause-Label bei 150 % DPI und am oberen Bildschirmrand lesbar, nicht abgeschnitten

## S9 – MCP
Automatisch abgesichert: alle Tools über stdio (`McpServerTests` in-process, `McpStdioTests` mit echter `uix.exe mcp` gegen den
Test-Daemon, inkl. `uix_pick` über die Fake-Plattform), stdout-Hygiene Byte für Byte (kein BOM, nur LF, jede Zeile JSON-RPC 2.0),
Ende bei stdin-EOF (gemessen 13–35 ms, auch mit laufendem Pick bzw. hängendem Aufruf; der Daemon beendet Picker und Requests),
Autostart und Daemon-Verlust (`McpDesktopTests`, AK-M2), Selektor/Highlight/Generator gegen die WPF-TestApp (`McpDesktopTests`,
AK-M1 ohne echten Pick), Tool-Schemas = Protokoll-Export (`McpToolSchemaTests`, `SchemaExportContractTests`).
Hier bleibt der echte Host (Claude Code) mit echten Hooks.
Vorbereitung: `dotnet build Uix.slnx`, `uix stop`, WPF-TestApp starten, Claude Code im Repo-Wurzelverzeichnis starten
(`.mcp.json` → `artifacts\mcp\uix.exe mcp`, Freigabe des Projekt-Servers bestätigen).

- [ ] S9-01 `/mcp` in Claude Code → Server `uix` „connected“ mit 12 Tools (ab S10); `claude mcp get uix` zeigt `artifacts/mcp/uix.exe mcp`
- [ ] S9-02 **AK-M1:** Prompt „Finde in der Uix-TestApp den Button ‚Click me‘ per Selektor und markiere ihn“ → Claude ruft
  `uix_selector_validate` (1 Treffer) und `uix_highlight` auf; blauer Rahmen um „Click me“ für ~3 s; `uix status` zeigt den
  (transparent gestarteten) Daemon
- [ ] S9-03 **AK-M1 Pick:** Prompt „Ich picke ein Element, erzeuge einen eindeutigen Selektor dafür“ → Claude ruft `uix_pick` auf, der
  rote Rahmen folgt der Maus; Klick auf die Checkbox „Newsletter“ → Klick wird geschluckt (Checkbox bleibt aus), Claude zeigt einen
  Selektor „unique, validated“ mit `aid="NewsletterCheckBox"`
- [ ] S9-04 `uix_pick` starten lassen und `Esc` drücken → Claude meldet „The user cancelled the pick (Esc)“; keine Hooks, kein Overlay übrig
- [ ] S9-05 **AK-M2:** Während der Sitzung `uix stop` in einem Terminal → der nächste Uix-Aufruf von Claude meldet „The Uix daemon has
  stopped (connection lost) …“ (kein Hänger); der übernächste startet den Daemon neu und funktioniert
- [ ] S9-06 Claude Code beenden (`/exit`) → im Task-Manager kein `uix.exe mcp` mehr; der Daemon (`uix.exe daemon`) läuft weiter bis `uix stop`
- [ ] S9-07 Während Claude Code läuft: `dotnet build Uix.slnx` → Build grün mit der Meldung „uix: artifacts/mcp is in use … left
  unchanged“; nach Neustart des Servers (`/mcp`) und `uix stop` aktualisiert der nächste Build den Spiegel

## S10 – Element-Screenshots
Automatisch abgesichert: PNG-Encoder (alle Filter, CRC, Determinismus, Full-HD-Budget) und Box-Filter-Verkleinerung gegen einen
unabhängigen Test-Decoder (`PngEncoderTests`, `ImageScalerTests`); Padding, Clipping am virtuellen Bildschirm, Größengrenzen,
Verdeckungsprobe, Fehler und Abbruch über die Pipe (`ScreenshotRpcTests`); echte Aufnahme der Farbfläche der WPF-TestApp mit
Ausrichtung, Verkleinerung, Highlight- und Picker-Overlay **nicht** im Bild (mit Gegenprobe ohne `WDA_EXCLUDEFROMCAPTURE`) und
Verdeckung durch die WinForms-TestApp (`ScreenshotDesktopTests`); `uix screenshot` mit Selektor, `e:N`, `--rect`, `--out -`,
`--json`, Mehrdeutigkeit und Fehlern (`CliScreenshotDesktopTests`); `uix_element_screenshot` mit `ImageContent`, Text,
`structuredContent` ohne `data`, MCP-Grenzen (`McpServerTests`); Vorschau im Inspector unter der Build-CSP (`InspectorDesktopTests`,
Vitest). Die Pixel-Tests starten die WPF-TestApp mit `--software-rendering` (siehe S10-02).

- [ ] S10-01 **DPI/Monitore:** `uix screenshot "window[process=\"Uix.TestApp.Wpf.exe\"] >> text[aid=\"ColorSwatch\"]" -o swatch.png`
  auf einem Monitor mit 100 % und einem mit 150 % (TestApp jeweils dorthin schieben) → das Bild zeigt genau die vier Farbflächen
  (rot/grün oben, blau/gelb unten) ohne Rand der Umgebung; bei 150 % ist es 96 × 48 px
- [ ] S10-02 **Hardware-Rendering:** WPF-TestApp normal (ohne `--software-rendering`) starten und dieselbe Aufnahme machen → die Farben
  stimmen (in automatisierten Hintergrundsitzungen war hardware-gerenderter WPF-Inhalt weiß, auch per `PrintWindow`)
- [ ] S10-03 **Overlay-Ausschluss (Nebenwirkung):** `uix highlight --rect 100,100,300,200 --duration 20000`, dann Windows-Snipping-Tool
  (`Win+Shift+S`) über den Rahmen → der blaue Rahmen fehlt im Snip (gewollt: `WDA_EXCLUDEFROMCAPTURE`), auf dem Bildschirm ist er sichtbar
- [ ] S10-04 **Verdeckung:** ein anderes Fenster halb über die Farbfläche schieben, `uix screenshot … -o x.png` → Warnung
  `occluded` auf stderr, das Bild zeigt das verdeckende Fenster
- [ ] S10-05 **Inspector-Vorschau:** Element im Baum wählen → Panel „Screenshot“ zeigt eine scharfe, nicht verzerrte Vorschau (lange
  Kante ≤ 480 px, im schmalen Panel verkleinert); „Refresh“ nimmt neu auf. Nach einem Pick kann der Inspector selbst das Element
  verdecken (Hinweis „Partly covered …“) – Refresh, sobald das Ziel sichtbar ist. Hell/Dunkel-Modus: Rahmen der Vorschau sichtbar
- [ ] S10-06 **Claude Code:** Prompt „Mach einen Screenshot vom Button ‚Click me‘ der Uix-TestApp und beschreibe ihn“ → Claude ruft
  `uix_selector_validate` und `uix_element_screenshot` auf und beschreibt einen grauen Button mit „Click me“ (das Bild kommt beim
  Modell an)
- [ ] S10-07 Minimierte TestApp: `uix screenshot <e:N des Buttons> -o x.png` → `NotCapturable … offscreen …` (Exit 1), kein Hänger


## S11 – Unscharfe Treffer (`~=`)
Automatisch abgesichert: Score, Normalisierung (NFC, Leerraum, ` i`, Codepoints, einzelne Surrogates), OSA-Band gegen die volle
Matrix (Zufallstest), Schwellwert-Arithmetik (genau 0.8 trifft), > 1024-Codepoint-Regel und das NFR-Budget (10 000 Vergleiche à 64
Zeichen ≤ 100 ms) in `FuzzySimilarityTests`; Grammatik, Fehlerpositionen, kanonische Form, `FuzzyLooksLikeRegex` und Matcher gegen
`FakeTree` (`FuzzySelectorTests`), Modell/Relink/Build (`SelectorModelTests`, `GeneratorRpcTests`), `selector.parse/validate`
über die Pipe (`SelectorRpcTests`), Contract (`SerializationContractTests`), MCP-Kurzreferenz (`McpServerTests`), `uix validate`
mit Tippfehler-/Umlautvarianten, Schwellwert und ` i` gegen die echte WPF-TestApp (`CliSelectorDesktopTests`), Tokenizer, Panel-Logik
und Capability (Vitest) sowie Operator-Auswahl und Schwellwertfeld im Inspector (`InspectorDesktopTests`).

- [ ] S11-01 **Editor-Optik:** Im Inspector `window[process="Uix.TestApp.Wpf.exe"] >> button[name~="Speicern" 0.7 i]` tippen →
  `~=` ist als Operator, `0.7` als Zahl und `i` als Flag eingefärbt (wie bei `:nth(…)` bzw. ` i`), keine roten Marker; „Validate“ → 1 Treffer
- [ ] S11-02 **Warnung:** `… >> button[name~="^Speichern$"]` tippen → gelbe Wellenlinie unter `~=` mit „Did you mean '=~'?“
- [ ] S11-03 **Panel:** Button „Speichern“ picken, im Attribut-Panel bei `name` den Operator `~=` wählen → daneben erscheint ein
  Zahlenfeld (leer, Platzhalter 0.8); Pfeiltasten/Spinner ändern in 0.05-Schritten, „0.“ lässt sich ohne Zurückspringen weitertippen;
  zurück auf `=` → das Feld verschwindet, der Text enthält keinen Schwellwert mehr. Hell/Dunkel-Modus: Feld lesbar, Tabelle nicht breiter
  als das Panel
- [ ] S11-04 **Claude Code:** Prompt „Finde in der Uix-TestApp den Button ‚Ubernehmen‘, auch wenn ich mich vertippt habe“ → Claude nutzt
  `~=` (aus der Kurzreferenz) und findet die zwei Buttons „Übernehmen“

## S12a – Räumliche Anker und `labeledby`
Automatisch abgesichert: Grammatik, Fehlerpositionen, kanonische Form und Geometrie (Relationen, Toleranz, Abstände, Container),
Abstandssortierung, `:nth`, UND-Verknüpfung, Auswertung pro Kontext, `AmbiguousAnchor`/`AnchorNotFound`/`MissingBounds` gegen
`FakeTree.WithForm` (`SpatialSelectorTests`); Generator-Schritt 4b, `labeledby`-Vorrang, Relink/Build mit Ankern und `selector.anchor`
(`SpatialGenerationTests`); Protokoll über die Pipe (`SelectorRpcTests`, `GeneratorRpcTests`), Contract (`SerializationContractTests`),
MCP-Kurzreferenz und Anker-Zählung (`McpServerTests`), Tokenizer (Vitest); gegen das neue TestApp-Formular: Anker und `labeledby` im
Treiber (`UiaSelectorDesktopTests`), AK-A1/AK3 im Generator-Audit (`SelectorGeneratorDesktopTests`), `uix validate`/`uix generate`
(`CliSelectorDesktopTests`).

- [ ] S12a-01 **Anker sichtbar machen:** `uix validate "window[process=\"Uix.TestApp.Wpf.exe\"] >> edit:right-of(text[name=\"IBAN:\"])" --highlight`
  → genau das IBAN-Feld ist markiert; dasselbe mit `:below(text[name="Kommentar:"])` markiert das Kommentarfeld
- [ ] S12a-02 **DPI:** TestApp auf einen Monitor mit 150 % schieben und S12a-01 wiederholen → dieselben Treffer (Rechtecke physisch)
- [ ] S12a-03 **Pick ohne Namen:** `uix pick` auf das Feld neben „Vorname:“ → der gezeigte Selektor endet auf
  `>> edit:right-of(text[name="Vorname:"])`; auf das Feld neben „Benutzername:“ → `>> edit[labeledby="Benutzername:"]`
- [ ] S12a-04 **Editor-Optik:** Im Inspector `… >> edit:near(> text[aid="x"], 40):nth(1)` tippen → `:near` und `:nth` als Pseudo, Klammern,
  Anker-Rolle/Filter, `40` als Zahl eingefärbt; eine unbekannte Relation (`:under(`) zeigt die Fehlermeldung mit den fünf Namen
- [ ] S12a-05 **Claude Code:** Prompt „Finde in der Uix-TestApp das Eingabefeld rechts vom Label ‚Nachname:‘“ → Claude nutzt
  `edit:right-of(text[name="Nachname:"])` (aus der Kurzreferenz) und findet genau ein Feld

## S12b – Anker im Inspector

Automatisiert abgesichert (Vitest gegen den Fake-Daemon, `InspectorDesktopTests.Pick_anchor_adds_a_spatial_anchor_and_validates`):
Anker-Anzeige, Panel-Edits über `selector.build`, Anker-Pick mit `selector.anchor` (Esc, Abbrechen, Klick ins Inspector-Fenster,
Fehlerfall), Anker-Zählung und Warnungen im Validate-Ergebnis, „out of sync“/Relink mit Ankern, `labeledby` im Panel. Offen bleibt nur
das Sichtbare mit echten Hooks:

- [ ] S12b-01 **Anker-Pick echt:** Inspector starten, in der WPF-TestApp das Feld neben „Vorname:“ picken (Selektor endet schon auf
  `:right-of(…)`), im Attribut-Panel am letzten Segment „Pick anchor“ → Statusleiste zeigt deutlich „Picking anchor for edit …“
  (Akzentstreifen), das Panel den Hinweis-Banner; Klick auf das Label „Nachname:“ → ein zweiter Anker zu `text[name="Nachname:"]`
  erscheint (Relation je nach Layout, z. B. `:near`), der Text aktualisiert sich ohne spürbare Verzögerung (AK-A2), die Validierung folgt
- [ ] S12b-02 **Abbruch:** „Pick anchor“, dann `Esc` bzw. Klick ins Inspector-Fenster → Meldung „… The selector is unchanged.“, Editor,
  Panel und Baum-Auswahl bleiben wie vorher; danach wirkt ein normales „Pick“ wieder als neues Ziel
- [ ] S12b-03 **Panel-Optik:** Anker-Tabelle (Checkbox, Relation `:right-of`…`:near`, Anker-Text, `Max px` mit Platzhalter `100` bei
  `:near` bzw. `any`, Papierkorb) in hellem und dunklem Theme lesbar; ein halb getippter Anker-Text zeigt die Build-Diagnose mit Position
- [ ] S12b-04 **Validate-Anzeige:** `window[process="Uix.TestApp.Wpf.exe"] >> edit:near(text[name="Links"])` o. ä. validieren → unter dem
  Segment „anchor 1: … → n“ mit Hinweis „ambiguous“/„not found“, die Warnungen `AmbiguousAnchor`/`AnchorNotFound`/`MissingBounds` mit
  verständlichem Zusatztext
- [ ] S12b-05 **`labeledby`:** Feld neben „Benutzername:“ picken → Segment heißt „edit Benutzername:“, `labeledby` steht als normales
  Attribut im Panel und lässt sich an-/abhaken und umschreiben

## S13 – Python-Client
Automatisch abgesichert: generierte Typen, Fehlerklassen und Hash gegen das Schema (`PythonClientContractTests`, `test_types`);
Discovery, `uix.exe`-Suche und Start-Flags (`test_discovery`); gegen den `TestDaemon` mit Fake-Plattform: Hello ≤ 200 ms, typisierte
Ergebnisse und Exceptions, Screenshot, Fuzzy/Anker, Generate/Build-Rundreise, parallele Aufrufe neben einem hängenden, Client-Timeout
und `cancel` ≤ 100 ms mit `$/cancelRequest` (vom Daemon gezählt), `close()` mit wartenden Aufrufen, Notifications, `wait_for`/
`wait_for_gone` inkl. Timeout-Meldung und Abbruch (`test_fake_daemon`); stummer Daemon (`test_mute_daemon`); pytest-Plugin inkl. Opt-in
(`tests/pytest_suite`); Wheel in frischem venv ohne Index (`PythonClientTests`); Autostart, `wait_for`, Fuzzy, Anker, Screenshot und
Exceptions gegen die echte WPF-TestApp (`PythonClientDesktopTests`).

- [ ] S13-01 **Installation mit Netz:** `python -m venv $env:TEMP\uixvenv`, dann `& $env:TEMP\uixvenv\Scripts\python -m pip install ./python`
  (aus dem Repo-Root) → installiert nur `uix-client` (`pip list`: `pip`, `uix-client`); `setuptools` wird nur in die Build-Umgebung geladen
- [ ] S13-02 **Beispielskript:** WPF-TestApp offen, `uix stop`, `$env:UIX_EXE = "$PWD\artifacts\bin\Uix.Cli\debug\uix.exe"`, das Skript
  aus `python/README.md` mit dem venv-Python ausführen → Daemon startet (`uix status`), Treffer und Selektor werden ausgegeben,
  `button.png` zeigt den Button, der Syntaxfehler nennt Position und erwartete Zeichen
- [ ] S13-03 **Strg+C:** `client.wait_for('window[process="Uix.TestApp.Wpf.exe"] >> button[name="Gibt es nicht"]', timeout=60)` in einer
  interaktiven Python-Sitzung, nach 2 s `Strg+C` → `KeyboardInterrupt` sofort, der Client bleibt benutzbar (`client.tree_roots()`)
- [ ] S13-04 **pytest im eigenen Projekt:** Ordner mit `conftest.py` (`pytest_plugins = ["uix.pytest"]`) und einem Test
  `def test_ok(wait_for): assert wait_for('window[process="Uix.TestApp.Wpf.exe"]').name` → `pytest` grün; ohne die `conftest.py`
  meldet pytest „fixture 'wait_for' not found“ (kein Auto-Plugin)

## S14 – Driver-Router und Multi-Tech-Selektoren (Phase 3)
Automatisch abgesichert: Tech-Wechsel, Namensräume, `[key]`, Anker-Scoping, Kette und Generator über die Tech-Grenze gegen `FakeTree` mit
`FakeForeignDriver` (`MultiTechSelectorTests`, inkl. AK-T1 „ohne Präfix unverändert“); Router mit Fakes: Stitching, `alternateTechs`, Pfade,
Claims und Cache, Hit-Test mit `primary`/`tech`, Fallback mit einmaligem Log, `UnsupportedTech`, Registry-Freigabe, `driverStatus`,
Picker-Vorliebe, Validate/Generate/Build/Model über RPC (`MultiTechRoutingTests`); AK-T2 mit echtem UIA und dem Panel `ForeignHostPanel`
der WinForms-TestApp als Andockpunkt, inkl. Picker-Übergabe über die Fake-Plattform (`MultiTechDesktopTests`); `uix at --tech`,
`uix status` (`CliDesktopTests`); MCP-Argument `tech` (`McpServerTests`).

- [ ] S14-01 **Picker unverändert:** `uix pick` über WPF-/WinForms-TestApp, Notepad und Edge → Overlay und Labels wie in Phase 2 (keine
  Fremdtreiber in `uix.exe` bis S15, also nirgends ein Tech-Präfix im Label)
- [ ] S14-02 **`uix status`** zeigt `capabilities: …, multitech`; `uix pick --tech java` endet sofort mit `UnsupportedTech` und hinterlässt
  keine Hooks (der nächste Klick erreicht die App)

## S15 – Chromium/CDP-Treiber (Phase 3)
Automatisch abgesichert: Allowlist als Vertrag (keine CDP-Methode außerhalb der Allowlist im Produktcode, Verbotenes wird nie gesendet,
`Runtime.evaluate` nur mit festem Ausdruck und `throwOnSideEffect`), Verbindung (Zuordnung, Fehler, 2-s-Timeout pro Kommando, hängende
Session schlägt danach sofort fehl, Schließen), Loopback-Prüfung von Konfiguration/Umgebung/`DevToolsActivePort`, Discovery über die
Loopback-Ports der Render-Widget-Prozesse, Koordinaten-Umrechnung inkl. Probe-Werten, Seiten↔Fenster-Zuordnung, Treiber gegen einen
skriptbaren Fake-Browser (`CdpDriverProtocolTests`: Views, Shadow-DOM, Frames/OOPIF, Rechtecke, Scroll-Clipping, AX bei Bedarf, Hänger,
Stale, Generator); gegen ein privates Edge (eigenes Temp-Profil, `--remote-debugging-port=0`): Stitching, Pfade, Selektoren, AK-C1
(Generator 100 % eindeutig), AK-C2 (≤ 2 px zu UIA bei Skalierung 1,0/1,5, Zoom 125 % und beidem), zwei Tabs, AK-C3 (Browser beendet,
hängender Renderer), Hit-Test durch das OOPIF (`Uix.Driver.Cdp.Tests`); echte `uix.exe` mit Auto-Discovery (`CliCdpDesktopTests`).

- [ ] S15-01 **Alltagsbrowser mit eigenem Profil:** Edge (oder Chrome) mit
  `msedge --remote-debugging-port=0 --user-data-dir=%TEMP%\uix-edge` starten, eine beliebige Website öffnen, `uix status` → `drivers: uia,
  cdp`, darunter `cdp: ready – http://127.0.0.1:<port> (msedge.exe …)`; `uix validate "window[process=\"msedge.exe\"] >> cdp::a"` findet
  die Links der sichtbaren und der Hintergrund-Tabs (diese `offscreen`); `uix generate` auf einen Treffer liefert einen eindeutigen
  Selektor. Der **normale** Edge des Users (Standardprofil) erscheint dabei nie als Endpoint (Chrome/Edge ab 136 ignorieren den Port dort)
- [ ] S15-02 **Ohne Endpoint:** alle Browser mit Debug-Port schließen, `uix stop`, `uix status` → `cdp: unavailable – No Chromium DevTools
  endpoint found. Start Edge/Chrome with --remote-debugging-port=0 …`; `uix validate "window >> cdp::a"` → `TechUnavailable` mit diesem Hinweis
- [ ] S15-03 **Zwei Monitore mit unterschiedlicher Skalierung:** Edge aus S15-01 auf den zweiten Monitor (z. B. 150 %) ziehen, dann so
  platzieren, dass das Fenster beide Monitore überspannt → `uix highlight "window[process=\"msedge.exe\"] >> cdp::a:nth(1)"` umrahmt den
  Link pixelgenau (Ränder höchstens 2 px daneben), auch nach Browser-Zoom (Strg +/−) und Scrollen
- [ ] S15-04 **Picker mit Vorliebe:** `uix pick --tech cdp` (kurz, mit Ankündigung) über Edge aus S15-01 → das Overlay-Label beginnt mit
  `cdp · …` (z. B. `cdp · a · Impressum`), über anderen Fenstern zeigt es UIA-Elemente; ohne `--tech` zeigt der Picker in Edge wie bisher
  UIA-Elemente (Claim `supplement`)
- [ ] S15-05 **WebView2:** eine WebView2-App mit `set WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=0` aus derselben
  Konsole starten → im Inspector-Baum hängt unter dem `Chrome_WidgetWin_*`-Fenster der App ein `document` (Tech `cdp`); `uix validate
  "window[process=\"<app>.exe\"] >> cdp::*[attr.id]"` liefert Treffer mit plausiblen Rechtecken
- [ ] S15-06 **Pinch-Zoom (best effort):** auf einem Touchpad in Edge aus S15-01 per Pinch vergrößern → `uix highlight` auf einen Link
  liegt weiterhin auf dem Link (visueller Viewport); Abweichungen hier nur notieren

## S16 – MSAA/IAccessible2-Treiber (Phase 3)
Automatisch abgesichert: Vokabular (`ROLE_SYSTEM_*`/`IA2_ROLE_*`-Namen, Zustände, IA2-Attribut-Parser mit Escapes), Strukturpfade und
Identität, Optionen, Nur-Lese-Vertrag (keine `accDoDefaultAction`/`accSelect`/`put_*`/`scrollTo`-Aufrufe im Treiber), STA-Lanes mit
Message-Pump und `keepAlive` (`Uix.Platform.Windows.Tests`); gegen die MSAA-TestApp prozessübergreifend: Einstiegswurzel, Kinder inkl.
einfacher Elemente (`ChildId`), IA2-`uniqueID` als Identität, `attr.*` und `[attr.x]`, Rechtecke ≤ 2 px zum UIA-MSAA-Proxy, Hit-Test,
Properties, Freigabe jeder COM-Referenz auf ihrer Lane (Verdrängung, Stale, Dispose; keine Freigabe auf fremdem Thread), Lane bleibt
offen, solange die Registry Elemente hält, entfernte/ersetzte Elemente und geschlossene Fenster → `ElementStale`, hängendes Fenster →
`Timeout` in < 2 s ohne andere Prozesse zu blockieren, Watchdog gibt einen hängenden Aufruf auf und das Element wird über seinen Pfad
neu aufgelöst (`Uix.Driver.Msaa.Tests`); Router per RPC (AK-M1: Selektoren, Generator 100 % eindeutig, strikter Hit-Test,
`alternateTechs` ohne Stitching, Picker mit `tech: "msaa"`) und echte `uix.exe` (`CliMsaaDesktopTests`).

- [ ] S16-01 **Skalierter Monitor, DPI-unaware Server:** auf einem Monitor mit 150 % `Uix.TestApp.Msaa.exe --dpi-unaware` starten →
  `uix highlight "window[name=\"Uix MSAA TestApp\"] >> msaa::list-item[childid=\"2\"]"` umrahmt „Rechnung 2024“ pixelgenau (≤ 2 px);
  dasselbe ohne `--dpi-unaware`
- [ ] S16-02 **Picker mit Vorliebe:** `uix pick --tech msaa` (kurz, mit Ankündigung) über der MSAA-TestApp → das Overlay-Label beginnt mit
  `msaa · …` (z. B. `msaa · list-item · Rechnung 2025`), der Klick liefert einen Selektor mit ` >> msaa::…` bzw. ` > msaa::…`; ohne
  `--tech` zeigt der Picker wie bisher UIA-Elemente
- [ ] S16-03 **Echte IA2-Anwendung:** Firefox oder Thunderbird (IA2) öffnen → `uix validate "window[process=\"firefox.exe\"] >>
  msaa::push-button" --max 20` liefert Knöpfe der Oberfläche; `uix props` auf einen Treffer zeigt `Ia2Role`, `Ia2UniqueId` und
  `attr.*`; `uix generate` liefert einen eindeutigen Selektor
- [ ] S16-04 **Klassische Win32/Office-Anwendung ohne IA2:** z. B. `mmc.exe`/`regedit.exe` (nicht elevated) oder Office → `uix validate
  "window[process=\"…\"] >> msaa::outline-item" --max 20` liefert Einträge, `uix at <x> <y> --tech msaa` über einem Eintrag liefert
  ihn (`childid` bei einfachen Elementen); elevated Ziele → `AccessDenied`
- [ ] S16-05 **Inspector:** im Inspector `tree.ancestors` eines MSAA-Elements (per `uix validate` gefundene `elementId`) zeigt den Pfad
  Desktop → Fenster (UIA, mit `alternateTechs: msaa`) → `msaa:client` → …; der Baum des Fensters zeigt ohne Anfrage **keine**
  MSAA-Knoten (kein Stitching)

## S17 – Java-Access-Bridge-Treiber (Phase 3)
Automatisch abgesichert: Laden/Diagnosen gegen `FakeJab` (DLL fehlt, Ladefehler, `enabled: false`, JVM ohne Bridge mit Hinweis auf die
System-Property und `jabswitch -enable`, 32-Bit-JVM, Handshake direkt nach dem Start, rein lesende Prüfung von
`.accessibility.properties`), `Windows_run` auf dem Pump-Thread und alle anderen Aufrufe auf genau einem Aufruf-Thread, strikte
Referenzbuchführung (keine Lecks, kein Use-after-Release, keine Doppelfreigabe – auch unter nebenläufigem Pinnen/Entpinnen,
Abbruch und Timeout), eingefrorener EDT → „busy“ nach 1 s, sofortige `Timeout`-Fehler, Erholung; Identität (auch für Zellen, die
Swing bei jedem Aufruf neu erzeugt), Pfade, Kalibrierung, Hit-Test mit Abstieg unter Reiter, Stale bei entfernten Controls und
geschlossenen Fenstern (`Uix.Driver.Java.Tests`); gegen die Swing-TestApp über den echten Router per RPC: AK-J1 (Selektoren,
Generator 100 % eindeutig, Rechtecke ≤ 2 px bei `uiScale` 1.0 und 1.5, Picker ohne Tech liefert Java-Knoten, Hit-Test-p95 ≤ 50 ms),
Java-Wurzel als Kind des Fensters, Hänger-Isolation (eingefrorener EDT blockiert UIA/WinForms nicht), JVM ohne Bridge bleibt UIA mit
Diagnose; echte `uix.exe` (`CliJavaDesktopTests`).

- [ ] S17-01 **Picker über Swing (echte Maus):** Swing-TestApp starten (`javac -d %TEMP%\swing tests\TestApps\Swing\UixSwingTestApp.java`,
  dann `java -Djavax.accessibility.assistive_technologies=com.sun.java.accessibility.AccessBridge -cp %TEMP%\swing UixSwingTestApp`) →
  `uix pick` (kurz, mit Ankündigung) über „Tief“ → das Overlay-Label lautet `java · push-button · Tief`, der Rahmen sitzt pixelgenau,
  der Klick liefert `… >> java::push-button[name="Tief"]`; Hover über die Reiter und die Liste „Rechnungen“ wirkt flüssig
- [ ] S17-02 **Multi-Monitor/DPI:** dieselbe App auf einem Monitor mit 150 % (und einmal mit `-Dsun.java2d.uiScale=1.25`, einmal mit
  `-Dsun.java2d.uiScale.enabled=false`) → `uix highlight "window[class=\"SunAwtFrame\"] >> java::push-button[name=\"OK\"]"` umrahmt
  „OK“ (≤ 2 px); Fenster auf den zweiten Monitor ziehen und erneut prüfen
- [ ] S17-03 **Echte 32-Bit-JVM:** eine 32-Bit-Java-Anwendung (32-Bit-JRE 8 mit eigener Access Bridge) starten → `uix status` zeigt bei
  `java` „…: 32-bit Java is not supported in Phase 3 …“ (nach einem Hover/`uix at` über dem Fenster), der Picker zeigt dort UIA-Elemente,
  der Daemon bleibt benutzbar
- [ ] S17-04 **Rechner mit `jabswitch -enable`** (nur auf einem Testrechner, nie automatisiert): eine beliebige Swing-Anwendung ohne
  System-Property starten → ihre Elemente sind über `java::` erreichbar, `uix status` zeigt keinen Hinweis „not enabled for all JVMs“
- [ ] S17-05 **Echte Swing-Anwendungen:** z. B. JDK-Demos, JMeter, SQuirreL oder ein Installer (Swing) → `uix validate "window[class=\"SunAwtFrame\"]
  >> java::push-button" --max 20`, `uix generate` auf Treffer eindeutig; Tabellen/Bäume: Zellen behalten beim erneuten Suchen ihre
  `elementId`; JavaFX-Anwendungen erscheinen weiterhin über UIA (nicht `java::`)
- [ ] S17-06 **Hängende Swing-App interaktiv:** Swing-TestApp über stdin `freeze 15000` → währenddessen Inspector/Picker über anderen Apps
  normal, über der Java-App nach ≤ 1 s UIA-Fallback; `uix status` zeigt „Java Access Bridge busy: …“; nach dem Auftauen wieder Java
- [ ] S17-07 **Inspector:** Baum eines Swing-Fensters zeigt nach den UIA-Kindern den Knoten `java:frame`; `tree.ancestors` eines
  Java-Elements: Desktop → Fenster (UIA) → `java:frame` → …

## S18 – Multi-Tech im Inspector, MCP und Python (Phase 3)
Automatisch abgesichert:
- Treiberstatus, Picker-Treiberwahl, Anker-Pick mit Segment-Tech, „Inspect with …“ (auch für Nachfahren eines Andockpunkts, nur
  bereite Treiber, `NotFound` als Hinweis), MSAA-Elemente ohne Stitching unter ihrem Fenster, `exists` mit gemerktem Wert, Relink
  über Tech-Grenzen, Tokenizer für Namensräume, Alternativen-Liste (Vitest: `multiTech.test.ts`, `multiTechViews.test.tsx`,
  `treeStore.test.ts`, `display.test.ts`).
- Echte `Uix.Inspector.exe` mit echtem Daemon und MSAA-TestApp: Chips, Badge in der Baumzeile, Generator mit `msaa::`, `exists` auf
  `attr.id` ohne Wertfeld, „Inspect with msaa“ am UIA-Fenster (`InspectorDesktopTests.Multi_tech_inspect_…`).
- Echte `uix.exe mcp` gegen MSAA und Java (`McpMultiTechDesktopTests`).
- Python über UIA → MSAA und UIA → Java (`PythonMultiTechDesktopTests`).
- CDP-Variante als erste Alternative des Generators (`CdpDesktopTests`).
- Refresh-ahead der CDP-Snapshots bei Hit-Tests (`CdpDriverProtocolTests`, `CdpNfrDesktopTests`).

- [ ] S18-01 **Optik:** Inspector hell und dunkel: Badges `cdp`/`msaa`/`java` in Baum und Attribut-Panel gut lesbar und farblich
  unterscheidbar, `+cdp`/`+msaa` am Fenster dezent; Tooltips erklären den Treiber; Fußzeile mit Chips und Treiberhinweisen bricht
  sauber um (schmales Fenster)
- [ ] S18-02 **Picker mit Treiberwahl (echte Maus):** Edge mit `--remote-debugging-port=0 --user-data-dir=%TEMP%\uix-edge` und einer
  Seite öffnen; im Inspector „Pick driver“ = `cdp`, „Pick“ → über der Seite Labels `cdp · …`, Statusleiste „Preferring cdp“; Klick →
  `… >> cdp::…`, Badge im Baum; mit „Auto“ wieder UIA-Elemente
- [ ] S18-03 **Inspect with:** im Baum das Edge-Fenster (bzw. einen UIA-Knoten der Seite) wählen → „Inspect with cdp“ springt auf das
  DOM-Element in der Mitte, Hinweis „Inspecting cdp · …“; über der MSAA-TestApp „Inspect with msaa“; über Swing (S17-01-Setup) zeigt der
  Baum die Java-Knoten mit Badge
- [ ] S18-04 **CDP-Alternative:** UIA-Element der Edge-Seite wählen, „Generate selector“ → unter „Alternatives“ zuerst die
  `cdp::`-Variante mit Badge, „Use“ übernimmt sie, Validate → 1 Treffer
- [ ] S18-05 **`exists` im Panel:** MSAA-TestApp „Speichern“ picken, Operator von `attr.id` auf `exists` → Wertfeld verschwindet,
  Text `[attr.id]`; zurück auf `=` → alter Wert `save` steht wieder da
- [ ] S18-06 **MCP mit echtem Claude Code:** „Welche Treiber hat Uix gerade, und finde in der MSAA-TestApp den Button ‚Speichern‘“ →
  `uix_tree_roots` (Zeile „Drivers: …“), danach ein `msaa::`-Selektor; „Was liegt in Edge an Punkt x,y laut DOM?“ →
  `uix_element_from_point` mit `tech: "cdp"`


## S19 – Sicherheitsmodell, Auto-Wait und Protokoll (Phase 4)
Automatisch abgesichert:
- Default-Deny (AK-G1): Ein read-only-Daemon beantwortet alle sechs `action.*` mit `ActionsDisabled` und hat keine Ausführer;
  `dryRun` liefert `policy: "actionsDisabled"` mit geplantem Weg; `config.json` allein schaltet nicht frei; `tools/list` von
  `uix mcp` unverändert (`ActionRpcTests`, `ActionPolicyTests`, `McpServerTests`).
- Guard-Reihenfolge (AK-G2) mit Fake-Plattform: Allowlist, `processScope` verengt nur, `blocked` trotz Allowlist (auch der Prozess
  des Elements und WebView2 unter dem Inspector), `guarded` nur mit `!`, UWP über die App, Client-IL/AppContainer vor dem Warten,
  Ziel-IL → `AccessDenied`, Tech, Modus, sensible Eingabe, gesperrte Chords (`ActionRpcTests`).
- Redaction (AK-G3): Geheimnis per Volltextsuche weder in Antwort, Audit-Log noch Daemon-Log; `logText` nur bei nicht sensiblen
  Zielen (`ActionRpcTests`).
- Auto-Wait (AK-W1, Fakes): Core mit manueller Uhr (`ActionWaiterTests`), über RPC Mehrdeutigkeit nach ~500 ms, `$/cancelRequest`,
  `timeoutMs: 0` (`ActionRpcTests`).
- Policy-Datei streng (unbekannte Schlüssel, ungültige Werte → Exit 2), Listen geschützter Prozesse = `SPEC.md` §11.5 (Vertragstest),
  Audit-Rotation (`ActionPolicyTests`).
- Echter UIA-Zustand für `dryRun` gegen die WPF-TestApp: `uia.invoke`/`toggle`/`setValue`/`setFocus`/`selectionItem`, Hardware-Plan
  mit echtem Hit-Test (`receivesEvents`), echte Prozessfakten (`notAllowlisted` mit `Uix.TestApp.Wpf.exe`)
  (`ActionDryRunDesktopTests`).
- `uix daemon --allow-actions/--allow-process/--policy/--no-hardware/--audit-log/--replace/--exit-with/--pipe` und
  `uix status --pipe` auf privaten Pipes (`CliActionDaemonDesktopTests`).

- [ ] S19-01 **UIPI:** eine App „Als Administrator“ starten (z. B. eine erhöht gestartete WinForms-TestApp), `uix daemon
  --allow-actions --allow-process Uix.TestApp.WinForms.exe --pipe uix-manual` (nicht erhöht), dann in Python
  `uix.connect(pipe="uix-manual").action_click(selector='window[process="Uix.TestApp.WinForms.exe"] >> button', dry_run=True)`
  (bzw. ein Selektor, der genau einen Button trifft) → `policy == "accessDenied"`; ohne `dry_run` → `AccessDeniedError` mit Hinweis
  auf UIPI
- [ ] S19-02 **Startmeldung und Status:** `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe` im Vordergrund → Warnzeile
  `actions ENABLED for Uix.TestApp.Wpf.exe; modes semantic, hardware; …; audit …\actions.log`; `uix status` zeigt
  `actions: enabled for …`; ein Autostart (`uix tree` nach `uix stop`) zeigt wieder `actions: disabled (read-only)`
- [ ] S19-03 **Audit-Log lesen:** nach einigen `dryRun`-Aufrufen `%LOCALAPPDATA%\Uix\logs\actions.log` öffnen: eine JSON-Zeile pro
  Aufruf, Ziel mit Prozess und Rechteck, bei `action.type` nur `"text":"<redacted N chars>"`

## S20 – UIA-Aktionen und Win32-Hardware-Input (Phase 4)
Automatisch abgesichert:
- Hardware-Batches deterministisch (`InputBatchesTests`, `HardwareExecutorTests` mit aufzeichnendem Fake): Normierung
  `⌈x · 65536 / w⌉` (jedes Pixel rundläufig, auch negative Ursprünge), ein Batch pro Klick (Modifier, Bewegen, Down/Up, Modifier
  los), Text in Häppchen ≤ 32 UTF-16-Einheiten ohne getrennte Surrogatpaare/`\r\n`, Chords mit Wiederholung, Win-/Shell-Tasten nicht
  abbildbar, `INPUT` = 40 Byte; Key-Up-Garantie bei teilweise eingefügtem Batch **und** bei einer Exception aus `SendInput`;
  Abbruch bei physischer Eingabe (`userInput`, `partial`), bei gehaltenem Modifier vor dem ersten Batch, bei Vordergrundverlust
  mitten im Text (`foregroundDenied`), bei Abbruch zwischen Häppchen (`cancelled`); D1-Reihenfolge (`setForeground` → Klick ins
  editierbare Ziel → tote Caption-Fläche → `foregroundDenied` ohne jede Eingabe), `desktopLocked`, `pickerActive`, UIPI vor dem
  Senden, Stabilität/Verdeckung direkt vor dem Batch, Scrollen, Cursor-Restore als injizierte Bewegung, Serialisierung.
- Action-Threads (`ActionWorkersTests`): Abbruch/Timeout vor dem Dispatch schickt nichts, ein begonnener Dispatch wird nie
  abgebrochen, > 1 s → `dispatched`, höchstens 4 blockierte Threads.
- Echte UIA-Aktionen im Hintergrund gegen WPF und WinForms (`CliActionDesktopTests`, privater Daemon mit `--exit-with`, AK-U1):
  invoke/toggle/expand/type (Unicode, ersetzen und anhängen, verifiziert)/focus/select (ComboBox, Mehrfachauswahl, virtualisierte
  Liste über `ItemContainer`/`Realize`, `notFound`), WinForms über die MSAA-Default-Aktion (D2), `sensitiveTarget` ohne Text in
  Antwort/Audit/Log; Cursor unverändert, keine **fremde** App im Vordergrund.
- D2 mit echtem Modaldialog: `auto` → `uia.msaaDefaultAction`, Dialog per Aktion schließbar; `mode: semantic` → `uia.invoke`,
  `dispatched: true` + `TargetBusy` nach ~1 s, die WPF-App bleibt bedienbar, WinForms danach wieder (Audit `outcome: dispatched`).
- Echtes Auto-Wait (AK-W1): verzögert aktivierter Button, erscheinendes Element, Bewegung (Stabilität, Hardware-`dryRun`),
  Verdeckung (`occluded`, danach frei), zwei Treffer (`ambiguous`), `$/cancelRequest` (< 500 ms, danach nichts ausgeführt),
  `timeoutMs: 0`.
- Echte Hardware-Eingaben (AK-H1) in `CliHardwareInputTests` (`Category=Input`, nur mit `UIX_TEST_INPUT=1`, Idle ≥ 5 s per Hook,
  „user interfered – rerun“ bei physischer Eingabe): Klick, Offset, Doppel-, Rechts- und Mittelklick mit Modifiern, Unicode-`type`
  (`äöü ß € 😀`) mit D1-Aktivierung, Anhängen, Chords, `PasswordBox` mit `--allow-sensitive-input`, WinForms-ToolStrip-Button per
  `auto` → Hardware; danach keine Taste gedrückt, Cursor zurück.

Hinweis: Eine UIA-Pattern-Methode (Invoke, Toggle, SelectionItem, SetValue – auch aus einem einfachen `System.Windows.Automation`-
Client) lässt Windows das Fenster der **Ziel-App** in den Vordergrund holen, obwohl der Aufrufer im Hintergrund läuft (S20-Befund,
siehe `docs/ARCHITECTURE.md` §15.3). Uix selbst aktiviert im semantischen Modus nichts.

- [ ] S20-01 **Flash-Optik:** `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --pipe uix-manual`, die WPF-TestApp mit
  `--actions` starten, in Python `uix.connect(pipe="uix-manual").action_click(selector='window[process="Uix.TestApp.Wpf.exe"] >>
  button[aid="InvokeButton"]')` → grüner Rahmen mit Label `uix · click` für ~0,5 s, nimmt keine Klicks an, nicht im Snipping Tool;
  mit `--no-action-flash` kein Rahmen
- [ ] S20-02 **Hardware-Tests mit Abbruch** (der grüne Lauf ohne Störung ist am 2026-12-03 automatisiert erfolgt; offen ist der Abbruchfall): `UIX_TEST_INPUT=1` setzen und `dotnet test --project tests/Uix.Cli.Tests --filter-class
  Uix.Cli.Tests.CliHardwareInputTests` laufen lassen, Hände weg (~60 s) → grün; ein zweiter Lauf, bei dem während des `type`-Tests die
  Maus bewegt wird → Test meldet „user interfered – rerun“, die Aktion endet mit `ActionFailed userInput`, keine Taste bleibt gedrückt
- [ ] S20-03 **Physische Eingabe bricht langes Tippen ab:** im Daemon von S20-01 (ohne `--no-hardware`) `action_type(selector=…
  edit[aid="TextInput"], text="x" * 2000, mode="hardware")` starten und sofort eine Taste drücken → `ActionFailedError` mit
  `reason == "userInput"`, `partial == True`; im Feld steht nur ein Teil, danach kein Modifier „klebt“
- [ ] S20-04 **D1 mit Titelleiste:** TestApp in den Hintergrund (anderes Fenster davor, nicht maximiert, TestApp-Titelleiste sichtbar),
  `action_send_keys(selector=… button[aid="InvokeButton"], keys="Enter")` → Klick auf eine leere Stelle der Titelleiste (Fenster kommt
  nach vorn, nichts wird verschoben/geschlossen), dann Enter; Audit `activation: "titleBar"`. Ist die Titelleiste verdeckt →
  `foregroundDenied` ohne jeden Klick
- [ ] S20-05 **Mehrere Monitore/gemischte DPI:** TestApp auf einen zweiten Monitor (andere Skalierung) ziehen, Hardware-Klick per
  `mode="hardware"` auf `InvokeButton` → trifft exakt (Action-Log), Cursor kehrt an die alte Stelle zurück
- [ ] S20-06 **Gesperrte Sitzung:** Hardware-Aktion per Python mit Verzögerung starten (`time.sleep(5)`), währenddessen Win+L →
  `ActionFailedError` `desktopLocked`, keine Eingabe landet irgendwo

## S21a – CDP-Aktionen (Phase 4)
Automatisch abgesichert:
- Zweistufige Allowlist (`CdpMethodsContractTests`): alle CDP-Methoden im Code ⊂ Lese- ∪ Aktions-Stufe, Aktions-Methoden nur in
  `Uix.Driver.Cdp/Actions` (und als Literal in `CdpMethods`), ohne Freigabe, für eine fremde Session und nach dem Widerruf abgelehnt;
  verbotene Methoden (`Page.navigate/reload`, `Target.create/closeTarget`, `Browser.close`, `Overlay.*`, `Emulation.*`, Drag-/Touch-/
  `synthesize*`-Events, IME) auch mit Freigabe abgelehnt; Parameter begrenzt (kein Wheel/Pen, nur `selectAll`/`moveToEndOfDocument`,
  `callFunctionOn` nur mit Katalog-Funktion und Werten); der Katalog (`selectOption`) wortgleich, jedes `functionDeclaration` im Code
  aus dem Katalog.
- Gegen den Fake-Browser (`CdpActionTests`, `CdpActionDaemonTests`): Zustände (enabled/editable/sensitive inkl. Passwort und
  `one-time-code`, offscreen + scrollbar, `pageUrl`/`documentUrl`), Klick mit Doppel-/Rechtsklick, Modifiern und Offset in CSS-Pixeln,
  Klicks in geschlossenen Shadow Roots und OOPIFs über die Session der Seite, Scrollen unter den Falz, Verdeckung (`occluded`, nichts
  gesendet), `type` (ersetzen/anhängen, verifiziert; Passwort nie zurückgelesen, nie im Snapshot), `sendKeys` (Modifier-Reihenfolge),
  `select` (Katalog, `notEnabled`, `notFound`, additiv), `focus` (AX `focused`), hängende Seite nach dem Drücken → `dispatched` +
  `TargetBusy`, Loslassen trotzdem gesendet, kein Retry, andere Tabs lesbar; Navigation → `ElementStale` ohne Senden. Read-only-Daemon:
  kein einziges Aktions-Kommando, auch nicht bei `dryRun` (AK-G1/AK-C4); `allowedOrigins` (Seite **und** Frame-Dokument),
  `sensitiveTarget`, `techNotAllowed`, Redaction in Antwort/Audit/Log.
- Gegen ein privates Edge (`CliCdpActionDesktopTests`, `uix daemon` auf privater Pipe mit `--exit-with`, Policy nur `cdp`/`semantic`/
  Origins des Testservers): click/invoke/type/select/focus/sendKeys in Hauptdokument, geschlossenem Shadow Root, Same-Origin-Frame und
  OOPIF, Unicode-Text, Auto-Wait (verzögerter Button), blockierender Click-Handler → `dispatched`, Seite danach wieder bedienbar;
  **Cursor und Vordergrundfenster exakt unverändert**; Passwort nur mit `--allow-sensitive-input`, Seite loggt nur die Länge.

- [ ] S21a-01 **Echter Browser im Hintergrund:** Edge mit eigenem Profil und `--remote-debugging-port=0` starten
  (`msedge --user-data-dir=%TEMP%\uix-manual --remote-debugging-port=0 http://localhost:<port>/actions.html` über einen lokalen
  Webserver auf `tests/TestApps/Web`; der OOPIF-Rahmen bleibt dort leer, weil nur der `WebTestServer` `{{OTHER_ORIGIN}}` ersetzt), ein
  anderes Fenster davorlegen, `uix daemon --allow-actions --allow-process msedge.exe --policy <Datei mit techs ["cdp"], modes
  ["semantic"], allowedOrigins ["http://localhost:<port>/"]> --pipe uix-manual --exit-with <PID der Python-Konsole>` (nur dieses
  Test-Edge, CLAUDE.md), in Python `action_click`/`action_type` auf am Fenster verankerte Elemente (`window[process="msedge.exe", name^="Uix Web Actions"] >>
  cdp::button[attr.id="go"]`) → die Seite reagiert (Log unten auf der Seite), das Edge-Fenster bleibt **hinten**, der Mauszeiger bewegt
  sich nicht
- [ ] S21a-02 **`alert()` aus einem Klick:** auf einer eigenen Testseite einen Button mit `onclick="alert('x')"` per `action_click`
  auslösen → Ergebnis `dispatched: True` mit `TargetBusy` nach ~1 s; weitere Aktionen auf **dieser** Seite → `Timeout`, andere Tabs/Apps
  normal; nach dem Schließen des Dialogs von Hand ist die Seite wieder bedienbar
- [ ] S21a-03 **Hohe Skalierung/Zoom:** Edge mit 150 % Zoom bzw. auf einem Monitor mit 150 % – Klick auf einen Button unter dem Falz
  (Seite scrollt, Klick trifft), `uix highlight` des Ziels deckt sich danach mit dem Button

## S21b – MSAA- und Java-Aktionen (Phase 4)
Automatisch abgesichert:
- MSAA ohne Desktop (`MsaaActionStateTests`, Vertragstests in `MsaaVocabularyTests`): Zustände (`UNAVAILABLE`, `INVISIBLE`/`OFFSCREEN`,
  Text ohne `READONLY`, `PROTECTED` = sensibel), Methodenwahl (Default-Aktion, `accSelect` für Auswahl und Fokus, `put_accValue`;
  Anhängen nie bei geschützten oder unlesbaren Werten), Hardware-Pfad ohne Default-Aktion; mutierende `IAccessible`-Aufrufe nur in
  `MsaaActionCalls`, erreichbar nur über den Ausführer. `WorkerPoolTests`: späte Rückkehr → `dispatched`, frischer Worker bedient die
  Lane, der alte wird nach der Rückkehr freigegeben.
- Java ohne Desktop (`JavaActionTests` gegen `FakeJab`): erster lokalisierter Aktionsname, Text ersetzen/anhängen mit Verifikation,
  Passwort nie gelesen (jedes Lesen wäre ein Verstoß), Auswahl in Liste (ersetzen/additiv/Eintrag) und Combo, Fokus, blockierende
  Aktion → `dispatched` + `TargetBusy`, Bridge „busy“ bis zur Rückkehr, danach wieder nutzbar; reines Zustandslesen ohne einen einzigen
  mutierenden Aufruf (AK-G1); jede Referenz genau einmal freigegeben (auch bei `notFound`, veraltetem Ziel und Zeitüberschreitung);
  mutierende JAB-Aufrufe nur in `JavaActionWork`/`JabSession`.
- Gegen die MSAA-TestApp (`CliMsaaActionDesktopTests`, privater Daemon mit `--exit-with`, `--no-hardware`): AK-MS2 (Default-Aktion,
  Kontrollkästchen, Wert mit Unicode, Anhängen, Auswahl einfacher Kinder per Name/Position/Eintrag, Fokus, `notFound`, `E_NOTIMPL` →
  `unsupported`), Hardware-Pfad ohne Default-Aktion nur als `dryRun`, ohne Hardware `ActionDenied`, Modaldialog blockiert nie und
  derselbe Prozess bleibt bedienbar, nicht pumpender Handler → `dispatched` + `TargetBusy`, danach sofort `Timeout` bis zur Rückkehr;
  In-Process (`MsaaActionDesktopTests`): hängendes Fenster → `Timeout` ohne Senden, beendete App → `ElementStale`, frischer Lane-Worker, Auto-Wait, geschütztes Feld nur mit `--allow-sensitive-input` (App loggt nur die Länge),
  Read-only-Daemon führt nichts aus; **Cursor und Vordergrund exakt unverändert**.
- Gegen die Swing-TestApp (`CliJavaActionDesktopTests`, `java.exe` nur mit Policy-Datei `techs: ["java"]` und am eindeutigen Titel
  verankerten Selektoren): AK-J3 (Default-Aktion, Kontrollkästchen, Text, `JComboBox`, `JList`, Fokus), `JOptionPane` → `dispatched`,
  Bridge währenddessen „busy“ (Java-Aufrufe scheitern sofort, UIA arbeitet weiter), danach wieder nutzbar; D2 als `dryRun`
  (`auto` → Hardware, `semantic`/`invoke` → `java.doAction`, verdeckter Button → `occluded`), Auto-Wait, `JPasswordField` nur mit
  `--allow-sensitive-input`, Read-only-Daemon führt nichts aus.
- UIA-Ausführer (`UiaActionExecutorDesktopTests`): ein Passwortfeld, das der Guard als normal gesehen hat, wird nie betippt
  (`ElementStale`), Anhängen an ein Passwortfeld liest nie den Wert.

- [ ] S21b-01 **MSAA-App im Hintergrund:** `Uix.TestApp.Msaa.exe --actions --action-log %TEMP%\msaa.log` starten, ein anderes Fenster
  davorlegen, `uix daemon --allow-actions --allow-process Uix.TestApp.Msaa.exe --no-hardware --pipe uix-manual --exit-with <PID der
  Python-Konsole>`, in Python `action_click`/`action_select`/`action_type` auf `window[name="Uix MSAA Actions"] >> msaa::…` → das Log
  zeigt die Reaktionen, das Fenster bleibt **hinten**, der Mauszeiger bewegt sich nicht; „Dialog…“ öffnet den modalen Dialog, die
  Antwort kommt nach ~1 s (je nach Timing mit `dispatched: True`), andere Buttons derselben App reagieren weiter
- [ ] S21b-02 **Java-Fokus und Vordergrund:** Swing-TestApp mit `--actions` (Bridge per `-Djavax.accessibility.assistive_technologies=…`
  nur für diese JVM), Daemon wie in S21b-01 mit `--allow-process java.exe --policy <techs ["java"], modes ["semantic"]>` und am Titel
  verankerten Selektoren; `action_focus` auf „Name“ → prüfen, ob/wie das Java-Fenster nach vorn kommt (dokumentierte Nebenwirkung),
  der Cursor bleibt stehen; „Dialog…“ → `dispatched: True`, solange der Dialog offen ist, liefern Java-Selektoren `Timeout`/übersprungen,
  `uix tree` und UIA-Selektoren anderer Apps funktionieren normal
- [ ] S21b-03 **Java per Hardware (optional, nur nach Absprache):** Daemon ohne `--no-hardware` und mit `modes ["semantic","hardware"]`,
  `action_click` (auto) auf „Ausführen“ → echter Klick (Fenster kommt nach vorn, Cursor kehrt zurück); auf „Verdeckt“ → `occluded`,
  kein Klick

## S22 – CLI-Aktionsbefehle, Python und MCP (Phase 4)
Automatisch abgesichert:
- CLI (`CliActionCommandDesktopTests`, privater Daemon mit `--exit-with`, `--no-hardware`, WPF-TestApp): `click`/`invoke`/`type`/
  `select`/`focus` mit Ausgabezeile, `--dry-run` (nichts geschieht, `policy ok`), `--text-stdin` und `--append` (Text in keiner
  Ausgabe, im Audit oder im Daemon-Log), Aliasse `--item`/`--nth`/`--add`/`--secret`, `e:N` als Ziel, Exit 2 bei Mehrdeutigkeit (mit
  Treffern; `--json` mit `error.data`), Exit 4 bei geschütztem Feld, `send-keys` ohne Hardware und Read-only-Daemon (mit Startbefehl),
  Exit 1 bei lokalen Argumentfehlern; ohne Daemon startet kein Aktionsbefehl einen (`DaemonNotRunning`, `uix status` danach leer).
- MCP: ohne Flag `tools/list` und `instructions` byte-gleich zu Phase 3 (Snapshots); mit `--allow-actions --allow-process` 18 Tools
  (Annotations, Schemas ohne `processScope`, `instructions` < 4096 Zeichen); `--allow-actions` ohne Prozess bzw. Prozess ohne Flag →
  Exit 2; Read-only-Daemon → `isError` mit Startbefehl; Schnittmenge (MCP erlaubt nur A, Daemon A und B → B `ActionDenied`); Secret nie
  in Ergebnis, Verbose-Log, Audit oder `daemon.log` (in-process, echtes `uix.exe mcp` über stdio und `McpActionDesktopTests` mit echtem
  Daemon und WPF-/MSAA-TestApp).
- Python: `test_actions.py` gegen den Aktions-Daemon mit Fake-Treiber (Ziel-Erkennung, typisierte Exceptions mit `reason`/`count`/
  `matches`, `process_scope`, Abbruch per `cancel`, Read-only → `ActionsDisabledError`, Secret in keinem Traceback/`repr`), AK-P3 per
  pytest-Fixture `uix_actions` gegen WPF und MSAA (der Fixture-Daemon endet mit dem Lauf).

- [ ] S22-01 **`--text-stdin` in echten Shells:** in PowerShell `Get-Content geheim.txt | uix type "<selector>" --text-stdin --pipe
  uix-manual` und in cmd `uix type … --text-stdin < geheim.txt` gegen die WPF-TestApp (Daemon wie in S21b-01 mit
  `--allow-process Uix.TestApp.Wpf.exe`) → Umlaute/Emoji kommen korrekt an (PowerShell-`$OutputEncoding` beachten), der Text steht
  weder im Konsolenverlauf der Ausgabe noch in `actions.log`; interaktiv ohne Umleitung erscheint der Hinweis „end with Ctrl+Z and Enter“
- [ ] S22-02 **MCP-Opt-in mit echtem Claude Code:** `.mcp.json` lokal um `"args": ["mcp", "--allow-actions", "--allow-process",
  "Uix.TestApp.Wpf.exe"]` ergänzen (nicht committen), Daemon selbst mit `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe
  --no-hardware --replace` starten, `/mcp` neu verbinden → die sechs Aktions-Tools erscheinen mit Bestätigungsdialog (destruktiv); den
  Agenten „klicke in der WPF-TestApp auf Invoke me“ ausführen lassen → genau ein Klick; eine Aktion auf eine andere App wird mit
  `ActionDenied` abgelehnt; ohne die Flags (Standard-`.mcp.json`) gibt es exakt die 12 Lese-Tools
- [ ] S22-03 **pytest-Fixture von Hand:** in einem eigenen Projekt `pytest_plugins = ["uix.pytest"]`, ein Test mit `uix_actions`,
  `pytest --uix-allow-process Uix.TestApp.Wpf.exe` → der Test klickt, nach dem Lauf läuft kein `uix daemon` mehr (Task-Manager); ohne
  `--uix-allow-process` wird der Test übersprungen

## S23 – Inspector „Test action“ (Phase 4)
Automatisch abgesichert:
- Logik gegen den Fake-Daemon (`src/actions/actionSandbox.test.ts`): Read-only-Daemon → Execute gesperrt (auch direkt aufgerufen geht
  nichts an den Daemon), Dry run mit `policy: actionsDisabled` und Startbefehl; freigeschalteter Daemon → alle sechs Aktionen mit ihren
  Parametern als Dry run und echt (Ziel aus Editor oder Baum-Auswahl, `invoke`/`focus` ohne Hardware-Modus); fehlendes Ziel bzw.
  ungültige Parameter; nur eine Aktion gleichzeitig, „Cancel action“ bricht per `$/cancelRequest` ab und eine späte Antwort ändert
  nichts; Client-Frist = Wartezeit + 5 s; während eines Picks kein Execute (Dry run geht); das Ziel einer laufenden Aktion bleibt bei
  Auswahl- oder Editorwechsel; ein Reconnect verwirft das Ergebnis; Fehler `ActionDenied`/`NotActionable` (mit Treffern)/
  `ActionFailed` (`partial`)/`PickerBusy`/`ElementStale`/`AccessDenied`/`ConnectionClosed` mit Grund und Hinweis; der getippte Text
  erscheint nie außerhalb des Eingabefelds (auch nicht, wenn eine Meldung ihn enthielte: `<redacted N chars>`).
- Gerenderte Ansicht (`src/ui/actionViews.test.tsx`): ohne Capability `actions` keine Leiste; „Read-only daemon“ mit Startbefehl und
  ausgegrautem Execute samt Grund; „Actions enabled for …“; Plan, Checks, Policy und Warnungen; laufende Aktion mit „Cancel action“;
  maskiertes Textfeld (`Sensitive` erzwingt die Maske).
- Echte `Uix.Inspector.exe` gegen echte private Daemons (`InspectorDesktopTests.Test_action_*`, `--pipe`, `--exit-with`,
  `--no-hardware`, WPF-TestApp mit Action-Log, AK-I1): Read-only → Dry run zeigt `actionsDisabled`, Execute gesperrt, nichts
  ausgeführt; freigeschaltet → Dry run ohne Wirkung, `invoke` per Execute genau einmal, `type` über das maskierte Feld (verifiziert,
  der Text in keinem UIA-Namen des Inspectors, nicht im Audit oder Daemon-Log), `ambiguous` mit Treffern, Passwortfeld →
  `ActionDenied (sensitiveTarget)`.

- [ ] S23-01 **Optik der Leiste:** Inspector mit TestApp, schmales und breites Fenster → Leiste „Test action“ unter dem Selektor-Panel
  bricht sauber um, Badge „Read-only daemon“ (grün) bzw. „Actions enabled“ (rot), „Execute“ rot umrandet, Ergebnis-/Fehlerblock gut
  lesbar; Fußzeile „Actions read-only/enabled“ mit Tooltip der Policy
- [ ] S23-02 **Read-only per Autostart:** `uix stop`, `Inspector` (startet den Daemon read-only), Ziel „Click me“ der WPF-TestApp per
  Pick → „Dry run“ mit Ziel „selected element“ und „selector in the editor“ → `Policy: actionsDisabled – the real action would be
  refused` und der Startbefehl; „Execute“ ausgegraut mit Hinweis; „Highlight target“ markiert das aufgelöste Element
- [ ] S23-03 **Freigeschaltet:** `uix daemon --allow-actions --allow-process Uix.TestApp.Wpf.exe --replace` (WPF-TestApp mit
  `--actions`), der Inspector verbindet neu → „Actions enabled for Uix.TestApp.Wpf.exe · modes semantic, hardware · …“; `invoke` auf
  „Invoke me“ → Flash und Log-Eintrag in der TestApp, Ergebnis „Invoke executed“; `click` mit Modus `hardware`, während der Inspector
  den Button verdeckt → `NotActionable (occluded …)` mit dem Hinweis, den Inspector beiseitezuschieben; unverdeckt → echter Klick, der
  Cursor kehrt zurück
- [ ] S23-04 **Text und Maske:** `type` in `TextInput` → Feld zeigt Punkte, „Show text“ zeigt Klartext, „Sensitive“ erzwingt wieder
  Punkte; nach dem Ausführen steht der Text weder in Ergebnis, Statusleiste noch im Audit-Log (`<redacted N chars>`); in `PasswordInput`
  → `ActionDenied (sensitiveTarget)` mit Hinweis auf `--allow-sensitive-input`
- [ ] S23-05 **Abbruch beim Warten:** Selektor `window[process="Uix.TestApp.Wpf.exe"] >> button[name="Gibt es nicht"]`, Wartezeit 30000, „Execute“ → „Running …“ mit
  „Cancel action“; Abbrechen → sofort „cancelled“, im Audit-Log `outcome: cancelled`, in der TestApp passiert nichts
- [ ] S23-06 **Pick-Sperre:** „Pick“ starten → „Execute“ ist ausgegraut („Execute waits until the pick has ended.“), „Dry run“ per
  Tastatur weiter möglich; `Esc` → „Execute“ wieder aktiv

## S24 – UIA-Events und „Live refresh“ (Phase 5)
Automatisch abgesichert:
- Daemon-Logik gegen einen veränderbaren Fake-Baum (`TreeWatchServiceTests`, manuelle Zeit): Debouncing (150 ms still, ≤ 500 ms),
  Diff ohne Meldung bei unveränderter Kinderliste, `updated`/`removed`, Polling für Knoten ohne Events (1 Hz), Storm-Modus (> 300
  Events/s → Handler ab, `resync`, nach 2 s neu registriert), Budget 50, Grenzen 200/1000/16 Fenster (`limit`), veraltete Ids
  (`stale`), Pins und Freigabe, Pause während eines Picks, gestorbene Handler werden neu registriert, eine hängende Erfassung blockiert
  andere Knoten nicht, Hänger-Probe → alle event-basierten Knoten werden zusätzlich gepollt.
- RPC über eine echte Pipe (`TreeWatchRpcTests`): nur die beobachtende Verbindung bekommt `tree.changed`, NDJSON mit String-Enums,
  `InvalidParams`, Verbindungsende leert Watch-Set, Pins und Handler (Invariante 4a). Python: `tree_watch` + `tree.changed`.
- Echter UIA-Treiber gegen die Live-TestApps (`TreeWatchDesktopTests`, AK-E1…E3): `add`/`remove`/`rename` in ≤ 500 ms, Blinken und
  Änderungen außerhalb still, WinForms-Liste per Polling, Event-Sturm (Resync, ≤ 2 Notifications/s, Hit-Test p95 ≤ 50 ms, danach
  wieder Events), Unwatch/Disconnect melden alle Handler ab, eine hängende App verzögert die Änderung einer gesunden App ≤ 2 s.
- Inspector-Logik (`src/tree/liveRefresh.test.ts`): Watch-Set folgt Auf-/Zuklappen, Kinder in place mit Auswahl und Aufklapp-Zustand,
  `updated`/`removed`, Auswahl springt zum Vorfahren mit „removed“, Puffer während eines Picks, `resync`, Schalter aus → `tree.unwatch`,
  ohne Capability nichts, View-Wechsel und Reconnect, Nachladen direkt nach dem Watch. Echte `Uix.Inspector.exe` gegen einen privaten
  Daemon und die Live-TestApp (`InspectorDesktopTests.Live_refresh_*`, AK-E4).

Vorbereitung: `TestApp --live` (Fenster „Uix Live TestApp“; stdin-Befehle `add <Text>`, `remove <Text>`, `rename <Alt>|<Neu>`,
`label <Text>`, `blink <Text>`, `storm <ms>`), dann `Inspector`.

- [ ] S24-01 **Optik:** Schalter „Live refresh“ in der Baum-Toolbar (an), Tooltip; während eines Picks mit Änderungen erscheint
  „N waiting“ daneben und verschwindet nach dem Pick
- [ ] S24-02 **Scrollposition:** Baum mit vielen aufgeklappten Knoten weit nach unten scrollen, in der TestApp `add`/`remove` →
  der sichtbare Ausschnitt springt nicht, neue Zeilen erscheinen ohne Flackern (keine „loading“-Zeile)
- [ ] S24-03 **removed:** Einen Listeneintrag auswählen, ihn per `remove` entfernen → Auswahl auf der Liste, Detailbereich
  „removed: listitem · … no longer exists in the application.“; ein Klick auf die Liste lädt wieder ihre Properties
- [ ] S24-04 **Fenster schließen:** Das TestApp-Fenster im Baum aufklappen, die TestApp schließen → Fensterzeile verschwindet
  (≤ 2 s), keine Fehlermeldung
- [ ] S24-05 **Schalter aus:** „Live refresh“ aus, `add` in der TestApp → Baum bleibt unverändert, „Refresh“ zeigt den neuen Eintrag;
  wieder an → Änderungen kommen wieder
- [ ] S24-06 **Hover-Gefühl unter Sturm:** `storm 5000` in der TestApp, gleichzeitig „Pick“ und über andere Fenster hovern → Rahmen
  folgt flüssig wie ohne Sturm

## S25 – OCR-Treiber `ocr::` (Phase 5)
Automatisch abgesichert:
- WinRT-ABI (`WinRtInterfaceContractTests`): IIDs, Vtable-Slots, Enum-Werte und Default-Interfaces gegen `WinMetadata`, parametrisierte
  IIDs per UUID v5; echte Engine (`WinRtOcrEngineTests`): gerenderte Wörter mit Rechteck, 200 Läufe ohne Leck (WinRT-Referenzen,
  `HSTRING`s), zu großes Bild.
- Treiber gegen eine Fake-Engine (`OcrDriverTests`, `OcrPipelineTests`): Wörter/Zeilen mit Rechtecken, `~=`, Anker, Identität,
  veraltet ab > 3 px, Verdeckung, Kacheln > 10000 px, Cache und Refresh-ahead, Hit-Test, Generator (`name~=`, Anker), Status ohne
  Sprache/abgeschaltet, Worker-Frist, Konfiguration `drivers.ocr`, Aktionsplanung (nur Hardware-Klick/-Fokus; `type`/`select`/
  `invoke`/`send-keys` → `noSemanticEquivalent`), Policy `techs: ["ocr"]`, `guarded` RDP/VM-Clients.
- Router (`OcrRoutingTests`) und echter Desktop gegen die Canvas der WinForms-TestApp (`OcrDesktopTests`, `CliOcrDesktopTests`):
  AK-O2 (Rechtecke ≤ 3 px bei 100 % und 150 %), AK-O3 (Baum, Hit-Test und Picker-Hover ohne `tech` erkennen nichts, Worker nicht
  gestartet; mit `tech: "ocr"` Wort, Pfad und Pick mit `ocr::word[name~=…]`), AK-O5 (verdecktes Wort fehlt), AK-O4 als Dry Run;
  echter Hardware-Klick nur mit `UIX_TEST_INPUT=1` (`CliHardwareInputTests.AK_O4_an_ocr_word_is_clicked_by_hardware`).

Vorbereitung: `artifacts/bin/Uix.TestApp.WinForms/debug/Uix.TestApp.WinForms.exe --ocr` (Fenster „Uix OCR Canvas“; stdin
`cover on|off`), dann `Inspector`; `uix status` zeigt `ocr: ready – language de-DE …`.

- [ ] S25-01 **Inspect with ocr:** Im Baum den Pane `OcrCanvas` auswählen → Knopf „Inspect with ocr“ (Tooltip „Local text
  recognition …“); Klick → Wort in der Mitte (`ocr · word · …`) erscheint unter `region`/`line` im Baum, ausgewählt, Properties `Text`,
  `Line`, `Language`, `BoundingRectangle`; Selektor `… >> ocr::word[name~="…"]` im Editor, Validate = 1 Treffer
- [ ] S25-02 **Picker mit OCR:** Treiberwahl „ocr“, Pick über die Canvas → Rahmen sitzt sichtbar genau um das Wort (auch bei 150 %
  Anzeige-Skalierung und mit `--ocr-scale 1.5`); ohne Treiberwahl zeigt der Hover nur den Pane und fühlt sich so flüssig an wie vorher
- [ ] S25-03 **Highlight:** `uix highlight "window[name=\"Uix OCR Canvas\"] >> ocr::word[name~=\"Wert\"]"` → beide „Wert“ markiert,
  Rahmen exakt; mit `:right-of(ocr::word[name="Brutto"])` nur das rechte
- [ ] S25-04 **Verdeckung live:** `cover on` → „Geheimtext“ ist im Inspector nach „Refresh“ nicht mehr unter der `region`, Validate
  0 Treffer; `cover off` → wieder da
- [ ] S25-05 **Ohne Sprache (optional, nur wenn eine zweite Maschine ohne OCR-Sprache verfügbar ist):** `uix status` → `ocr: unavailable`
  mit Hinweis auf die Windows-Einstellungen, der Daemon läuft normal, `ocr::`-Selektoren melden den Treiber als nicht verfügbar
- [ ] S25-06 **Hardware-Klick (AK-O4, mit Ankündigung):** privater Daemon `uix daemon --allow-actions --allow-process
  Uix.TestApp.WinForms.exe --pipe uix.ocr.manual`, TestApp mit `--ocr --click-log %TEMP%\ocr-clicks.log`, dann `uix click
  "window[name=\"Uix OCR Canvas\"] >> ocr::word[name~=\"Speichern\"]" --pipe uix.ocr.manual` → Flash, Cursor springt kurz und kehrt
  zurück, im Log `click Speichern x,y`; `uix type … --pipe …` → Exit 2 `noSemanticEquivalent`

## S26 – LLM-Snapshot und Set-of-Mark (Phase 5)
Automatisch abgesichert:
- Verdichtung und Textformat gegen `FakeNode`-Bäume (`SnapshotTests`): Container ohne Namen transparent, Textdubletten (auch mit
  Zugriffstasten-Marker `_Name:`/`&Save`), lange Listen `… N more <role> in e:X`, Budgets `maxNodes`/`maxChars` mit Fortsetzungs-ID,
  Escaping (Anführungszeichen, Zeilenumbrüche, U+2028/2029 – kein App-Text kann Struktur fälschen), Namen auf 80 Zeichen, Prozess nur
  bei Wechsel, Passwortfelder ohne Wert, eine ID pro Zeile, OCR-Zeilen nur ohne benennendes Element.
- Ziffernschrift und Marken pixelgenau (`SetOfMarkRendererTests`): Glyphen, Rahmen/Outline, gieriges kollisionsfreies Platzieren,
  200 Marken auf Full HD in wenigen ms.
- Daemon (`SnapshotRpcTests`, `SnapshotRoutingTests`): Wurzel per ID oder Selektor (≠ 1 Treffer → `InvalidParams` mit Zahl),
  Grenzen, `Timeout`/`ElementStale`, Stitching mit Tech-Präfix, IDs nur für gezeigte Elemente, `PartialResult`, `TechUnavailable`,
  Marken nur für sichtbare, nicht verdeckte Elemente (größte zuerst), Rahmen nach dem Verkleinern, `NotCapturable`.
- Echt: `CliSnapshotDesktopTests` (AK-V1: jede ID der WPF-TestApp funktioniert als `dryRun`; Budgets; AK-V2: Rahmenpixel im
  annotierten PNG an der `imageRect`; NFR Snapshot ≤ 1 s bei ~1000 Rohknoten, annotierter ~Full-HD-Screenshot ≤ 400 ms),
  `CliSnapshotMultiTechDesktopTests` (AK-V4: CDP im privaten Edge mit Passwortfeld und gefälschtem Namen, MSAA-Teilbaum,
  Java unter dem Swing-Fenster, OCR-Zeilen mit `--ocr`), MCP (`McpSnapshotTests` AK-V3, `McpServerTests`, `McpDesktopTests`),
  Python (`test_fake_daemon`, `test_types`: Kurzformen und Legende wie CLI/MCP).

Vorbereitung: WPF-TestApp starten (`artifacts/bin/Uix.TestApp.Wpf/debug/Uix.TestApp.Wpf.exe`).

- [ ] S26-01 **Lesbarkeit:** `uix snapshot "window[process=\"Uix.TestApp.Wpf.exe\"]"` → Gliederung ist ohne Hilfe verständlich (Gruppen,
  Buttons, Felder mit `labeledby`, Liste „500 Zeilen“ gekürzt mit `… 480 more … in e:N`); `uix snapshot e:N` auf die Listen-ID zeigt die
  Liste allein
- [ ] S26-02 **Set-of-Mark-Optik:** `uix screenshot "window[process=\"Uix.TestApp.Wpf.exe\"]" --annotate --out %TEMP%\marks.png` und das
  PNG öffnen → Rahmen in gut unterscheidbaren Farben, Ziffern auf hellem und dunklem Grund lesbar, Beschriftungen überdecken sich nicht
  und verdecken die Controls möglichst wenig; Legende auf stdout passt zu den Zahlen im Bild
- [ ] S26-03 **Skalierung/DPI:** dasselbe auf einem Monitor mit 150 % und mit `--max-dimension 800` → Rahmen sitzen um die Controls,
  Ziffern bleiben lesbar (größere Schrift ab 600 px Kantenlänge)
- [ ] S26-04 **Verdeckung:** ein fremdes Fenster halb über die TestApp schieben → verdeckte Buttons bekommen keine Marke, die sichtbaren
  schon; im PNG ist das fremde Fenster zu sehen
- [ ] S26-05 **Claude Code (MCP):** nach `/mcp`-Neustart in Claude Code „Beschreibe das Fenster der WPF-TestApp“ → das Modell ruft
  `uix_page_snapshot` bzw. `uix_annotated_screenshot` auf, nennt Elemente mit `e:N` und kann sie danach mit `uix_highlight` zeigen
- [ ] S26-06 **Browser:** privates Edge mit Debug-Port (siehe S15) und einer Seite mit Login-Formular → `uix snapshot` des Fensters zeigt
  `cdp:`-Zeilen, das Passwortfeld nur als `password` ohne Wert

## S27 – Aktions-Recorder mit Code-Export (Phase 5)
Automatisch abgesichert:
- Daemon gegen Fake-Hooks (`RecorderServiceTests`, `RecorderRpcTests`, `RecorderKeysTests`): Klick/Doppelklick/Rechtsklick/
  Modifikatoren, Drag-Warnung, Mitteltaste ignoriert, `blocked`-Prozesse (Inspector samt WebView2) ignoriert, Text aus dem Feldwert,
  Übersetzungs-Fallback mit Tottaste nur nach Einstufung, benannte Tasten und Chords (`Down*3`, Win-Chord nie), Tab-Navigation,
  redigierte Passwort-/`guarded`-/höher privilegierte Ziele, Ketten-Fallback `unverified`, Hover-Wiederverwendung, Pause/Resume, nur
  der Besitzer steuert, Verbindungsende beendet die Hooks, Ausschluss mit Picker und ausgeführten Aktionen (Audit `recorderActive`),
  `dryRun` erlaubt; AK-R2 als Volltextsuche über rohe Pipe, Daemon-Log, Audit und Export.
- Plattform (`RecorderInputTests`, `RecorderBadgeDesktopTests`): injizierte Eingaben verworfen, Übersetzung, Systemmetriken; Badge
  sichtbar, Rahmen verborgen, `WDA_EXCLUDEFROMCAPTURE`, durchklickbar, nicht aktivierend, topmost.
- Codegen (`CodegenTests`): Snapshots für Python/C#/PowerShell, feindliche Zeichen (Anführungszeichen, `$`, Backtick, `{0}`,
  typografische Quotes, Bidi/Nullbreite, Zeilenumbrüche), Geheimnisse aus `UIX_SECRET_n`, Kopfkommentar mit Daemon-Befehl.
- Echt: `RecorderDesktopTests` (AK-R1, echter UIA-Treiber, eindeutige Selektoren), `RecorderExportDesktopTests` (AK-R4: Python, C# und
  PowerShell gegen einen privaten Aktions-Daemon, gleiches Action-Log), Inspector `Recorder_records_steps_live_and_exports_code`
  (AK-R5) und Vitest. `RecorderHookInputTests` (AK-R1 mit echten Hooks, markierte Eingabe) nur mit `UIX_TEST_INPUT=1`.

Vorbereitung: WPF-TestApp mit `--actions --action-log %TEMP%\wpf-actions.log`, dann `Inspector`.

- [ ] S27-01 **REC-Overlay:** „Start recording“ → `● REC` gut sichtbar am Bildschirmrand, ohne Fokus zu stehlen, klickt man durch;
  „Pause“ → `❚❚ REC paused`; in einem Screenshot (Snipping Tool) fehlt das Overlay
- [ ] S27-02 **Keine Eingabeverzögerung:** während der Aufnahme normal tippen und die Maus schnell bewegen (auch in anderen Apps) →
  kein spürbares Ruckeln, keine verschluckten Tasten oder Klicks
- [ ] S27-03 **Passwort:** ins Passwortfeld der TestApp tippen, Fokus wechseln → Schritt „redacted (sensitive)“ ohne Text; weder im
  Inspector noch in `%LOCALAPPDATA%\Uix\logs\daemon.log` steht das Passwort
- [ ] S27-04 **IME/Einfügen/Autokorrektur:** in ein Textfeld per Zwischenablage einfügen und (falls vorhanden) per IME/Emoji-Panel
  (`Win+.`) Zeichen eingeben → der `type`-Schritt enthält den tatsächlichen Feldinhalt
- [ ] S27-05 **Schrittliste:** Schritt verschieben (↑/↓), löschen, Selektor ändern, „Editor“ → Selektor steht im Editor und ist
  validiert; „Highlight“ → Rahmen um das Element; spätere Selektor-Updates überschreiben die eigene Änderung nicht
- [ ] S27-06 **Export-Optik:** Tabs Python/C#/PowerShell, „Copy“ → Code in der Zwischenablage, gut lesbar, Kopfkommentar mit dem
  Daemon-Befehl; ein redigierter Schritt liest `UIX_SECRET_1`
- [ ] S27-07 **Wiedergabe:** den exportierten Code gegen einen Daemon mit `--allow-actions --allow-process Uix.TestApp.Wpf.exe` (eigene
  Pipe) ausführen → dieselben Aktionen im Action-Log der TestApp (siehe Schnelldurchlauf Phase 5, Schritt 6)
- [ ] S27-09 **Tasten am richtigen Ort:** während der Aufnahme ins Textfeld der TestApp tippen, mit Alt+Tab in ein anderes Fenster
  wechseln und dort tippen, dann in den Inspector (z. B. ein Schrittfeld) tippen → nur der Text der TestApp erscheint als Schritt; nach
  Enter in einem Login-Formular, das den Fokus ins Passwortfeld setzt, ist der Passwortschritt redigiert
- [ ] S27-08 **Erhöhtes Fenster und Web (mit Zeit):** eine als Administrator gestartete App anklicken und darin tippen → Schritt
  redigiert (`elevated`), kein Text; im privaten Test-Edge (S15) auf einen Button mit `data-testid` klicken → Selektor bevorzugt die
  `cdp::`-Variante mit `attr.data-testid`

## S28 – Browser-Extension lesend, Treiber `web::` (Phase 6)
Automatisch abgesichert:
- Host (`Uix.NativeHost.Tests`): Framing mit Fuzzing und byteweiser Zustellung, Relay (Host-Hello zuerst, kompakte Zeilen, zu tiefe/
  kaputte Nachrichten verworfen und nie geloggt, Stücke, > 1 MiB → `TooLarge`, Warten ohne Daemon, Reconnect mit beiden Hellos,
  EOF → Exit 0), falscher Origin → Exit 2, stdout nur Frames; `uix ext install/status/uninstall` idempotent im App-Hive, ungültige IDs
  und Browser ohne Schreibzugriff.
- Extension (Vitest): feste Befehlsliste, Parameterprüfung, Backoff/Reconnect, Snapshot-Reihenfolge, fehlende Freigabe/nicht skriptbar,
  Knotenbudget, Hit-Test-Abstieg; Quelltext- und Manifest-Vertrag; `ExtensionBundleContractTests` über die gebauten Bundles.
- Treiber/Router (`Uix.Driver.Web.Tests`, `MultiTechRoutingTests`): Rechtecke, Bäume, Properties ohne Werte, Caches, Hänger nur pro
  Tab, Stale, Ersetzen einer Verbindung, Client-Prüfung der Bridge-Pipe, `web` nur gestitcht, wo `cdp` nichts stitcht.
- Echt (Playwright-Chromium + Test-Build + echter Native Host): AK-W1…W4 inklusive Skalierung 1.5, Zoom 125 %, Service-Worker-Stopp,
  Daemon-Neustart und Browser-Ende.

Vorbereitung (nur manuell, schreibt HKCU): `uix ext install` (Edge und Chrome), dann in Edge `edge://extensions` → Entwicklermodus →
„Entpackt laden“ → `artifacts\browser-extension\prod` (ID `ojlnpanoofjepfhkkehjgkmfeggbnkbn`). Zum Schluss `uix ext uninstall` und die
Extension entfernen.
- [ ] S28-01 **Popup:** Symbol der Extension → Popup zeigt „Daemon verbunden“ (bzw. nicht verbunden, wenn kein Daemon läuft), Version,
  Freigabe „diese Site“/„alle Sites“; nach dem Widerruf liest Uix die Seite nicht mehr (`uix validate "… >> web::*"` meldet den Grund)
- [ ] S28-02 **Echtes Profil:** nach Freigabe für eine Site (z. B. die Web-TestApp über `localhost`) liefert
  `uix validate "window[process=\"msedge.exe\"] >> web::button"` Treffer; `uix status` zeigt `web: ready – edge … (pid …, extension 0.1.0)`;
  Passwortfelder zeigen in `uix props` keinen Wert
- [ ] S28-03 **Kein Autostart:** ohne laufenden Daemon bleibt der Browser ruhig (kein `uix.exe`-Prozess entsteht); startet man den
  Daemon, verbindet sich der Host binnen ~2 s (`uix status`)
- [ ] S28-04 **Highlight:** `uix highlight "window[process=\"msedge.exe\"] >> web::button[attr.data-testid=\"save\"]"` → Rahmen liegt
  genau auf dem Button, auch nach Zoom (Strg +) und auf einem Monitor mit anderer Skalierung
- [ ] S28-05 **Edge-Sidebar und Split Screen (falls per Policy möglich):** mit geöffneter Sidebar bzw. zwei Tabs im Split Screen liegen
  die Rahmen weiter genau (Viewport-Ursprung kommt aus dem Render-Widget, nicht aus der Extension)
- [ ] S28-06 **`uix ext status`:** zeigt pro Browser Registrierung, Manifest, Host-Version und die verbundene Sitzung; nach
  `uix ext uninstall` sind die Schlüssel unter `HKCU\Software\Microsoft\Edge\NativeMessagingHosts\uix.bridge` und
  `…\Google\Chrome\…` weg, fremde Hosts unverändert

## S29a – Aktionen über `web::` (Phase 6)
Automatisch abgesichert:
- Bridge/Daemon (`WebActionDaemonTests`, `WebActionTests`, `ActionPolicyTests`, `BridgeContractTests`): ein read-only-Daemon schickt
  nie `act.*` (auch nicht bei `dryRun`) und meldet `daemon.hello { actions: false }`; `web` ohne `allowedOrigins` → Startfehler bzw.
  `originNotAllowed`, Warnzeile bei Policies ohne `techs`; Seiten- und Frame-URL gegen `allowedOrigins`, erneute Prüfung im Ausführer;
  Passwort/OTP → `sensitiveTarget`, TOCTOU in der Seite → nichts getippt; `sendKeys` semantisch → `noSemanticEquivalent`; keine
  Bestätigung binnen 1 s → `dispatched` + `TargetBusy`, kein Retry; getippter Text nie in Antwort, Audit, Log.
- Extension (Vitest): `act.*` vor `daemon.hello { actions: true }` → `Refused`; `DocumentChanged`/`NoSiteAccess`/`NotDelivered`;
  Einmal-Token-Handshake gegen gefälschte Melder; Quelltext-Vertrag (Werte nur in `fieldValue.ts`, keine Navigation/`submit`).
- Echt (Test-Build + echter Native Host, In-Process-Daemon mit Aktionen, nur semantisch): `actions.html` in Playwright-Chromium und in
  einem privaten Edge **ohne** Debug-Port – click/Doppelklick/invoke/focus/type/select, offenes und geschlossenes Shadow-DOM,
  same-origin-Frame, OOPIF, Passwortsperre, Auto-Wait, verdeckt/deaktiviert/schreibgeschützt, Scrollen.

Vorbereitung wie S28 (Extension aus `artifacts\browser-extension\prod` in Edge, `uix ext install`), Web-TestApp z. B. über
`python -m http.server 8080 --directory tests\TestApps\Web` (dann ist `{{OTHER_ORIGIN}}` nicht ersetzt: OOPIF-Fälle nur in den
automatischen Tests). Policy-Datei `web-policy.json`: `{"actions":{"techs":["web"],"modes":["semantic","hardware"],"allowedOrigins":["http://localhost:8080/"]}}`,
Daemon: `uix daemon --allow-actions --allow-process msedge.exe --policy web-policy.json --pipe uix.manual --exit-with <PID der Shell>`.
- [ ] S29a-01 **Klick und Tippen im echten Profil:** `uix click --pipe uix.manual "window[process=\"msedge.exe\", name^=\"Uix Web Actions\"] >> web::button[attr.id=\"go\"]"`
  → `#log` zeigt `click go`, die CLI nennt die Warnung `SyntheticEvents`; `uix type … >> web::input[attr.id=\"name\"]" "Hallo"` →
  `input name=Hallo`; das Fenster der Seite muss dafür nicht im Vordergrund sein
- [ ] S29a-02 **Hardware-`sendKeys`:** `uix send-keys --pipe uix.manual "… >> web::input[attr.id=\"name\"]" "Ctrl+A Delete"` (Maus
  und Tastatur ≥ 5 s nicht berühren) → Feld leer, `#log` zeigt `key name Delete`; mit `--mode semantic` → Exit 2 `noSemanticEquivalent`
- [ ] S29a-03 **Freigabe widerrufen:** im Popup die Site-Freigabe entziehen, dann `uix click …` → Fehler `AccessDenied` (bzw. Timeout,
  weil der Tab nicht mehr lesbar ist); nach erneuter Freigabe geht der Klick wieder
- [ ] S29a-04 **Fremde Seite:** denselben Klick auf eine Seite außerhalb von `allowedOrigins` (z. B. `http://127.0.0.1:8080/actions.html`)
  → `ActionDenied originNotAllowed`; ohne `"techs"` in der Policy steht beim Start eine Warnzeile zu `web` im Daemon-Log
- [ ] S29a-05 **User-Aktivierung:** ein Klick auf einen Button, der `window.open` aufruft, öffnet semantisch kein Popup (Warnung
  `SyntheticEvents`), mit `--mode hardware` schon

## S29b – `web::` in Snapshot, Set-of-Mark, Recorder, Inspector, CLI, Python, MCP (Phase 6)
Automatisch abgesichert:
- Daemon gegen die Fake-Extension (`WebSnapshotDaemonTests`, `WebRecorderDaemonTests`): `page.snapshot` stitcht die Sicht der
  Extension unter das Browserfenster und entfernt UIAs eigene Kopie (RootWebArea), Browser-Chrome bleibt; nie ein Wert, Passwort,
  One-Time-Code und Textarea-Inhalt markiert bzw. nie als Name; Zustände `checked`/`selected`, Labels; offenes Shadow-DOM, Frames;
  gefälschte Namen und Tags erzeugen keine Legendenzeile (`x_e:2`); Marken nur für sichtbare Elemente, `e:N` dienen `dryRun` und
  Aktion; Tab ohne Site-Freigabe → `PartialResult`. Recorder: Klick → eindeutiger `web::`-Selektor mit `attr.data-testid`, UIAs
  Selektor als Alternative; One-Time-Code (UIA kennt ihn nicht als geheim) über die Extension redigiert, Wert nie gelesen; Passwort
  über `IsPassword`; Klicks in `blocked`-Prozesse ignoriert.
- Native Host/Extension (`RelayTests`, Vitest): nach dem Ende des Daemons meldet der Host `host.daemonClosed`, die Extension vergisst
  `daemon.hello` (Popup „wartet auf Daemon“, `act.*` gesperrt) und zeigt nach dem nächsten Hello wieder „verbunden“; Textarea-Text
  und Textknoten in Textareas verlassen die Seite nicht.
- Echt (privates Edge **ohne** Debug-Port, Test-Build + echter Native Host, In-Process-Daemon mit `techs: ["web"]`):
  `WebSnapshotDesktopTests` – `uix snapshot`/`--offscreen`, `uix screenshot --annotate` (Marken nur, wenn kein anderes Fenster den
  Browser verdeckt, sonst Skip), `uix validate`/`generate`/`click`/`type`/`select` mit `--pipe`, Python-Client, `uix mcp`
  (`Drivers: … web ready`, 14 Lese-Tools); CDP-Snapshot zeigt jetzt ebenfalls Shadow-Inhalt (`CliSnapshotMultiTechDesktopTests`).
- Inspector (Vitest): Badge `web` mit eigener Farbe, Treiberhinweise (`uix ext install` bzw. Site-Freigabe), „Inspect with web“ neben
  `cdp`, Warnungstext `SyntheticEvents`.

Vorbereitung wie S28/S29a (Extension aus `artifacts\browser-extension\prod` in Edge, `uix ext install`, Web-TestApp über
`python -m http.server 8080 --directory tests\TestApps\Web`, Edge **ohne** `--remote-debugging-port`).
- [ ] S29b-01 **Popup-Status:** Popup offen lassen, `uix stop` → binnen ~1 s „wartet auf Daemon“ (nicht mehr „verbunden“); `uix status`
  (Autostart) → das Popup springt wieder auf „verbunden“
- [ ] S29b-02 **Snapshot im echten Profil:** `snapshot.html` öffnen, `uix snapshot "window[process=\"msedge.exe\", name^=\"Uix Web Snapshot\"]"`
  → `web:`-Zeilen, „Schatten offen/zu“, kein `anna`, `Geheim-4711`, `OTP-90210`, `Notiz-Geheim-55`; mit offenem DevTools-Port derselbe
  Aufruf → `cdp:`-Zeilen statt `web:` (nie doppelt)
- [ ] S29b-03 **Set-of-Mark:** `uix screenshot "<Fenster>" --annotate --out marks.png` mit sichtbarem Browser → Marken sitzen auf den
  Elementen, keine auf dem Passwortwert, Legende auf stdout; mit einem halb überdeckenden Fenster fehlen die verdeckten Marken
- [ ] S29b-04 **Inspector:** Treiberliste zeigt `web` (Tooltip mit Browser/Version), ohne verbundenen Browser den Hinweis auf
  `uix ext install`; „Inspect with web“ auf dem Browserfenster wählt das DOM-Element, Badge `web` im Baum und im Attribut-Panel;
  „Test action“ → Dry run und Execute (Warnung `SyntheticEvents`)
- [ ] S29b-05 **Recorder:** im Inspector aufnehmen, in `actions.html` auf „Go“ klicken und in das Namensfeld tippen → Schritte mit
  `web::…[attr.id="go"]` bzw. Text; Tippen in das Passwort- und OTP-Feld → redigiert (`sensitive`)

## S30a – SAP GUI Scripting `sap::` lesend (Phase 6)
Automatisiert abgedeckt (kein SAP GUI auf dem Entwicklungsrechner):
- `FakeSapGuiApi` (`SapDriverTests`, `SapContractTests`, `SapRoutingTests`): Vokabular, Identität mit Bildschirm (`ElementStale`),
  Grids/Table-Controls ohne Scrollen, Passwortfeld nie gelesen, Busy/Hänger/Watchdog, `DisabledByServer`, Diagnosen, Allowlist und
  Verbotsliste (auch per Quelltext-Scan), **0 COM-Aufrufe** ohne `sap::`/`tech: "sap"` (Hover, Baum, UIA-Selektor, UIA-Snapshot).
- Test-COM-App über die ROT (`SapAppDesktopTests`, `CliSapDesktopTests`): prozessübergreifend, STA-Lane, Kalibrierung, Hänger nur für
  den hängenden Prozess, Busy, modales Fenster, Bildschirmwechsel, `uix status/validate/generate/snapshot --pipe`, strikter Hit-Test.

**Prüfplan SAP-Workstation** (SAP GUI for Windows ≥ 7.60, Testsystem/-mandant, Benutzer **ohne** produktive Berechtigungen; nur lesend,
keine Transaktion per Uix starten). Vorher: `uix stop`, damit der Daemon die aktuelle Konfiguration liest.
- [ ] S30a-01 **Status ohne SAP Logon:** SAP Logon beenden → `uix status` zeigt `sap: unavailable – SAP Logon is not running`; ohne
  SAP-GUI-Installation „SAP GUI for Windows is not installed“
- [ ] S30a-02 **Client-Scripting aus:** SAP-GUI-Optionen → Barrierefreiheit & Scripting → Scripting „Skripting aktivieren“ aus, SAP Logon
  starten → `sap: unavailable – SAP GUI scripting is disabled on this client (…)`; wieder einschalten → `ready`
- [ ] S30a-03 **ROT-Eintrag:** angemeldet (z. B. SU3 oder Startbild) `uix validate "window[class=\"SAP_FRONTEND_SESSION\"] >> sap::text-field"`
  → Treffer. Trifft nichts, Daemon-Log prüfen (ROT-Name `SAPGUI`?) und notieren, wie sich SAP GUI in der ROT meldet (`SPEC.md` §20.3.6)
- [ ] S30a-04 **WarnOnAttach/WarnOnConnection:** mit eingeschalteten Hinweisen zeigt `uix status` „SAP GUI asks the user on first
  access“. Inspector öffnen, über das SAP-Fenster hovern und den Baum aufklappen → **kein** SAP-Dialog („Ein Skript versucht …“);
  erst „Inspect with sap“ bzw. ein `sap::`-Selektor löst ihn aus. Den Dialog ablehnen → Fehler/Teilergebnis, Daemon läuft weiter
- [ ] S30a-05 **Hover und Picker ohne Tech:** `uix pick` über SAP-Elementen → nur UIA-Elemente, keine SAP-Abfrage (kein Dialog);
  `uix pick --tech sap` → SAP-Element mit Rolle (`text-field`, `button`, …), `aid` = DDIC-Name, Selektor `… >> sap::…[name="…"]`
- [ ] S30a-06 **DPI:** bei 100 % und 150 % Skalierung (Monitor wechseln) `uix highlight "<sap-Selektor>"` → Rahmen sitzt auf dem Feld
  (Kalibrierung gegen `GetWindowRect`; notieren, ob `ScreenLeft/Top` physisch oder logisch meldet)
- [ ] S30a-07 **Busy:** eine lange laufende Auswertung starten (Sanduhr), sofort `uix validate "… >> sap::*"` → `PartialResult` „session
  busy (server round trip)“ bzw. `Timeout` binnen ≤ 5 s; andere Apps (`uix tree`) antworten sofort
- [ ] S30a-08 **Bildschirmwechsel:** Element per `uix pick --tech sap` merken (`e:N`), in SAP auf ein anderes Bild wechseln →
  `uix props e:N` meldet `ElementStale`
- [ ] S30a-09 **GuiGridView/Table-Control:** ALV-Liste (z. B. SE16 im ALV-Grid) → `… >> sap::grid-view > sap::row` liefert nur die
  sichtbaren Zeilen, Zellen mit `column` = technischer Spaltenname und Text = Zellwert; die Liste scrollt **nicht**; weiter unten liegende
  Zeilen fehlen mit Hinweis „not loaded“
- [ ] S30a-10 **Passwortfeld:** Anmeldebild mit eingetipptem Passwort → `uix snapshot "<SAP-Fenster> > sap::user-area"`, Properties
  im Inspector und `uix validate --json` zeigen den Text nicht („(hidden: password field)“), auch nicht im Daemon-Log
- [ ] S30a-11 **Modales Fenster:** Popup (z. B. Sicherheitsabfrage) offen → `… >> sap::modal-window` bzw. Selektor am Popup-Fenster
  trifft dessen Buttons; nach dem Schließen `ElementStale`
- [ ] S30a-12 **Server-Scripting aus:** auf einem System mit `sapgui/user_scripting = FALSE` → `PartialResult` mit Hinweis auf
  `sapgui/user_scripting`, keine Exception
- [ ] S30a-13 **Inspector:** Treiberliste zeigt `sap` (Hinweistexte), Badge `sap` mit eigener Farbe im Baum und Attribut-Panel,
  „Inspect with sap“ nur auf SAP-Fenstern

## S30b – SAP-Aktionen hinter dem Guard (Phase 6)
Automatisiert abgedeckt (kein SAP GUI auf dem Entwicklungsrechner):
- `FakeSapGuiApi` (`SapActionTests`): Methode pro Rolle, virtuelle Tasten, Zustandslesen ohne Aktions-Member, genau ein Aufruf pro
  Aktion unter einer `SapActionGrant`, Verifikation, Passwort nie zurückgelesen, Combobox/Grid/Table-Control/Fenster-Tasten,
  1-s-Frist mit `Busy`, widerrufene Grant.
- Echte Pipe mit Router und Guard (`SapActionDaemonTests`, `ActionPolicyTests`, `McpActionTests`, Vitest): Read-only-Beweis, `guarded`
  SAP Logon, `techs`, `actions.sap.allowOkCode`, `sensitiveInput`, `dispatched` + `TargetBusy`, Grundtexte; nie Text in Antwort,
  Audit oder Log.
- Test-COM-App (`CliSapActionDesktopTests`): `uix click/type/select/focus/send-keys` mit Action-Log, OK-Code verweigert bzw. mit Flag,
  Server-Roundtrip, Python-Client, Read-only-`dryRun`; Set-of-Mark über `sap::` (`CliSapDesktopTests`).

**Prüfplan SAP-Workstation** (wie S30a: Testsystem/-mandant, Benutzer **ohne** produktive Berechtigungen; nur Transaktionen ohne
Buchung, z. B. SU3 „Eigene Daten“ ohne Sichern). Policy-Datei `%TEMP%\sap.json`:
`{"actions":{"allowedProcesses":["saplogon.exe!"],"techs":["sap"],"modes":["semantic"]}}`. Aktions-Daemon in einer eigenen Konsole:
`uix daemon --allow-actions --allow-process saplogon.exe! --policy %TEMP%\sap.json --no-hardware --pipe uix.sap --replace`; alle Befehle
unten mit `--pipe uix.sap`. `<W>` steht für `window[class=\"SAP_FRONTEND_SESSION\"]`.
- [ ] S30b-01 **`guarded`:** Daemon mit `--allow-process saplogon.exe` (ohne `!`; ebenso `sapgui.exe` bei per Verknüpfung gestarteten
  Sitzungen) → `uix click "<W> >> sap::button[name=\"…\"]"` endet
  mit Exit 4, `ActionDenied protectedProcess` und dem Hinweis `saplogon.exe!`; nichts passiert in SAP
- [ ] S30b-02 **Read-only:** gegen den Sitzungs-Daemon (ohne `--allow-actions`) → `uix click … --dry-run --json` zeigt `method`
  `sap.press` und die Prüfungen, ohne Dry-Run Exit 4 `ActionsDisabled`; SAP reagiert nicht
- [ ] S30b-03 **Klick:** in SU3 auf einen Reiter (`sap::tab[name="…"]`) und einen Button → Ergebnis `sap.select` bzw. `sap.press`, SAP
  zeigt den Reiter bzw. reagiert; der Mauszeiger bewegt sich nicht, SAP muss nicht im Vordergrund sein
- [ ] S30b-04 **Tippen:** `uix type "<W> >> sap::text-field[name=\"…\"]" "Test 123" --json` → `verified: true`; `--append` hängt an;
  `%LOCALAPPDATA%\Uix\logs\actions.log` und das Daemon-Log enthalten „Test 123“ nicht
- [ ] S30b-05 **Combobox und Checkbox:** `uix select "<W> >> sap::combo-box[name=\"…\"]" --item "<Text>"` → Eintrag gewählt,
  `verified: true`; `uix click` auf eine Checkbox schaltet um, `uix select` setzt sie
- [ ] S30b-06 **Tasten:** `uix send-keys "<W> >> sap::text-field[name=\"…\"]" "F3"` → SAP geht zurück (`sap.sendVKey`); danach meldet
  ein altes `e:N` `ElementStale`. `uix send-keys … "Ctrl+A"` → Exit 4 `modeNotAllowed` (nur Hardware, Daemon mit `--no-hardware`)
- [ ] S30b-07 **OK-Code-Feld:** `uix type "<W> >> sap::okcode-field" "/nSU3"` → Exit 4 `ActionDenied okCodeNotAllowed`, das Feld bleibt
  leer; `uix focus` auf das Feld geht; `uix send-keys` mit mehr als einer Taste (z. B. `"Tab Enter"`) auf ein beliebiges SAP-Feld → ebenfalls
  `okCodeNotAllowed`. Mit `"sap":{"allowOkCode":true}` in der Policy (Daemon neu starten) wird der Text gesetzt,
  `uix send-keys … "Enter"` startet die Transaktion
- [ ] S30b-08 **Passwortfeld:** Anmeldebild einer zweiten Verbindung → `uix type "<W> >> sap::password-field" "…"` → `ActionDenied
  sensitiveTarget`; mit `--allow-sensitive-input` (neuer Daemon) wird das Feld gefüllt (Sternchen), das Ergebnis hat kein `verified`,
  Audit- und Daemon-Log enthalten das Passwort nicht
- [ ] S30b-09 **Server-Roundtrip:** eine Aktion, die eine längere Auswertung startet (z. B. „Ausführen“ eines Reports, F8) → nach ~1 s
  `executed: true` mit Warnung `TargetBusy`; ein sofortiges `uix validate "<W> >> sap::*"` meldet `PartialResult`/`Timeout` (busy),
  danach antwortet SAP wieder normal; die Aktion wird **nicht** wiederholt
- [ ] S30b-10 **WarnOnAttach bei der ersten Aktion:** mit eingeschalteten Hinweisen und frisch gestartetem SAP Logon zuerst eine
  Aktion → SAP fragt nach; ablehnen → Fehler ohne Absturz, der Daemon läuft weiter; zustimmen → nächste Aktion geht
- [ ] S30b-11 **Grid und Table-Control:** in einer ALV-Liste `uix select "<W> >> sap::grid-view > sap::row[row=\"2\"]"` → Zeile markiert;
  `uix click` auf eine Grid-Zelle → aktuelle Zelle; in einem Table-Control `uix type` in eine änderbare Zelle einer sichtbaren Zeile →
  Wert gesetzt, nichts gescrollt; Zellen nicht geladener Zeilen gibt es nicht (`NotActionable notFound`)
- [ ] S30b-12 **Inspector „Test action“:** mit `Inspector --pipe uix.sap` ein SAP-Element per „Inspect with sap“ wählen → „Dry run“ zeigt
  `sap.*` und die Prüfungen, „Execute“ führt aus; beim OK-Code-Feld steht der Grundtext zu `actions.sap.allowOkCode`
- [ ] S30b-13 **Recorder:** im Inspector aufnehmen, in SAP klicken und tippen → Schritte mit UIA-Selektoren (kein `sap::`, keine
  SAP-Abfrage/kein Scripting-Dialog), getippter Text als redigierter Platzhalter (`guarded`)
- [ ] S30b-14 **MCP:** `uix mcp --allow-actions --allow-process saplogon.exe --pipe uix.sap` in Claude Code → `uix_click` auf einen
  SAP-Button geht; `uix_type` ins OK-Code-Feld liefert `ActionDenied (okCodeNotAllowed …)` mit dem Hinweis
- [ ] S30b-15 **Aufräumen:** Daemon-Konsole mit `Strg+C` beenden; `uix status --pipe uix.sap` → kein Daemon
