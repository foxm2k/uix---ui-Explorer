# CLAUDE.md

Uix ist ein Clean-Room Multi-Tech UI-Explorer & Selector-Daemon für Windows.
Phase 1: UIA-Treiber, Live-Picker mit Highlight-Overlay, Visual Tree, Selektor-Editor mit Attribut-Panel, Validate/Highlight.
Phase 1.5: MCP-Server (`uix mcp`).

- **Was** gebaut wird: `SPEC.md` – verbindlich; Abweichungen erst mit dem User klären. Phase 2 (S10–S13): `docs/SPEC-PHASE2.md` – ebenso verbindlich und bei Phase-2-Themen vorrangig.
- **Wie** es gebaut ist: `docs/ARCHITECTURE.md`
- **Manuelle Prüfungen** (Overlay, Picker, GUI, DPI): `docs/manual-tests.md`

> Stand: Slices S1–S4 umgesetzt (Daemon, Picker, Overlay, Baum/Properties, Handle-Registry, Watchdog, Selektor-Engine in `Uix.Core`, `selector.parse/validate`, Multi-Highlight, Generator und `SelectorModel` mit `selector.generate/model/build`, Selektor im Pick; `uix daemon|pick|status|stop|tree|path|props|at|validate|highlight|generate`, `tools/smoke.py`) sowie S5 (Schema-Export, generierte TS-Typen, WebView2-Shell `Uix.Inspector` mit Bridge und `--dev-ws`, React-Gerüst mit TS-JSON-RPC-Client und Verbindungsstatus), S6 (GUI: virtualisierter Baum mit Views, Filter und Tastatur, Property-Panel, Highlight, Live-Pick mit Pfad-Reveal) und S7 (CodeMirror-6-Selektor-Editor mit eigenem Highlighting, Live-Diagnosen per `selector.parse`, Validate/Highlight mit Treffern pro Segment, Attribut-Panel mit `selector.build`, Out-of-Sync und „Relink“) sowie S8 (UIA-Worker pro Zielprozess mit Desktop-Lane, Obergrenze und Idle-Cleanup; Shutdown-Race; Pfad im Pick-Budget; verschachtelte `>>`-Kontexte ohne Doppelsuche und in Dokumentreihenfolge; `F2`-Pause mit `picker.paused`; `uix daemon --automation uia2`; NFR-Tests) und S9 (`uix mcp`: MCP-Server über stdio in `Uix.Mcp` mit 11 Tools, Schemas aus dem Protokoll-Export, `.mcp.json`). Phase 1 und 1.5 sind damit automatisiert fertig, offen ist nur der manuelle Endtest (`docs/manual-tests.md`, inkl. S9 mit echtem Claude Code; der User testet gesammelt am Ende von Phase 2). **Phase 2** läuft: S10 Screenshots ist umgesetzt (`element.screenshot`, `uix screenshot`, 12. MCP-Tool `uix_element_screenshot` mit `ImageContent`, Vorschau im Inspector), ebenso S11 Fuzzy `~=` (`FuzzySimilarity` in `Uix.Core`, optionaler Schwellwert, `FilterOp.fuzzy` + `ModelAttribute.threshold`, Capability `fuzzy`, Warnung `FuzzyLooksLikeRegex`, Tokenizer und Schwellwertfeld im Attribut-Panel, MCP-Kurzreferenz) und S12a räumliche Anker (`:right-of/left-of/above/below/near(…)` in `Uix.Core` mit Abstandssortierung, `INode.Bounds`, UIA-Key `labeledby`, Generator-Schritt 4b, `selector.anchor`, `SegmentResult.anchors`, `ModelSegment.anchors`, Capability `spatial`, `uix validate` mit Anker-Zählung, Tokenizer, TestApp-Formular) und S12b Anker im Inspector (Anker-Sektion im Attribut-Panel, „Pick anchor“ über `PickController.start(anchorFor)` → `selector.anchor` → `selector.build`, Anker-Zählung und Hinweise im Validate-Ergebnis); offen ist nur S13 Python-Client (`docs/SPEC-PHASE2.md`, Slice-Tabelle in `docs/ARCHITECTURE.md` §9); `protocolVersion` bleibt 1, neue Funktionen als Capabilities.

## Befehle
- Build: `dotnet build Uix.slnx` – Ausgaben landen in `artifacts/bin/<Projekt>/debug/` (z. B. `artifacts/bin/Uix.Cli/debug/uix.exe`)
- Tests laufen über Microsoft.Testing.Platform (`global.json`), daher MTP-Filter statt `--filter`:
  - Unit- & Contract-Tests: `dotnet test --solution Uix.slnx --filter-not-trait "Category=Desktop"`
  - Desktop-Integrationstests (öffnen kurz die TestApps, brauchen interaktive Sitzung, Projekte nacheinander): `dotnet test --solution Uix.slnx --filter-trait "Category=Desktop" --max-parallel-test-modules 1 --ignore-exit-code 8` (Exit 8 = Projekt ohne Desktop-Tests)
  - Alles: `dotnet test --solution Uix.slnx --max-parallel-test-modules 1`
  - Ein Projekt: `dotnet test --project tests/Uix.Daemon.Tests …`
- Daemon im Vordergrund (Log auf stderr): `artifacts/bin/Uix.Cli/debug/uix.exe daemon [--automation uia3|uia2]` (UIA2 nur manuell; der Autostart nutzt immer UIA3)
- CLI: `uix pick [--json]` (`F2` pausiert 3 s), `uix status`, `uix stop`; Clients starten den Daemon bei Bedarf selbst (Log dann in `%LOCALAPPDATA%\Uix\logs\daemon.log`)
- **Achtung:** `uix pick` installiert globale Maus-/Tastatur-Hooks und schluckt den nächsten Linksklick bzw. `Esc` des Users. Nur kurz und mit Ankündigung starten (z. B. `timeout -s KILL 2 uix pick`).
- Lesend, ohne Hooks: `uix tree [--depth 2] [--process notepad.exe] [--root e:N] [--view control|raw|content] [--limit 50] [--json]`, `uix path e:N`, `uix props e:N`, `uix at <x> <y>` (physische Pixel). elementIds gelten, solange Daemon und Element leben.
- TestApps: `artifacts/bin/Uix.TestApp.Wpf/debug/Uix.TestApp.Wpf.exe` (Button „UI 10 s einfrieren“ für Timeout-Tests, Gruppe „Formular“ `AnchorForm` mit namenlosen Feldern für Anker/`labeledby`), `artifacts/bin/Uix.TestApp.WinForms/debug/Uix.TestApp.WinForms.exe`; beide mit `--topmost --position x,y`; WPF zusätzlich `--software-rendering` (Pixel-Tests) und die Farbfläche `ColorSwatch` (vier Quadranten)
- Selektoren (lesend): `uix validate "<selector>" [--timeout 5000] [--max 100] [--highlight] [--json]` (Exit 0 = Treffer, 2 = kein Treffer, 1 = Fehler mit Position)
- Generator (lesend): `uix generate e:N [--model] [--json]` (Exit 0 = eindeutig, 2 = nicht eindeutig); `uix pick` zeigt den generierten Selektor
- **Nie `notepad.exe` o. Ä. aus Tests/Probes starten:** Windows-11-Notepad öffnet sich als Tab im (evtl. vorhandenen) Fenster des Users; Tests nutzen nur die TestApps
- Screenshot (lesend, keine Hooks): `uix screenshot <e:N | "<selector>"> | --rect x,y,w,h --out <datei.png | -> [--padding N] [--max-dimension N] [--json]` (Exit 0 = geschrieben, 2 = Selektor trifft nicht genau ein Element, 1 = Fehler, z. B. `NotCapturable`). Nimmt auf, was der User sieht; Overlays des Daemons sind nie im Bild
- Highlight (nur Overlay, keine Hooks): `uix highlight "<selector>" | --element e:N… | --rect x,y,w,h… [--color #RRGGBB] [--label …] [--duration 3000]`, `uix highlight --clear`
- Protokoll-Smoke (nur Python-Standardbibliothek, Daemon muss laufen): `python tools/smoke.py ["<selector>"]`
- MCP-Server (stdio, nur MCP auf stdout, Log auf stderr): `uix mcp [--verbose] [--no-autostart] [--pipe NAME]`. `.mcp.json` startet `artifacts/mcp/uix.exe mcp`, einen Spiegel der Debug-Ausgabe, den `dotnet build` nur aktualisiert, solange ihn kein Prozess nutzt (sonst Meldung „artifacts/mcp is in use“; dann MCP-Server neu starten und `uix stop`)
- Inspector: `artifacts/bin/Uix.Inspector/debug/Uix.Inspector.exe [--dev-ws [--dev-ws-port N] [--dev-url URL]] [--daemon PATH] [--pipe NAME] [--no-autostart]`; Log in `%LOCALAPPDATA%\Uix\logs\inspector.log`. `dotnet build` baut das Frontend mit (npm, inkrementell; `-p:SkipInspectorWeb=true` überspringt)
- Web-UI: `npm --prefix src/inspector-web run dev | build | test | lint`. Dev-Workflow: `run dev` plus `Uix.Inspector.exe --dev-ws` (Browser-URL mit Token steht im Inspector-Log)
- Protokoll-Typen regenerieren: `dotnet run --project tools/SchemaExport` (schreibt `protocol/schema/*.json` und `src/inspector-web/src/generated/protocol.ts`; `-- --check` prüft nur)

## Architektur-Invarianten – nicht verletzen
1. `Uix.Core` hat keine Abhängigkeit zu Windows, FlaUI oder COM. Treiber implementieren `IDriver`/`INode`.
2. Im Selektor-AST sind `role`, Attribut-Keys und `tech` **offene Strings** – keine UIA-Enums in `Uix.Core`. Die Bedeutung (bekannte Rollen/Keys, Mapping auf ControlType) liegt ausschließlich im Treiber.
3. Alle FlaUI-/UIA-Aufrufe laufen über den `WorkerPool` des UIA-Treibers: isolierte MTA-Worker pro Zielprozess plus ein Desktop-Worker (höchstens 16 Prozess-Lanes + Overflow-Lane, ≤ 2 hängende Worker pro Lane, Idle-Cleanup nach 60 s). Aufrufe auf einem Element gehen an die Lane seines Prozesses (`UiaElementHandle.Lane`), Desktop-Aufrufe an die Desktop-Lane – nie im RPC-Handler direkt, nie auf dem Win32-UI-Thread, nie in Hook-Callbacks. Eine hängende App darf weder Anfragen an andere Apps noch desktopweite `>>`-Suchen blockieren (abgesichert durch `UiaWorkerLaneDesktopTests`).
4. Low-Level-Hook-Callbacks führen nur `PickerInputFilter` aus, schreiben in Channels und kehren sofort zurück.
4a. Bricht die Verbindung des Clients ab, der `picker.start` aufgerufen hat, beendet der Daemon den Picker sofort: Hooks aushängen, Overlay schließen (abgesichert durch `DaemonRpcTests`).
5. Inspector (Shell + Web) kennt nur das Protokoll. Keine Projekt-Referenz von `Uix.Inspector` oder `Uix.Mcp` auf Core/Driver/Daemon.
6. Elemente werden nur als opake `elementId` nach außen gegeben. Veraltete Elemente → Fehler `ElementStale`, niemals Crash.
7. Koordinaten sind immer physische Bildschirmpixel; der Daemon ist PerMonitorV2-aware.
8. Phase 1 ist read-only: keine Klicks/Eingaben in Ziel-Apps (einzige Ausnahme: der vom Picker geschluckte Klick).
9. Wire-Format ist echtes NDJSON: StreamJsonRpc immer mit `NewLineDelimitedMessageHandler` + `SystemTextJsonFormatter` und den gemeinsamen `UixJson.Options`. Kein `HeaderDelimitedMessageHandler`, kein Newtonsoft.
10. Protokoll-DTOs sind flach: keine Union-/Polymorphie-Typen, kein `object`/`JsonElement`, keine Tupel-Arrays. Alternativen werden als optionale Felder modelliert (`{ elementId?, rect? }`), „genau eins gesetzt“ prüft der Server (`InvalidParams`). Enums nur als String-Enums.
11. Protokolländerung = DTO in `Uix.Protocol` ändern → `tools/SchemaExport` laufen lassen → Protokoll-Tabelle in `SPEC.md` aktualisieren → Contract-Snapshots aktualisieren. Breaking Change nur mit Bump von `protocolVersion`.

## Clean-Room-Regeln
- Nichts von UiPath, Ranorex oder anderen proprietären Tools kopieren, dekompilieren oder als Vorlage nutzen (Code, Doku, Icons, Syntax). Erlaubt sind nur allgemein bekannte UX-Konzepte.
- Die Selektor-Syntax ist eigenständig (CSS-artig, siehe SPEC §5). Nicht an UiPath-XML oder RxPath annähern.
- Neue Abhängigkeiten nur mit permissiver Lizenz (MIT/Apache-2.0/BSD) und erst nach Rückfrage.
  Indirekte, reine Build-/Dev-Abhängigkeiten, die nicht im ausgelieferten Produkt landen (z. B. `lightningcss` MPL-2.0, `caniuse-lite` CC-BY-4.0 unter Vite), sind in Ordnung.

## Konventionen
- Code, Bezeichner, Kommentare, Commit-Messages: Englisch. Projektdoku und Specs: Deutsch.
- C#: `Nullable` enable, `TreatWarningsAsErrors`, file-scoped namespaces, async bis zum RPC-Rand, `CancellationToken` immer durchreichen. Gemeinsame Einstellungen in `Directory.Build.props`, Paketversionen zentral in `Directory.Packages.props`.
- P/Invoke ausschließlich via CsWin32 (`NativeMethods.txt`), kein handgeschriebenes `DllImport`.
- TypeScript: `strict`, kein `any`; Protokolltypen nur aus `src/inspector-web/src/generated/` (generiert, eingecheckt, nie von Hand editieren).
- Parser, Matcher und Generator werden test-first gegen `FakeTree` entwickelt. Jeder Bugfix bekommt einen Regressionstest.
- Gearbeitet wird in vertikalen Slices (siehe `docs/ARCHITECTURE.md` §9). Ein Slice ist fertig, wenn Build und alle automatisierten Tests (inkl. Desktop und CLI) grün sind, die Einträge in `docs/manual-tests.md` ergänzt sind und der Status übergeben ist (siehe Arbeitsregeln).

## Arbeitsregeln (dauerhaft)
1. **Autonomes Testen:** Der User testet erst am Ende von Phase 1 manuell. Nach einzelnen Slices keine manuellen Tests anfordern, sondern alles maximal über automatisierte Unit-, Contract-, Desktop- und CLI-Tests absichern (`tests/Uix.Cli.Tests` startet die echte `uix.exe`). Rein visuelle Prüfungen (Overlay-Optik, DPI, Multi-Monitor, Hover-Gefühl) nur in `docs/manual-tests.md` sammeln.
2. **Sub-Agent-Driven Development:** Sub-Agents sind generell erlaubt, wann immer sie Vorteile bringen (Recherche, parallele Arbeit an getrennten Projekten, Code-Review gegen `CLAUDE.md` und `SPEC.md`). Einschränkungen: nie parallele Zugriffe auf den echten Desktop/Daemon (`Category=Desktop`-Tests, `uix daemon`/`pick`, `Uix.Cli.Tests`) und nie gleichzeitige Edits derselben Datei durch mehrere Sub-Agents. Desktop-/CLI-Tests laufen auch nie, während ein Sub-Agent arbeitet (Last führt sonst zu unnötigen Timeouts): erst testen, dann den Review-Agenten starten bzw. auf ihn warten.
3. **Saubere Slice-Übergabe:** Am Ende jedes Slices den Abschnitt „Übergabe“ in `docs/ARCHITECTURE.md` §9 aktualisieren (Slice in der Tabelle abhaken, Stand plus 2–3 Zeilen zu wichtigen Entscheidungen und offenen Punkten), damit ein frischer Chat direkt weitermachen kann. Danach committen.

## Verifikation
- Overlay-, Picker- und GUI-Verhalten kannst du nicht selbst visuell prüfen. Sichere das Prüfbare über interne Test-Hooks und Desktop-Tests ab (z. B. `HighlightOverlay.GetStateAsync`, UIA-Hit-Tests durch das Overlay) und sammle den rein visuellen Rest in `docs/manual-tests.md` (Arbeitsregel 1).
- Treiberlogik verifizierst du über die `uix`-CLI (ab Phase 1.5 auch über den `uix`-MCP-Server) gegen die TestApps (`tests/TestApps`) – dauerhaft als Test in `tests/Uix.Cli.Tests`.
- `uix pick` wird nicht automatisiert (globale Hooks schlucken den nächsten Klick des Users); Picker-Logik testen `PickerServiceTests`/`DaemonRpcTests` mit Fake-Plattform.
- Desktop-Tests laufen nicht in Hintergrund- oder Headless-Sessions.
- `uix mcp` testen: `tests/Uix.Mcp.Tests` (kein Desktop: in-process und echte `uix.exe mcp --pipe` gegen einen Test-Daemon mit Fake-Plattform, auch `uix_pick`) und `McpDesktopTests` in `tests/Uix.Cli.Tests` (echter Daemon, TestApp). Der Test-Client `tests/Shared/Mcp` prüft stdout Byte für Byte.

## Bekannte Fallstricke
- UWP: Das Top-Level-Fenster gehört `ApplicationFrameHost.exe`, nicht der App.
- Elevated Ziele sind durch UIPI blockiert → Fehler `AccessDenied` mit Hinweis.
- Hängende Ziel-Apps blockieren UIA-Aufrufe an sich selbst → Timeouts und Watchdog im `WorkerDispatcher` ihrer Lane, nicht umgehen. Selektoren ab dem Desktop holen die Top-Level-Fenster per `EnumWindows` (sichtbar, nicht cloaked = UIA-Desktop-Kinder) mit `WM_NULL`-Probe und lesen jedes auf seiner Lane; `tree.children` des Desktops bleibt der exakte UIA-Aufruf und kann bei einer frisch hängenden App bis zum UIA-Timeout dauern.
- `LocatedElement.NativeElement` ist ein `UiaElementHandle` (FlaUI-Element + Lane + HWND), kein `AutomationElement`; Tests casten auf `UiaElementHandle` (`.Element` ist intern).
- UIA2 (`UiaAutomationKind.Uia2`) hat keine Connection-/Transaction-Timeouts; nur der Watchdog begrenzt Aufrufe. Der Treiber nutzt ausschließlich FlaUIs `AutomationBase`, nie `UIA3Automation`-spezifische APIs.
- `uix daemon` endet nach dem Aufräumen per `TerminateProcess` (`ProcessExit.TerminateCurrent`): Ein normaler Exit konnte in der DLL-Detach-Phase dauerhaft CPU verbrennen (Lock eines beendeten UIA-Workers). Hängengebliebene Prozesse haben schon einen Exit-Code; `Get-Process -Id`/`taskkill /PID` finden sie nicht, `Get-Process | Where-Object Path …` bzw. `Process.GetProcesses()` schon.
- `FindResult.Containers` (Verschachtelung der `>>`-Treffer) muss zur Kandidatenliste passen (gleiche Länge, Index des nächsten enthaltenden Kandidaten oder -1); sonst behandelt der Matcher sie als unbekannt.
- RuntimeIds sind nur für die Lebensdauer eines Elements stabil – nie persistieren.
- NDJSON: Nachrichten dürfen keine rohen Zeilenumbrüche enthalten → niemals `WriteIndented = true` auf dem Wire.
- Overlay-Fenster brauchen `WS_DISABLED`: UIA `ElementFromPoint` ignoriert `WS_EX_TRANSPARENT` bei undurchsichtigen Layered Windows und würde sonst das Label treffen (abgesichert durch `OverlayHitTestDesktopTests`).
- UIA-Hit-Test liefert das tiefste Element (z. B. den TextBlock im WPF-Button). Der Treiber normalisiert auf die Control View und zieht text/image ohne AutomationId in klickbaren Controls zum Control hoch (`UiaRoles.IsContentHost`).
- Prozesse aus Git-Bash/Tools starten den Daemon per ShellExecute (keine geerbten Handles) – sonst hängt der Aufrufer, bis der Daemon endet.
- CsWin32 ist `internal`; Testprojekte bekommen kein eigenes CsWin32 (Typkollision über `InternalsVisibleTo`), sondern interne Test-Hooks wie `HighlightOverlay.GetStateAsync`.
- `IsControlElement` „nicht unterstützt“ heißt UIA-Default **true** (z. B. WinForms-Buttons über den MSAA-Proxy) – nie `ValueOrDefault` verwenden, sonst springt die Normalisierung zum Fenster.
- Gecachte Pattern-Properties liefert FlaUI als rohe Zahl (`Toggle.ToggleState` = `0`); der `PropertyCatalog` wandelt sie über die typisierten Pattern-Interfaces in Enums.
- Kinder immer per CacheRequest (`TreeScope.Element|Children` + `TreeFilter` der View) holen, nicht per Walker oder `FindAll`: ein Roundtrip und dieselbe View-Semantik wie der Walker. Die Kosten liegen dann fast ganz beim Provider (WPF, 500 Kinder: ~220 ms).
- Der StreamJsonRpc-*Client* deutet -32003 (`Timeout`) und -32602 (`InvalidParams`) als eigene Fehlerarten (`RemoteSerializationException`, `RemoteMethodNotFoundException`). `UixClient` normalisiert alles zu `UixRpcException.Code` – Clients fangen nur diese. Serverseitig macht `UixServerRpc` aus Parameter-`JsonException`s `InvalidParams`.
- Named Pipes verlieren beim sofortigen Schließen ungelesene Bytes: `ClientSession` wartet vor dem Schließen bis zu 500 ms auf `WaitForPipeDrain`, sonst fehlte gelegentlich das letzte `picker.cancelled` (abgesichert durch `DaemonRpcTests`).
- Desktop-Tests teilen sich den Bildschirm: Klassen mit `[Trait("Category","Desktop")]` gehören in `[Collection(DesktopCollection.Name)]` (seriell), Projekte laufen mit `--max-parallel-test-modules 1`.
- WinForms-`TopMost` aus einem Hintergrundprozess hebt das Fenster nicht über das Vordergrundfenster; die TestApp setzt `WS_EX_TOPMOST` deshalb in `CreateParams`.
- WPF-Fenster haben in der Control View drei Titelleisten-Buttons (`Minimize-Restore`, `Maximize-Restore`, `Close`), und der TextBlock im WPF-Button ist ein Control-Element: `window >> button` trifft 5, `window > button` nur die 2 Inhalts-Buttons.
- Der .NET-10-Regex-Optimierer entschärft manche „katastrophalen“ Muster (z. B. `^(\w+\s?)+$`). Tests für den Regex-Timeout nutzen `(a+)+$` auf `aaa…a!` (WPF-TestApp: `RegexBaitText`).
- Shell- und Python-Heredocs verfälschen Backslashes (`\d`, `\\`): Selektor-Strings in Dateien besser mit dem Edit-Tool ändern.
- Vitest scheitert mit „failed to find the runner“, wenn das Arbeitsverzeichnis einen kleinen Laufwerksbuchstaben hat (`c:\…`, z. B. aus Git-Bash/VS Code): `npm test` läuft deshalb über `scripts/run-vitest.mjs`, nie `npx vitest` direkt.
- `erasableSyntaxOnly` im Web-Projekt (Node führt `scripts/*.ts` direkt aus): keine Parameter-Properties, keine `enum`s, Typ-Importe mit `type`, relative Importe mit `.ts`-Endung.
- Test-Pipes ohne Puffer (`new NamedPipeServerStream(name, …)`): Ein Schreiben wartet, bis die Gegenseite liest – im Test den Lesevorgang vor dem Schreiben starten.
- WPF-Projekte haben `System.IO` nicht in den Implicit Usings (`<Using Include="System.IO" />` im csproj).
- Der Inspector darf keine Projekt-Referenz auf Core/Driver/Platform/Daemon bekommen; `ArchitectureTests` prüft das. Testprojekte dürfen den Daemon hosten (`TestDaemon`).
- Die UIA-Elemente der Inspector-Seite gehören dem WebView2-Browserprozess (`msedgewebview2.exe`, Kind der Shell), nicht `Uix.Inspector.exe`. Die Shell meldet beide als `hostProcessIds`; ein Pick dort gilt als Abbruch (während des Picks schlucken die Hooks jeden Klick, auch auf „Cancel pick“).
- Anker-Pick (S12b): Ein Pick mit Zweck „Anker“ ist nie ein neues Ziel (kein `applyPick`); Abbrüche lassen Editor/Panel identisch. Komponenten-Tests rendern per `renderToStaticMarkup` (deshalb haben `useStoreState`/`useStoreVersion` einen Server-Snapshot); Texte, die Desktop-Tests per exaktem UIA-Namen suchen, als **einen** Textknoten rendern (Template-String), damit ein UIA-Element den ganzen Text trägt
- GUI-Logik gehört in die React-freien Klassen (`src/tree`, `src/properties`, `src/picker`, `src/selector`, `src/inspector`) und wird gegen `src/testing/fakeDaemon.ts` getestet; GUI-Desktop-Tests bedienen nur das Inspector-Fenster per UIA (`Invoke`) und spielen den Picker über die Fake-Plattform des `TestDaemon`.
- TS verengt `this.state.status` auch über ein `await` hinweg: nach einem `await` den Zustand über `getState()` neu lesen.
- CodeMirror (style-mod) schreibt Styles in ein `document` als `<style>`-Element, das die Build-CSP (`style-src 'self'`) blockiert; der Editor hängt deshalb in einem Shadow Root (adoptierte Stylesheets), sein Aussehen steht in `selectorTheme`, nicht in `index.css`.
- Desktop-Tests lesen den Editor-Text über die AutomationId `selector-editor` (Value-/Text-Pattern), nicht per Namenssuche: CodeMirror zerlegt den Text in Token-Spans. Ein UIA-`SetValue` wirkt im Shadow Root nur nach `Focus()`.
- Selektor-Text erzeugt das Frontend nie selbst: Panel-Änderungen gehen über `selector.build`; der Fake-Daemon (`src/testing/fakeSelectors.ts`) imitiert parse/validate/generate/model/build nur für Tests.
- UWP-Rechner, der im Hintergrund gestartet wurde, zeigt per UIA keinen Inhalt (CoreWindow ohne Kinder), bis er einmal im Vordergrund war. Der UWP-Desktop-Test überspringt sich dann.
- MCP-SDK: Bei stdin-EOF bricht es laufende Tool-Handler nicht ab und wartet auf sie. `McpHost` erkennt EOF selbst (`EofSignalingStream`) und bricht `RunAsync` per Token ab; Claude Code killt den Prozessbaum 300 ms nach dem Schließen von stdin.
- In `uix mcp` gehört stdout allein dem Transport: nie `Console.Write*` in `Uix.Mcp`/dem `mcp`-Kommando, Logs nur über `McpLog` (stderr). Ein neuer Daemon vergibt wieder `e:1`, deshalb meldet `uix mcp` einen Verbindungsverlust genau einmal als Fehler, bevor es neu verbindet.
- MCP-Tool-Schemas nie von Hand schreiben: `UixToolset` nimmt `ProtocolSchema.BuildInputSchema` des Params-DTOs und legt nur Dokumentation darüber (`McpToolSchemaTests` prüft das). Neue Tool-Argumente brauchen eine `ToolArgument`-Beschreibung, sonst scheitert der Start.
- StreamJsonRpc-Client: Ein abgebrochener Request schickt `$/cancelRequest`, wartet aber weiter auf die Antwort. Wer ein hartes Zeitlimit braucht (z. B. `uix mcp` gegen einen Daemon, der nie antwortet), wartet per `WaitAsync(token)`.
- `UixWire.CreateHandler` nutzt `PipeWriter.Create(stream)` statt der Stream-Überladung des `NewLineDelimitedMessageHandler`: Diese kopiert im Hintergrund, ein abgeschlossener Send stand dann noch nicht in der OS-Pipe, und der Drain vor dem Schließen ließ das letzte `picker.cancelled` verloren gehen.
- Screenshots (S10): Overlay-Fenster tragen `WDA_EXCLUDEFROMCAPTURE` (nicht im Bild, auch nicht im Snipping Tool). Hardware-gerenderter WPF-Inhalt war in automatisierten Sitzungen weiß (auch per `PrintWindow`) – Pixel-Tests starten die WPF-TestApp mit `--software-rendering` und warten per `Swatch.WaitUntilPaintedAsync` auf den ersten Frame. Verkleinert wird per eigenem Box-Filter (`ImageScaler`), nicht per `StretchBlt`/`HALFTONE` (verschob Farben). `Uix.Platform.Windows` baut immer mit `Optimize=true` (PNG-Encoder-Schleifen hätten im Debug-Build das Full-HD-Budget gerissen)
- Fuzzy `~=` (S11): `Uix.Core` baut wie `Uix.Platform.Windows` immer mit `Optimize=true` (das OSA-Band brauchte im Debug-Build ~60 der 100 ms des NFR). Der Schwellwert `k = ⌊(1 − t) · max⌋` wird dezimal gerechnet – in `double` ist `(1 − 0.8) · 10` = 1.999…, ein Score von genau 0.8 würde sonst verfehlt. Der Schwellwert steht nur bei `~=`; `selector.build` ignoriert ihn bei anderen Operatoren
- Räumliche Anker (S12a): Segmente mit Ankern werden pro Kontext ausgewertet und nach Abstand sortiert (nicht in Dokumentreihenfolge). `labeledby` kostet einen Roundtrip pro Element mit Label und wird nur gelesen, wenn ein Segment danach filtert, der Generator es anfordert (`IDriver.FindAsync(…, keys, …)`) oder für Element-Pfade der Selektor-Engine – nie für Top-Level-Fenster. WPF kopiert den Label-Text sonst in `Name`; die TestApp nutzt dafür `LabeledOnlyTextBox`
- **Gesperrte Windows-Sitzung:** Hit-Tests treffen dann `LockScreenBackstopFrame` (explorer.exe), Screenshots zeigen den Sperrbildschirm – Picker-, Overlay-, Pixel- und `ElementFromPoint`-Desktop-Tests scheitern. Prüfen: `tasklist | grep LogonUI` bzw. `uix at <x> <y>`. UIA-Baum-, Selektor- und Generator-Tests laufen weiter
- Das Edit-/Write-Tool wandelt \uXXXX im Text in das Zeichen um: in C# unsichtbare/kombinierende Zeichen als `(char)0x0300` schreiben oder den Backslash per Skript (`chr(92)`) erzeugen
- In `tests/Uix.Cli.Tests` heißt der Prozess-Helfer `CliDesktopTests.Uix(...)`; im Namespace `Uix.Cli.Tests` kollidiert ein bloßes `Uix(` mit dem Namespace – lokal `Run(...)` definieren
- Läuft ein Daemon aus `artifacts/mcp` (von `uix mcp` gestartet), sprechen auch `artifacts/bin`-Clients mit ihm; Tests stoppen ihn deshalb zuerst (`CliDesktopTests.StopDaemon`).
