# Architektur – Uix
Status: v2.5 · 2026-12-09 · Phase 1–6 automatisiert umgesetzt, S31 (Release `1.0.0-rc.1`) abgeschlossen; offen ist der manuelle
Gesamt-Endtest gegen das Release-Paket · ergänzt `SPEC.md` v1.0 (die konsolidierte Spezifikation; die Teil-Spezifikationen liegen in `docs/archive/`)
(das *Was*) um das *Wie*

## 1. Überblick

```
 Inspector (WPF-Shell + WebView2/TS)    uix CLI    uix mcp (ab S9)        Python-Skripte
            │ postMessage-Bridge          │              │ stdio ↔ KI-Agent      │
            └──────────── JSON-RPC 2.0 als NDJSON über Named Pipe ────────────────┘
                                          │
                  ┌───────────────────────▼────────────────────────┐
                  │  uix daemon  (1 Instanz pro Benutzer-Sitzung)  │
                  │  RPC-Host (StreamJsonRpc, NDJSON)              │
                  │  Handle-Registry (elementId → Knoten)          │
                  │  Selector-Engine: Parser · Matcher · Generator │ ← Uix.Core (treiberneutral)
                  │  Driver-Router (ab S14): Claims, Stitching     │
                  │   uia → FlaUI UIA3/UIA2 (Host)                 │ ← UIA-Worker-Pool (pro Prozess)
                  │   cdp · msaa · java (Fremdtreiber, ab S15–S17) │ ← eigene Thread-Modelle (§6.4)
                  │   ocr (Opt-in, ab S25)                         │ ← OCR-Worker (§6.4)
                  │   web (Extension, ab S28) · sap (ab S30)       │ ← Web-Bridge §6.8, SAP-STA-Lane (§6.4)
                  │  Tree-Events (ab S24) · Recorder (ab S27)      │ ← Event-Pipeline §6.6, Recorder §6.7
                  │  Platform: Overlay · LL-Hooks · DPI            │ ← Win32-UI-Thread
                  └────────────────────────────────────────────────┘
```

**Grundprinzip:** Der Daemon besitzt allein die Engine, das Overlay und den Picker. Alle Frontends sind
gleichberechtigte Protokoll-Clients – auch die eigene GUI und der MCP-Server. So wird das Protokoll vom ersten Tag an
tatsächlich benutzt.

## 2. Projektstruktur

```
Uix.slnx
Directory.Build.props        Nullable, TreatWarningsAsErrors, LangVersion, gemeinsame Metadaten
Directory.Packages.props     zentrale Paketversionen
src/
  Uix.Core/              net10.0          Selector-AST, Parser, Formatter, Matcher, Generator, SelectorModel, INode/IDriver
                                          – KEIN Windows/FlaUI/COM
  Uix.Driver.Uia/        net10.0-windows  FlaUI-Adapter (UIA3; UIA2 über denselben Adapter), UIA-Vokabular, WorkerPool
  Uix.Platform.Windows/  net10.0-windows  Overlay-Fenster, Low-Level-Hooks, DPI, P/Invoke via CsWin32; ab S10 Bildschirm-Aufnahme
                                          (`Capture/`) sowie PNG-Encoder und Box-Filter (`Imaging/`, plattformneutraler Code)
  Uix.Protocol/          net10.0          DTOs, Methodennamen, Fehlercodes, UixJson.Options = Single Source of Truth
  Uix.Daemon/            net10.0-windows  Pipe-Server, Dispatch, Thread-Modell, Handle-Registry, Discovery
  Uix.Client/            net10.0          .NET-Client: Discovery, Autostart, NDJSON-Verbindung (für CLI, Inspector-Shell, MCP)
  Uix.Mcp/               net10.0          MCP-Server (S9, §11): McpHost, Tools, DaemonGateway; nur Uix.Client + Uix.Protocol + MCP-SDK
  Uix.Cli/               net10.0-windows  uix.exe: `daemon`, `pick`, `tree`, `validate`, `highlight`, `screenshot`, `mcp`
  Uix.Inspector/         net10.0-windows  WPF-Shell mit WebView2, dumme Bridge Pipe ↔ postMessage, optional Dev-WebSocket (§10)
  inspector-web/         Vite + React + TypeScript (ab S6/S7: CodeMirror 6, TanStack Virtual)
protocol/schema/         exportiertes JSON Schema (protocol.schema.json) + Methodenliste (methods.json), eingecheckt
python/                  Python-Client `uix-client` (Import `uix`, ab S13, §13): src/uix/ (Transport, Client, generierte Typen), tests/
tools/
  SchemaExport/          DTOs → JSON Schema (System.Text.Json JsonSchemaExporter) → TS-Typen (json-schema-to-typescript)
                         und ab S13 Python-Typen (`PythonClientGenerator`, C#)
  smoke.py               ~20 Zeilen Python ohne Abhängigkeiten
tests/
  Uix.Core.Tests/        xUnit gegen FakeTree, deterministisch, läuft überall
  Uix.Protocol.Tests/    Snapshot-Tests der JSON-Shapes und des Schemas (Verträge)
  Uix.Driver.Uia.Tests/  [Category=Desktop] Integrationstests gegen die TestApps
  TestApps/              Uix.TestApp.Wpf, Uix.TestApp.WinForms (bekannte AutomationIds, dynamische Fälle)
```

**Stand S8:** Angelegt sind `Core`, `Protocol`, `Platform.Windows`, `Driver.Uia`, `Daemon`, `Client`, `Cli`, `Inspector`,
`inspector-web`, `tools/SchemaExport`, `tools/smoke.py`, die TestApps `Uix.TestApp.Wpf` und `Uix.TestApp.WinForms` und die Testprojekte
`Uix.Core.Tests`, `Uix.Protocol.Tests`, `Uix.Platform.Windows.Tests`, `Uix.Driver.Uia.Tests`, `Uix.Daemon.Tests`, `Uix.Cli.Tests` (echte
`uix.exe` und `smoke.py` gegen den echten Daemon) und `Uix.Inspector.Tests` (Bridge, Dev-Bridge, TS-Interop, echte `Uix.Inspector.exe`).
Gemeinsame Helfer liegen in `tests/Shared`; `tests/Shared/Core/FakeTree.cs` ist plattformneutral und wird auch von `Uix.Core.Tests`
genutzt, `tests/Uix.Daemon.Tests/Fakes/Fakes.cs` auch von `Uix.Inspector.Tests` und `Uix.Mcp.Tests`.
**Ab S9:** `Uix.Mcp` (MCP-Server, §11) und `Uix.Mcp.Tests` (in-process und echte `uix.exe mcp` über stdio gegen einen Test-Daemon mit
Fake-Plattform, keine Desktop-Tests); die Desktop-E2E-Tests von `uix mcp` liegen in `Uix.Cli.Tests` (`McpDesktopTests`). Der
MCP-Test-Client (`tests/Shared/Mcp`) prüft stdout Byte für Byte.
**Ab S13:** `python/` (Paket `uix-client`, §13) und `Uix.Python.Tests` (startet die `unittest`-Suiten aus `python/tests` gegen einen
`TestDaemon` mit Fake-Plattform bzw. einen stummen Pipe-Server, das pytest-Plugin und eine venv-Installation; kein Desktop); der
Desktop-E2E-Test liegt in `Uix.Cli.Tests` (`PythonClientDesktopTests`), `tests/Shared/Python/PythonRunner.cs` findet Python ≥ 3.11.

**Ab S14 (Phase 3, `docs/archive/SPEC-PHASE3.md`):** `Uix.Daemon/Routing` (Driver-Router, plattformneutral, §6.3); Testtreiber
`FakeForeignDriver` in `tests/Shared` (nur im In-Process-`TestDaemon`, nie in `uix.exe`). **Ab S15:** `Uix.Driver.Cdp` (net10.0-windows,
nur `Core` + `Platform.Windows`, keine NuGet-Abhängigkeit; §14.4), im Daemon `Windows/CdpInspectionDriver`; Win32-Helfer
`Platform.Windows/ChromiumWindows` (Render-Widgets) und `TcpListeners` (`GetExtendedTcpTable`); Web-TestApp `tests/TestApps/Web` (HTML) mit
`WebTestServer` und `EdgeSession` in `tests/Shared/Web`; Testprojekt `Uix.Driver.Cdp.Tests` (Unit, Protokoll gegen einen Fake-Browser,
Desktop gegen ein privates Edge). **Ab S16:** `WorkerPool`/`WorkerDispatcher` liegen generisch in `Uix.Platform.Windows/Threading`
(MTA für UIA, STA mit Message-Pump für MSAA); `Uix.Driver.Msaa` (net10.0-windows, nur `Core` + `Platform.Windows`, oleacc über
CsWin32, IA2-Interfaces als `[GeneratedComInterface]` in `Interop/Ia2Interfaces.cs`; §14.5), im Daemon `Windows/MsaaInspectionDriver`;
TestApp `Uix.TestApp.Msaa` (rohes Win32-Fenster mit eigenem `IAccessible`/IA2 per `[GeneratedComClass]`, verlinkt dieselbe
`Ia2Interfaces.cs`); Testprojekt `Uix.Driver.Msaa.Tests` (Unit/Vertrag, Desktop gegen die TestApp, Router per RPC). **Geplant:**
`Uix.Driver.Java` (S17) mit Testprojekt und `tests/TestApps/Swing` (Java-Quellen, zur Testzeit mit `javac` gebaut). Fremdtreiber hängen an `Core` und `Platform.Windows`, der Daemon referenziert sie und adaptiert sie über
`IInspectionDriver` (§6.3).

**Ab S19 (Phase 4, `docs/archive/SPEC-PHASE4.md`, §15):** `Uix.Core/Actions` (Wait-Engine `ActionWaiter`, Prüfregeln, `KeyChordParser`,
`IActionableDriver`, Uhr-Abstraktion; plattformneutral), `Uix.Daemon/Actions` (`ActionService`, `ActionGuard`, `ActionPolicy`,
`ProtectedProcesses`, `ActionAudit`, ab S20 `HardwareExecutor`), ab S20 `Uix.Platform.Windows/Input` (`InputInjector` über
`SendInput`, `InputBatches`, `KeyboardMap`, `ForegroundControl`, `UserInputWatch`), `Uix.Platform.Windows/Threading/ActionWorkers`,
`Uix.Daemon/Windows` (`WindowsActionExecutors`, `WindowsHardwarePlatform`, `WindowsActionFlash`) und Aktions-Ausführer pro Treiber
(`UiaActionExecutor`, `Uix.Driver.Msaa/Actions` für D2 und ab S21b MSAA-Aktionen, `Uix.Driver.Cdp/Actions` ab S21a,
`Uix.Driver.Java/Actions` ab S21b). Testtreiber `FakeActionDriver` in
`tests/Shared/Core` (veränderlicher Zustand, manuelle Uhr); ab S20 ein aufzeichnender `IHardwarePlatform`-Fake in
`HardwareExecutorTests` (Batches, gedrückte Tasten, Cursor, Vordergrund, Textfeld).

**Ab S24 (Phase 5, `docs/archive/SPEC-PHASE5.md`, §16):** `Uix.Daemon/Events` (Watch-Sets, Debouncer, Diff, Storm-Schutz; plattformneutral)
mit UIA-Event-Handlern im UIA-Treiber (`UiaDriver.Watch.cs`, Registrierung auf der Lane; im Daemon `IInspectionDriver.WatchAsync` →
`IWatchSubscription`). **Ab S25:** `Uix.Driver.Ocr` (net10.0-windows,
nur `Core` + `Platform.Windows`, schmale WinRT-ABI-Interop als `[GeneratedComInterface]` in `Interop/`, `IOcrEngine` mit
`FakeOcrEngine` für Tests), im Daemon `Windows/OcrInspectionDriver`; Canvas-Fläche in der WinForms-TestApp. **Ab S26:**
`Uix.Core/Snapshots` (Element-Modell, Verdichtung, Textformat; treiberneutral), `Uix.Daemon/Snapshots` (`SnapshotService`, Budget,
Wurzelauflösung) mit der Erfassung im Router (`RoutedElementService.Snapshot.cs`) und in den Treibern (`UiaDriver.Snapshot.cs`,
`CdpDriver.Snapshot.cs`, sonst `IInspectionDriver.GetSubtreeAsync`), Set-of-Mark-Rendering mit eigener Bitmap-Ziffernschrift in
`Uix.Platform.Windows/Imaging` (`DigitFont`, `SetOfMarkRenderer`), Legende in `Uix.Client/ScreenshotLegend`. **Ab S27:** `Uix.Daemon/Recorder` (Sitzung, Bündelung, Zielauflösung), Recorder-Hooks in
`Uix.Platform.Windows/Input`, zustandsloser Code-Export in `Uix.Core/Codegen`.

**Ab S28 (Phase 6, `docs/archive/SPEC-PHASE6.md`, §17):** `Uix.NativeHost` (net10.0-windows, nur `Protocol`: Native-Messaging-Framing ↔
Web-Bridge-Pipe), `Uix.Protocol/Bridge` (interne Bridge-DTOs, `bridgeVersion`), `Uix.Driver.Web` (net10.0-windows, `Core`,
`Protocol`, `Platform.Windows`, `Driver.Cdp`; DOM-Modell, Vokabular und Geometrie wie CDP, dazu die Web-Bridge `WebBridgeServer` mit
Pipe `….web` und Sitzungen), im Daemon `Windows/WebInspectionDriver` und der Start der Bridge (`DaemonHost`), Verwaltung `uix ext` in `Uix.Cli` (Registry über ein übergebenes Wurzelhandle), Extension
`src/browser-extension` (Vite + TypeScript, MV3). **Ab S30:** `Uix.Driver.Sap` (`ISapGuiApi`, rohes `IDispatch`, STA-Lane) und die
Test-COM-App `Uix.TestApp.SapFake`.

**Abhängigkeitsrichtung:** `Core` ← `Driver.Uia` ← `Daemon`; `Driver.Uia` → `Platform.Windows` (Prozessnamen, Geometrie) und
`Daemon` → `Platform.Windows` (Overlay, Hooks); `Protocol` wird von `Daemon` und `Client` genutzt.
`Cli` hostet `Daemon` (Subcommand `daemon`) und nutzt `Client` für alle anderen Befehle. `Inspector` und `Mcp` hängen nur an
`Client`/`Protocol`.

## 3. Schlüsselentscheidungen

| Thema | Entscheidung | Begründung |
|---|---|---|
| Runtime | .NET 10 LTS | 8 und 9 sind jetzt bzw. in Kürze ohne Support |
| GUI | WebView2 + React/TypeScript + CodeMirror 6 | Erzwingt die Protokoll-Grenze. Eigene Editor-Sprache mit Diagnosen und Autocomplete, virtualisierte Bäume, wiederverwendbarer TS-Client |
| Transport | Named Pipe, ACL nur aktueller User | Kein offener TCP-Port |
| Framing | **NDJSON** via StreamJsonRpc `NewLineDelimitedMessageHandler` | Identisch zu MCP-stdio, in Python trivial (`readline()`) |
| Serializer | StreamJsonRpc `SystemTextJsonFormatter` mit `UixJson.Options` | Gleiche Optionen für Wire **und** Schema-Export → Schema == Wire |
| Bridge zu WebView | Die Shell reicht NDJSON-Zeilen **roh** durch (§10) | Das JS spricht selbst JSON-RPC, die Shell enthält keine Logik. Für die Entwicklung gibt es optional `--dev-ws` (WebSocket nur auf `127.0.0.1`, Token, Origin- und Host-Prüfung) für Vite-HMR im Browser. |
| Frontend-Hosting | `SetVirtualHostNameToFolderMapping` auf `https://inspector.uix.example` (reservierte TLD), CSP per `<meta>` nur im Build | ES-Module und CSP verhalten sich wie auf einem echten https-Origin; `file://` würde beides brechen |
| Selektoren | Eigene CSS-artige Sprache, offene Bezeichner, reserviertes `tech::` (`SPEC.md` §5) | LLMs kennen CSS. Clean-Room. Vorwärtskompatibel zu Multi-Tech |
| Element-Referenzen | Opake `elementId` (`"e:42"`), serverseitige Registry (LRU, RuntimeId) | COM-Objekte überqueren nie eine Grenze. Veraltete Elemente liefern einen sauberen Fehler |
| Overlay | Eigene Win32-Layered-Windows: Rahmen per Color-Key (Innenfläche transparent), Label mit Alpha; `WS_POPUP \| WS_DISABLED` + `WS_EX_LAYERED \| TRANSPARENT \| NOACTIVATE \| TOPMOST \| TOOLWINDOW`; Pool für Mehrfach-Highlight ab S3 | Kein WPF im Daemon, pixelgenau, klickdurchlässig. `WS_DISABLED` ist nötig, weil UIA-Hit-Testing `WS_EX_TRANSPARENT` bei undurchsichtigen Layered Windows ignoriert |
| P/Invoke | CsWin32-Generator | Typsicher, kein handgeschriebenes `DllImport` |
| Protokoll-Typen | C#-DTOs → JSON Schema → TS; flache DTOs | Schema dient zugleich als MCP-`inputSchema` |
| MCP | Offizielles C#-SDK, nur `ModelContextProtocol.Core` (Low-Level-Handler, kein Hosting), Proxy-Prozess zum Daemon | Ein einziger Engine-Besitzer; der Picker funktioniert auch aus dem Agenten heraus; Tool-Schemas direkt aus dem Protokoll-Export |
| Multi-Tech (ab S14) | Ein Router im Daemon über alle Treiber; UIA ist Host, Fremdtreiber docken per HWND an (Claims `primary`/`supplement`); Tech-Wechsel in `Uix.Core` über `IDriver.AttachAsync` | Selektoren ohne `tech::` bleiben exakt UIA (keine Regression); Fremdinhalt nur dort, wo er Mehrwert hat (Java) oder ausdrücklich gewünscht ist |
| CDP (ab S15) | Eigener schlanker Client: `ClientWebSocket` + `System.Text.Json`, Allowlist nur lesender Methoden | Keine neue Abhängigkeit (kein Playwright/Selenium), Nur-Lese-Garantie prüfbar |
| MSAA/IA2 (ab S16) | oleacc über CsWin32; IA2-Interfaces als `[GeneratedComInterface]` aus der öffentlichen IA2-IDL (BSD-3-Clause); Proxy `ia2comproxy.dll` gehört zu Windows | Keine fremden Binaries; COM-Source-Generator ist Teil von .NET |
| Aktionen (ab S19) | Default-Deny: nur mit `uix daemon --allow-actions` und Prozess-Allowlist; Policy fest für die Lebensdauer des Daemons, Clients verengen nur (`processScope`); `ActionGuard` vor jeder Ausführung | Autostart und Standard-Daemon bleiben vollständig read-only; kein RPC kann Rechte erweitern |
| Moduswahl (ab S19) | `auto` entscheidet **vor** dem Dispatch (semantisch, sonst Hardware); höchstens eine Ausführung, kein Retry | Ein zweiter Versuch könnte doppelt auslösen (z. B. zweimal „Senden“) |
| Hardware-Input (ab S20) | `SendInput` auf eigenem Thread, daemonweit serialisiert, ein Batch pro Klick, Abbruch bei physischer Eingabe | Eine Maus, eine Tastatur; Nutzer behält die Kontrolle |
| CDP-Aktionen (ab S21) | Zweite Allowlist-Stufe nur mit Freigabe des Guards; `Runtime.callFunctionOn` nur mit festem Funktionskatalog | Read-only-Garantie bleibt prüfbar, keine freie JS-Ausführung |
| Tree-Events (ab S24) | Events nur als Auslöser, Diff entscheidet; Watch-Set pro Verbindung, Debounce pro Fenster, Storm-Modus mit Polling; Fremdtreiber und UIA2 per Polling | Keine Leer-Events, begrenzte Last, ein Mechanismus für alle Treiber |
| OCR (ab S25) | `Windows.Media.Ocr` über eigene schmale WinRT-ABI-Interop (`[GeneratedComInterface]`, `RoGetActivationFactory`, `HSTRING` per CsWin32) statt Windows-SDK-TFM | Kein TFM-Wechsel in 11 Projekten, keine +25 MB Projektion, keine Windows-SDK-Lizenz; dokumentierte Ausnahme wie IA2 |
| KI-Vision (ab S26) | Snapshot-IDs = `e:N` der Registry, nur für interaktive Knoten; Set-of-Mark-Beschriftung = Zahl aus `e:N`, eigene Ziffernschrift nach dem Verkleinern | Ein Nummernraum (keine Verwechslung „Marke 12“ vs. `e:12`), direkt in `action.*` nutzbar, keine Abhängigkeit |
| Recorder (ab S27) | Aufnahme + Code-Export ohne Ablaufformat; Text aus dem Feldwert beim Fokuswechsel statt aus Tastenanschlägen; Ausschluss über `PickerBusy` | Kein Keylogger, korrekt bei IME/Einfügen, Passwörter nie im Puffer |
| Java Access Bridge (ab S17) | `WindowsAccessBridge-64.dll` zur Laufzeit per `NativeLibrary` + Funktionszeiger (dokumentierte Ausnahme von „nur CsWin32“), eigener Message-Loop-Thread hinter `IJabApi` | Nicht in den Win32-Metadaten; DLL wird nicht ausgeliefert; Auslagerung in einen Helper-Prozess bleibt ohne Umbau möglich |

## 4. Selector-Engine (`Uix.Core`)

### 4.1 AST mit offenen Bezeichnern
```csharp
sealed record SelectorAst(IReadOnlyList<Step> Steps);               // LeadingDescendant = Steps[0].Combinator == Descendant
sealed record Step(Combinator Combinator, Segment Segment);          // Combinator: Child | Descendant
sealed record Segment(string? Tech, string Role, IReadOnlyList<Filter> Filters, int? Nth, TextSpan Span, TextSpan RoleSpan, TextSpan? TechSpan,
                      IReadOnlyList<SpatialPseudo>? Spatial = null);   // ab S12a: Anker-Pseudos vor :nth (Segment.Anchors = Spatial ?? [])
sealed record SpatialPseudo(SpatialRelation Relation, SelectorAst? Anchor, int? MaxDistance, TextSpan Span, TextSpan AnchorSpan, string? AnchorText = null);
// Anchor = relativer Selektor (Steps[0].Combinator: Child für '>', sonst Descendant); AnchorText nur für nicht parsebare Modell-Anker
sealed record Filter(string Key, FilterOp Op, string Value, bool CaseInsensitive, TextSpan Span, TextSpan KeySpan, TextSpan ValueSpan,
                     double? Threshold = null, TextSpan OpSpan = default);   // ab S11: Schwellwert von ~= (null = 0.8), Operator-Position
```
- `Tech`, `Role` und `Key` sind Strings. `Tech == null` heißt „erben“ (beim ersten Segment der Default-Tech der `DriverRegistry`, `uia`).
  `Role == "*"` steht für jede Rolle.
- `FilterOp` und `Combinator` sind Teil der *Sprache* und deshalb als Enum erlaubt; Rollen und Keys sind *Treiber-Vokabular*.
- Jeder Knoten trägt `TextSpan`s (UTF-16, Ende exklusiv) für Diagnosen und Editor-Highlighting.
- Bausteine: `SelectorParser` (handgeschriebener Recursive Descent, stoppt beim ersten Fehler), `SelectorChecker` (Tech, Vokabular,
  Regex), `SelectorFormatter` (einziger Text-Erzeuger), `SelectorEngine.Analyze` (Parse + Check + kanonischer Text, für `selector.parse`)
  und `SelectorMatcher`.

### 4.2 Treiber-Abstraktion
```csharp
interface IDriver
{
    string Tech { get; }                                   // "uia"
    DriverVocabulary Vocabulary { get; }                   // bekannte Rollen/Keys, kanonische Key-Reihenfolge, Case-Sensitivität
    IEnumerable<SelectorDiagnostic> Check(Segment segment);// semantische Prüfung (rein, kein UI-Aufruf)
    ValueTask<INode> GetRootAsync(CancellationToken ct);   // UIA: Desktop
    ValueTask<IReadOnlyList<INode>> FindAsync(INode context, Segment segment, Combinator c, CancellationToken ct);
}
interface INode
{
    string Tech { get; }
    string Role { get; }                                   // kanonisch
    string Identity { get; }                               // Dedup-Schlüssel (UIA: RuntimeId)
    string? GetAttribute(string key);                      // Snapshot, ruft nie die Ziel-App auf
    NodeBounds? Bounds { get; }                            // ab S12a: Snapshot-Rechteck (Core-Typ, physische Pixel)
    bool IsOffscreen { get; }
}
// ab S12a: IDriver.FindAsync(context, segment, combinator, keys, ct) – liefert zusätzlich bedarfsweise gelesene Keys (UIA: labeledby)
```
- `Uix.Core` sieht Elemente nur über diese Schnittstellen. Der Matcher ruft pro Kontext-Element und Segment einmal `FindAsync` des
  aktiven Treibers auf.
- `FindAsync` liefert Kandidaten in Dokumentreihenfolge und darf eine **Obermenge** liefern (natives Vorfiltern). Der Matcher prüft danach
  Rolle, *alle* Filter und `:nth` selbst, die Semantik liegt also an einer Stelle und ist gegen `FakeTree` getestet (`FakeDriver` filtert
  gar nicht vor).
- **Regex:** `Regex` mit `CultureInvariant` und Match-Timeout (`MatchOptions.RegexTimeout`, 200 ms). Nach dem ersten Timeout gilt der
  Filter für den Rest der Auswertung als „kein Treffer“, so sind die Kosten pro Regex-Filter begrenzt.
- **Fuzzy `~=` (ab S11, `SPEC.md` §5.7):** `FuzzySimilarity` – `Normalize` (NFC nur, wenn ein Zeichen ≥ U+0300 vorkommt; darunter ist
  Text immer NFC; Leerraum trimmen/zusammenfassen; ` i` = `Rune.ToLowerInvariant`) liefert Codepoint-Arrays, `IsMatch` rechnet
  `k = ⌊(1 − t) · max⌋` dezimal, verwirft per Längen- und Häufigkeits-Untergrenze (64 Buckets) und rechnet sonst die OSA-Distanz im
  Band `|i − j| ≤ k` mit Zeilen-Abbruch (drei rotierende Zeilen in einem Thread-Puffer, über `int[]` statt Spans, damit auch der
  Debug-Build schnell bleibt). `CompiledFilter` normalisiert den Filterwert einmal. `~=` wird nie delegiert (der UIA-Treiber
  delegiert nur case-sensitives `=`). Der Checker meldet `FuzzyLooksLikeRegex` am Operator. `Uix.Core` baut mit `Optimize=true`
  (wie `Uix.Platform.Windows`), die heißen Methoden tragen `AggressiveOptimization`: Debug ohne Optimierung brauchte ~60 ms der
  100 ms für 10 000 Vergleiche, optimiert ~30 ms ab dem ersten Aufruf.
- **UIA-Treiber (`UiaSelectorDriver`, `UiaNode`):** `>` nutzt die gecachten Control-View-Kinder (wie `tree.children`, ohne
  Integritätsprüfung). `>>` ist ein CacheRequest über `Element | Descendants` mit der Suchbedingung als `TreeFilter`
  (`IsControlElement` + ControlType der Rolle + case-sensitive `=`-Filter auf `aid/name/class/fw`) und den Summary-Properties: ein
  Roundtrip wie `FindAll`, aber als gefilterter Baum, dessen Pre-Order die Dokumentreihenfolge ist und der die Verschachtelung der
  Treffer liefert (`FindResult.Containers`, ab S8). Ein Desktop-Test sichert ab, dass das exakt der Walker-Reihenfolge der Control View
  entspricht. `process` wird nie delegiert (Name aus der ProcessId). Veraltete oder UIPI-geschützte Kontexte liefern keine Kandidaten.
- **Verschachtelte Kontexte (ab S8, `SPEC.md` §5.5):** Der Matcher führt zu den Treffern jedes Segments mit, welcher Treffer welchen enthält
  (aus `FindResult.Containers`, solange bekannt). `>>` ohne `:nth` durchsucht nur äußere Kontexte. Bei `>` holt er für innere Kontexte
  einmal den Pfad (`GetPathAsync`, erst wenn ihr äußerer Kontext an der Reihe ist, also nicht nach einem frühen Abbruch), findet das Kind
  des äußeren Kontexts, das sie enthält („Anker“), und sortiert ihre Kinder direkt nach diesem Anker ein. Ist der Pfad nicht lesbar
  (Element weg, App hängt), stehen ihre Kinder nach denen des äußeren Kontexts. Fehlt die Angabe (Treiber ohne `Containers`, Treffer über zwei Kontexte erreicht), gilt das bisherige
  „pro Kontext nacheinander“. Getestet gegen `FakeTree` (`FakeDriver.ReportNesting`).
- **Desktop ohne Blockade (ab S8):** Die Top-Level-Fenster für Selektoren ab dem Desktop (`window…` und `>> …`) kommen nicht aus einem
  UIA-Aufruf auf den Desktop (der jede App abfragt und an einer hängenden bis zum Transaktions-Timeout hängt), sondern aus
  `EnumWindows` (sichtbar, nicht „cloaked“ – gemessen identisch mit den UIA-Desktop-Kindern, auch in der Z-Reihenfolge). Jedes Fenster
  bekommt eine `WM_NULL`-Probe (`SendMessageTimeout`, `SMTO_ABORTIFHUNG`, 250 ms) und wird dann auf der Lane seines Prozesses per
  `ElementFromHandle` gelesen bzw. durchsucht – parallel, höchstens 8 gleichzeitig, Ergebnis in Fensterreihenfolge. Ein Fenster, das
  nicht antwortet, oder dessen Lane einen hängenden Worker hat bzw. seit > 3 s rechnet, wird sofort übersprungen und in
  `FindResult.Skipped` gemeldet; der Matcher macht daraus eine Warnung `PartialResult` statt eines `Timeout` für den ganzen Selektor.
  `tree.children` des Desktops bleibt der exakte UIA-Aufruf (alle Views); er kann bei einer frisch hängenden App bis zum
  UIA-Timeout (5 s) dauern.
- **Räumliche Anker (ab S12a, `SPEC.md` §5.8):** `SpatialGeometry` (Relationen mit 2 px Toleranz, Abstand, Container-Ausschluss,
  `HasUsableBounds`). Ein Segment mit Ankern läuft über `StepRun.AnchoredAsync`: jeder Kontext einzeln (keine Zusammenlegung
  verschachtelter Kontexte, Verschachtelung danach unbekannt), pro Kontext und Pseudo ein Lauf des kompilierten Anker-Selektors
  (`CompiledStep.Anchors`, dieselbe Auswertung `RunAsync` mit dem Kontext als Start), Kandidaten mit Rolle/Filtern, dann UND über die
  Pseudos, Sortierung nach dem Abstand zum ersten Pseudo (Dokumentreihenfolge bei Gleichstand), danach `:nth`. `MatchResult.AnchorCounts`
  liefert pro Segment und Pseudo die gefundenen Anker (Summe der Kontexte) für `SegmentResult.anchors`. Warnungen `AmbiguousAnchor`
  (Anker-Text), `AnchorNotFound` (Anker-Text), `MissingBounds` (Segment). Der UIA-Treiber liefert `Bounds`/`IsOffscreen` aus dem
  vorhandenen Summary-CacheRequest – kein Extra-Roundtrip.
- **`labeledby` (ab S12a, UIA):** `UiaVocabulary.LabeledBy`; der `LabeledBy`-Verweis steht nur in CacheRequests mit Labels
  (`UiaSearchCriteria.WithLabels`, `ChildrenCache(view, withLabels)`, `ElementCacheWithLabels` für Element-Pfade der Selektor-Engine), der
  Label-Name wird live gelesen (`UiaDriver.ReadLabel`, ein Roundtrip pro Element mit Label). Angefordert wird er, wenn ein Segment
  `labeledby` filtert oder der Generator ihn über `keys` verlangt; sonst bleibt `UiaElementInfo.LabeledBy` `null`.
- **Tech-Wechsel (ab S14, `SPEC.md` §5.3.1):** Bis Phase 2 meldete der Checker jeden Wechsel als `UnsupportedTech`. Ab S14:
  ```csharp
  interface INode   { …; long NativeWindow => 0;                          // opakes Fenster-Handle (Core interpretiert es nie)
                      IReadOnlyList<string> NamespacedKeys => []; }        // z. B. attr.id – für Modell und Generator
  interface IDriver { …; bool CanAttachTo(string hostTech) => false;
                      ValueTask<FindResult> AttachAsync(INode host, Combinator c, CancellationToken ct);  // Einstiegswurzeln (disjunkt)
                      ValueTask<INode?> FromNativeWindowAsync(long handle, CancellationToken ct); }        // Host: Andockpunkt
  ```
  Die Suche eines Kontexts (`StepRun.FindAsync`, Generator, Anker) läuft über `CrossTech.FindAsync`: Ist der Tech des Kontexts ein
  anderer als der des Segments, holt sie per `AttachAsync(host, combinator)` die Einstiegswurzeln (`>`: nur die am Host selbst
  angedockten, `>>`: alle im HWND-Teilbaum) und sucht unter jeder mit demselben Kombinator; die Ergebnisse werden in Wurzel-Reihenfolge
  verkettet (Containers verschoben, Skipped gesammelt). Kontexte bleiben damit die Hosts: `:nth` zählt pro Host, Anker laufen pro Host
  und – weil sie den Fremd-Tech erben – über dieselbe Kreuzung im Fremdinhalt. Bei `>` über die Grenze ist die Verschachtelung der
  Hosts für die Einsortierung unbekannt (Treffer pro Host nacheinander). Der Checker erlaubt einen Wechsel, wenn
  `CanAttachTo(vorheriger Tech)`, und verlangt in Ankern den Tech des Trägers. `CrossTech.GetChainAsync` bildet die Kette über die
  Grenze (Host-Pfad bis zum Andockpunkt aus `FromNativeWindowAsync(einstiegswurzel.NativeWindow)`, dann der Fremdpfad ohne Treiber- und
  Einstiegswurzel) für Generator und `selector.model`.
- **Namensräume und Präsenzfilter (ab S14):** `DriverVocabulary.Namespaces`; `IsKnownKey("attr.x")` ist wahr für deklarierte
  Namensräume, `KeyOrder` sortiert sie nach den festen Keys alphabetisch. `FilterOp.Exists` (`[key]`) prüft `GetAttribute(key) is not
  null`; der UIA-Treiber liefert für leere Werte `null`, `[aid]` heißt dort „nicht leer“.

### 4.3 SelectorModel und Generator
- `SelectorModelMapper.Create(chain, driver)` baut das Modell aus der Kette (`IDriver.GetPathAsync`, Wurzel ausgenommen). Pro Segment
  stehen alle Vokabular-Keys mit Wert in kanonischer Reihenfolge, mit `=`, nicht ausgewählt; `Volatile` kommt aus dem Profil.
- `SelectorModelBuilder.Build(model) → SelectorAst → Format() → Text`. Der Formatter bleibt der einzige Text-Erzeuger; der Text wird
  danach erneut analysiert, damit Diagnosen Positionen im Text tragen. `>` zwischen benachbarten verwendeten Segmenten, sonst `>>`;
  ein erstes verwendetes Segment ≠ 0 bekommt ein führendes `>>`.
- `SelectorModelMapper.Map(ast, chain, model, driver)` ordnet Text dem Modell zu (strikt mit Backtracking, sonst über die Rolle; `SPEC.md` §5.6).
- `SelectorGenerator` (`SPEC.md` §5.5) setzt nur `included`/`nth` (ab S12a auch `ModelSegment.Anchors`) im Modell. Der Text folgt per `Build`.
  - **Schritt 4b (ab S12a):** nach dem Zwischen-Anker, vor `:nth`, nur bei eindeutigem Fenster-Anker: Labels der Profil-Rollen
    (`LabelRoles`, UIA `text`) mit eindeutigem stabilem `LabelKeys`-Wert im Kontext (ein zusätzliches `FindAsync`), die 5 nächsten,
    Relationen in der Reihenfolge right-of → below → left-of → above → near, lokal gegen die gecachten Kandidaten bewertet; eindeutig
    gewinnt, sonst der erste Treffer mit dem Ziel vorn (`:nth(1)`). `labeledby` steht in den `TargetKeys` vor `class` und gewinnt so schon
    in Schritt 3. Die Kandidaten-Suche fordert bedarfsweise Keys nur an, wenn das Ziel einen Wert dafür hat.
  - **`SpatialAnchorGenerator` (ab S12a, `selector.anchor`):** Relation über `SpatialAnchorGenerator.RelationOf` (sonst `near` mit
    aufgerundetem Abstand), relativer Anker-Selektor im Kontext (Default: Top-Level-Fenster des Ziels) aus den `TargetKeys`-Mengen,
    eindeutig oder mit `:nth` und Warnung `AmbiguousAnchor`. Ausnahmen → `SpatialAnchorException` → `InvalidParams`.
  - **Modell:** `ModelAnchor(Relation, Selector, MaxDistance, Included, Element)`; `SelectorModelBuilder` parst den Anker-Text
    (`SelectorParser.ParseAnchor`), ein nicht parsebarer bleibt roh (`SpatialPseudo.AnchorText`) und wird beim Re-Parse mit Position
    gemeldet; `SelectorModelMapper.Map` übernimmt Anker strukturell (ohne Element), `Create`/`Cleared` haben keine.
  - Treiber-Wissen steckt im `GeneratorProfile` des Treibers (`IDriver.Generation`): Key-Prioritäten, Anker-Keys, Rahmen-Keys,
    `FindAnchor`, `IsVolatile`. UIA: `UiaVocabulary.Generation` mit der UWP-Regel `FindUwpAnchor` (ApplicationFrameHost → Content-Fenster).
  - `ValueStability` (Core) enthält die sprachneutrale Heuristik für flüchtige Werte.
  - Effizienz: Der Anker-Präfix wird einmal ausgewertet; Kandidaten der Zielrolle kommen pro Kontext mit **einem** `FindAsync` und dem
    finalen Combinator (Cache); alle Attributmengen werden lokal mit `SelectorMatcher.CompiledStep` bewertet. Die Endvalidierung läuft
    mit `MatchOptions.StopAfter = 2`. Typisch sind 3–5 Treiberaufrufe; gemessen auf den TestApps: Median ~250 ms, Maximum < 900 ms.

## 5. Protokoll & DTOs (`Uix.Protocol`)
- **Wire:** `new JsonRpc(new NewLineDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter { JsonSerializerOptions = UixJson.Options }))`.
- **`UixJson.Options`:** camelCase, `JsonStringEnumConverter` (camelCase), `DefaultIgnoreCondition = WhenWritingNull`, `WriteIndented = false` (Pflicht für NDJSON).
- **DTO-Regeln (siehe auch `SPEC.md` §6.2):**
  - nur `sealed record`/`class` mit primitiven Feldern, String-Enums, Arrays/Listen und anderen DTOs
  - keine abstrakten Basistypen, kein `[JsonPolymorphic]`, kein `object`/`JsonElement`/`Dictionary<string, object>`
  - Alternativen als optionale Felder (`HighlightTarget { string? ElementId; Rect? Rect; }`), Prüfung im Handler → `InvalidParams`
  - `Rect` als Objekt `{ x, y, width, height }`, nicht als Array
- **Export-Pipeline (ab S5):** `ProtocolMethods` (Uix.Protocol) registriert jede Methode und Notification mit ihren DTO-Typen.
  `ProtocolSchema` exportiert jeden erreichbaren DTO/Enum einmal mit `JsonSchemaExporter.GetJsonSchemaAsNode(UixJson.Options, type)`;
  ein `TransformSchemaNode` ersetzt verschachtelte DTOs durch `$ref: #/$defs/<Name>` (nullable: `anyOf [$ref, null]`). Ergebnis:
  `protocol/schema/protocol.schema.json` (`$defs`, sortiert, `title` = Typname) und `protocol/schema/methods.json` (Methoden,
  Notifications, Fehlercodes). `tools/SchemaExport` schreibt beide und ruft `src/inspector-web/scripts/generate-protocol.mjs`
  (json-schema-to-typescript) auf, das `src/generated/protocol.ts` erzeugt: Interfaces, `UixMethodMap`/`UixNotificationMap`,
  `UixErrorCodes`, `PROTOCOL_VERSION` und als Kopfzeile den SHA-256 beider Schema-Dateien. Optionale Felder werden in TS zu `field?: T`
  (ohne `| null`), weil der Daemon `null` nie schreibt; das Schema selbst bleibt wire-treu. Läufe sind deterministisch (`--check` prüft
  nur). Contract-Tests (`SchemaExportContractTests`, ohne Node) prüfen: Dateien == Export, TS-Hash == Schema, jede `UixMethods`-Konstante
  registriert, nur „Typ oder null“ als Union. Zusätzlich vergleicht ein Test mit Node `generate-protocol.mjs --check` (erkennt
  Hand-Edits hinter einem intakten Hash). **Ab S9** liefert `ProtocolSchema.BuildInputSchema(type)` zur Laufzeit ein in sich
geschlossenes Schema eines Params-DTOs (derselbe Exporter, alle `$ref` inline): die Basis der MCP-`inputSchema`s (§11). Ein
Contract-Test vergleicht es mit den aufgelösten `$defs` der eingecheckten Datei. **Ab S13** erzeugt `PythonClientGenerator`
(`tools/SchemaExport`, C#, ohne Node) aus dem Text derselben Schema-Dateien `python/src/uix/_generated/{protocol,methods,errors}.py`
mit derselben Hash-Kopfzeile; `--check` und `PythonClientContractTests` decken auch diese Dateien ab (§13).

## 6. Thread-Modell im Daemon (kritisch)

1. **RPC-I/O** läuft asynchron auf dem Threadpool, eine `JsonRpc`-Instanz pro Pipe-Verbindung, und rührt UIA nie direkt an.
2. **UIA-Worker-Pool (`WorkerPool`, ab S8)**: isolierte MTA-Worker statt eines globalen. *Alle* FlaUI-Aufrufe laufen auf einem davon.
   - **Lanes:** eine Desktop-Lane (Wurzel, `tree.children` des Desktops, Hit-Tests ohne bekannten Prozess) und eine Lane pro
     Zielprozess. Jede Lane ist ein `WorkerDispatcher` mit eigenem Thread, eigenem `UiaContext` (eigene Automation-Instanz) und eigenem
     Watchdog; innerhalb einer Lane wird serialisiert, zwischen Lanes parallel. Ein Element trägt seine Lane im `UiaElementHandle`
     (`LocatedElement.NativeElement`): Aufrufe auf einem Element gehen an den Prozess des Elements, die Desktop-Wurzel an die
     Desktop-Lane. Hit-Tests (`ElementFromPoint`, Picker) gehen an den Prozess des Fensters unter dem Punkt (`WindowFromPoint`, nur ein
     Routing-Hinweis). Eine hängende App blockiert damit nur Aufrufe an sich selbst (`UiaWorkerLaneDesktopTests`).
   - **Obergrenze:** höchstens 16 Prozess-Lanes. Darüber ersetzt eine neue Lane die am längsten unbenutzte leerlaufende; sind alle
     beschäftigt, teilen sich weitere Prozesse eine Overflow-Lane. Pro Lane höchstens 2 hängende Worker, danach schlägt nur dieser
     Prozess sofort mit `Timeout` fehl. Damit sind es höchstens (16 + Desktop + Overflow) × 3 Threads, auch wenn viele Apps hängen.
   - **Idle-Cleanup:** Prozess-Lanes ohne Aufruf seit 60 s werden geschlossen (Thread und Automation-Instanz frei), Lanes mit laufender
     Arbeit oder hängendem Worker nie. Elemente bleiben gültig: UIA-Elemente sind MTA-Objekte und funktionieren mit jeder
     Automation-Instanz des Prozesses (Desktop-Test „Elements_stay_usable_after_their_idle_lane_was_closed“).
   - **Optionale Arbeit** (`failFastIfBusy`, für die Fenster einer desktopweiten Suche): Hat die Lane einen hängenden Worker oder rechnet
     ihr aktueller Aufruf seit > 3 s, kommt sofort `TimeoutException` (→ übersprungen) statt hinter dem Hänger zu warten.
   - `ConnectionTimeout` und `TransactionTimeout` der Automation sind gesetzt (Start: 2 s und 5 s; nur UIA3, UIA2 kennt sie nicht).
   - Ein Watchdog (`WorkerDispatcher`) greift ein, wenn ein Aufruf hängt (z. B. weil die Ziel-App eingefroren ist): Der Worker der Lane wird aufgegeben, ein neuer gestartet, und noch wartende Aufträge ziehen dorthin um. Das passiert, wenn der laufende Aufruf sein Budget überschreitet, und auch, wenn ein dahinter wartender Aufruf abläuft, während der laufende schon länger als das Watchdog-Budget rechnet (sein Aufrufer hatte z. B. abgebrochen statt abzuwarten). Eine Lane mit laufendem Aufruf gilt nie als leerlaufend. Der Request liefert `Timeout`, der Daemon lebt weiter. UIA-Elemente bleiben auch nach einem Worker-Wechsel gültig.
   - **Ende des Prozesses (ab S8):** `WorkerPool.Dispose` stoppt alle Lanes und wartet mit einer gemeinsamen Frist von 2 s auf ihre
     Threads; danach beendet sich `uix daemon` per `TerminateProcess`. Ein normaler Exit hing sonst gelegentlich dauerhaft mit
     CPU-Last in der DLL-Detach-Phase (Lock eines beim Exit beendeten Workers); `CliNfrDesktopTests` prüft, dass der Prozess verschwindet.
   - **UIA2 (`--automation uia2`, ab S8):** `UiaContext` arbeitet nur mit FlaUIs `AutomationBase`; UIA3 (`UIA3Automation`, COM) oder UIA2
     (`UIA2Automation`, managed `System.Windows.Automation`, bringt die WPF-Desktop-Runtime mit) ist eine Konstruktor-Entscheidung.
     Fehler des managed Clients (`System.Windows.Automation.ElementNotAvailableException`) werden wie bei UIA3 zu `ElementStale`.
   - Hit-Tests (`ElementFromPoint`) werden auf die Control View normalisiert; text/image ohne AutomationId in klickbaren Controls werden zum Control hochgezogen.
     „IsControlElement nicht unterstützt“ gilt als `true` (UIA-Default).
   - **Kinder** (`tree.children`): ein einziger UIA-Aufruf pro Liste – `GetUpdatedCache` mit `TreeScope.Element | Children`, `TreeFilter` = Bedingung
     der View (Control: `IsControlElement`, Content: `IsContentElement`, Raw: `true`) und genau den Properties eines `NodeSummary`. Der Tree-Filter
     hat dieselbe Semantik wie der Walker der View (Nicht-Treffer werden übersprungen, ihre passenden Nachfahren hochgezogen), anders als
     `FindAll(Children, condition)`. Alle Kinder kommen in einem Aufruf; nur die angefragte Seite bekommt `elementId`s.
   - **Pfad** (`tree.ancestors`): Walker der View mit aktivem Element-Cache (ein Roundtrip pro Ebene), Tiefe ≤ 256.
   - **Properties** (`element.properties`): ein CacheRequest mit allen FlaUI bekannten Element- und Pattern-Properties plus den
     Pattern-Availability-Properties – ein Roundtrip. Pattern-Properties kommen roh (Zahl) und werden über FlaUIs typisierte Pattern-Interfaces
     in Enums gewandelt.
   - **Fehlerabbildung** im Worker: `ElementNotAvailable`/RPC-„Server weg“ → `ElementStaleException`; `UIA_E_TIMEOUT` → `TimeoutException`;
     `E_ACCESSDENIED` → `ElementAccessDeniedException`. Vor `tree.children` prüft der Treiber die Integritätsstufe des Element-Prozesses
     (`ProcessIntegrity`, Token-Abfrage; nicht abfragbar = höher). Ist sie höher als die des Daemons, gibt es `AccessDenied` statt eines
     leeren oder unvollständigen Baums. Der Desktop selbst (gehört `csrss.exe`) ist ausgenommen.
3. **Win32-UI-Thread** betreibt die Message-Loop für die Overlay-Fenster und die `WH_MOUSE_LL`/`WH_KEYBOARD_LL`-Hooks.
   - Hook-Callbacks führen nur die reine Entscheidungslogik `PickerInputFilter` aus, schreiben Bewegungen in einen „latest-wins“-Channel (Kapazität 1) und Klick/Esc in einen zweiten Channel und kehren sofort zurück. Sonst entfernt Windows den Hook stillschweigend (`LowLevelHooksTimeout`).
   - Geschluckt werden der Linksklick samt Button-Up und `Esc` samt Key-Up; künstlich injizierte Eingaben (`LLMHF_INJECTED`) laufen immer durch. Beim Beenden warten die Hooks höchstens 500 ms auf ein noch ausstehendes Up, damit die Ziel-App nie ein verwaistes Button-Up sieht.
   - Auf diesem Thread werden **keine** UIA-Aufrufe gemacht, weil ein UIA-Client auf einem Thread mit eigenen Fenstern Deadlocks riskiert.
   - Overlay-Befehle kommen über eine Queue mit `PostThreadMessage`-Wakeup an.

### 6.1 Handle-Registry und Fehlerpfad
- `ElementRegistry` (Daemon) bildet `e:<n>` auf das native Element ab, ein Eintrag pro Identität (UIA-RuntimeId). Harte Obergrenze 4096
  Einträge, LRU-Verdrängung; verdrängte oder entfernte Einträge geben die Referenz sofort frei, damit der COM-Proxy freigegeben werden kann.
  Ids werden nie wiederverwendet.
- `IElementService` (Daemon) ist die Schicht zwischen RPC bzw. Picker und Treiber. Die Windows-Implementierung `UiaElementService` registriert
  jedes zurückgegebene Element und entfernt ein Element, sobald der Treiber `ElementStale` meldet. Tests ersetzen den Service durch einen
  Fake-Baum.
- **Shutdown (ab S8):** `DaemonServer.DisposeAsync` ist idempotent und von allen Aufrufern gemeinsam awaitbar. Es bricht die
  Accept-Schleife ab, beendet Picker (`cancelled: shutdown`) und Highlights und schließt die Sitzungen erst, **nachdem** die
  Accept-Schleife beendet ist. Ein Client, der genau während des Shutdowns verbindet, ist dann schon registriert und wird mit
  geschlossen (`DaemonRpcTests.Client_that_connects_during_shutdown_is_closed`, Test-Hook `OnConnectionAccepted`).
- `DaemonRpcTarget` prüft die Parameter (`InvalidParams`) und bildet Treiberfehler auf Protokollcodes ab. `UixServerRpc` macht aus
  `JsonException`s bei der (späten) Parameter-Deserialisierung ebenfalls `InvalidParams`.
- `UixClient` normalisiert alle Fehlerantworten zu `UixRpcException.Code`, weil der StreamJsonRpc-Client einige Codes des Server-Bereichs
  (-32003, -32602) als eigene Ausnahmetypen interpretiert.
- `IElementService` liefert zusätzlich die `DriverRegistry` (Selektor-Treiber), `Register(INode)` (gibt gefundenen Knoten eine `elementId`)
  und `DescribeAsync` (frisches Rechteck für Highlights). Nur die zurückgegebenen Treffer (`maxResults`) werden registriert.

### 6.2 Selektoren und Highlight im Daemon
- `SelectorService` (plattformneutral) ruft `SelectorEngine.Analyze` auf: Ein Syntaxfehler ergibt `SelectorSyntaxException` → -32001 mit
  `data`. Danach startet `SelectorMatcher` mit einem verketteten `CancellationToken` (`timeoutMs`); dessen Ablauf ergibt
  `SelectorTimeoutException` → `Timeout`. Einzelne UIA-Aufrufe schützt weiter der Watchdog.
- `HighlightService` hält genau ein Highlight (`h:<n>`), serialisiert über ein `SemaphoreSlim` und hat einen Ablauf-Timer pro Highlight,
  den ein neueres Highlight abbricht. Plattform: `HighlightOverlayPool` (bis zu 50 `HighlightOverlay`s, lazy erzeugt und
  wiederverwendet, ein UI-Thread-Hop pro Show, Farbe pro Show). Das Picker-Overlay bleibt eine eigene Instanz.
  Schlägt ein Show halb fehl, versteckt der Service alles, und nichts gilt als aktiv. `clear` ohne Id versteckt immer.

### 6.3 Driver-Router (ab S14, `SPEC.md` §4)
```
 RPC / Picker / SelectorService ──► IElementService = RoutedElementService (Uix.Daemon/Routing, plattformneutral)
                                        │ ElementRegistry: e:N → (tech, identity, Handle, NativeWindow)
                                        │ ClaimCache: HWND → Claims der Fremdtreiber (primary/supplement, Stitching ja/nein)
                                        │ IWindowProbe (Platform): WindowFromPoint, Fenster-Vorfahren, Klasse, PID, IsWindow
                                        ├─► IInspectionDriver "uia"  (UiaInspectionDriver; UiaElementService = Router mit UIA als Host)
                                        └─► IInspectionDriver "cdp" | "msaa" | "java" | "ocr" | "web" (S28) | "sap" (S30) | Fakes
```
- `IInspectionDriver` (Daemon) adaptiert einen Treiber für Baum, Properties, Hit-Test und Registrierung: Wurzel, Kinder, Pfad ab der
  Treiber-Wurzel, `Describe`, `Properties`, `FromPoint`, Selektor-Knoten (`INode`) ↔ Handle, sowie für Fremdtreiber `ClaimAsync(window)`
  und `GetEntryRootsAsync(hwnd, view)`. Er liefert `InspectedNode(Identity, Handle, Summary, NativeWindow)`; die `elementId` vergibt
  nur der Router.
- **Stitching:** `tree.children` eines UIA-Knotens mit eigenem HWND fragt die Claims dieses HWND (gecacht) und hängt die
  Einstiegswurzeln der stitchenden Treiber an (`total` inklusive, Paging über die Gesamtliste). `tree.ancestors` eines Fremdknotens =
  UIA-Pfad bis `FromNativeWindow(einstiegswurzel.NativeWindow)` + Fremdpfad. `NodeSummary.alternateTechs` aus denselben Claims.
- **Hit-Test:** `FromPointAsync(x, y, tech?, strict)` – ohne `tech` gewinnt ein `primary`-Claim des HWND unter dem Punkt (bzw. eines
  Vorfahren-Fensters), sonst UIA; mit `tech` streng (`element.fromPoint`) oder als Vorliebe mit UIA-Fallback (Picker).
- **Registry:** Schlüssel `tech + '\u001f' + identity`. Einträge, deren Handle `IReleasableHandle` implementiert, werden nach dem
  Entfernen (Verdrängung, Stale, `Clear`) außerhalb des Locks freigegeben; der Treiber marshalt das auf seinen Thread.
- **Selektor-Treiber:** `DriverRegistry` enthält den Host und alle *konfigurierten* Fremdtreiber; ein nicht bereiter meldet über
  `IDriver.Availability` (`Ready`/`Unavailable` + Grund) und ergibt im Checker `TechUnavailable`.

### 6.4 Thread-Modelle der Treiber (Invariante 3, ab Phase 3)
| Treiber | Modell | Hänger-Schutz | Handle |
|---|---|---|---|
| UIA | MTA-Lanes pro Prozess (§6, unverändert) | Watchdog, UIA-Timeouts | FlaUI-Element, an keine Lane gebunden |
| CDP (S15) | async I/O, eine WebSocket pro Endpoint (`CdpConnection`, Empfangsschleife auf dem Threadpool), Sessions im Flat-Modus gebündelt; kein UI-Thread, kein Win32-Aufruf in eine Ziel-App (nur `EnumChildWindows`/`GetClientRect`/TCP-Tabelle) | Timeout pro Kommando (2 s); eine Session mit abgelaufenem Kommando gilt als hängend und schlägt sofort fehl, bis sie antwortet – betrifft nur dieses Target | `CdpHandle(endpoint, pageTargetId, targetId, backendNodeId)` – reine Daten, nichts freizugeben |
| MSAA/IA2 (S16) | eigener `WorkerPool<MsaaContext>` mit STA-Lanes pro Prozess und Message-Pump (`MsgWaitForMultipleObjectsEx`), getrennt von den UIA-Lanes; Desktop-Lane nur bei Bedarf; `WM_NULL`-Probe (250 ms) vor jedem Aufruf | Watchdog (5 s, Suchen 15 s, Hit-Test 2 s); Objekte einer aufgegebenen Lane sind veraltet und werden über den Strukturpfad neu aufgelöst; `keepAlive`: kein Idle-Cleanup/Verdrängen, solange die Lane gebundene Referenzen hält | `MsaaHandle` (Prozess, Strukturpfad, Identität) mit optional gebundener `IAccessible`-Referenz im `MsaaContext` der Lane; Freigabe wird eingereiht und auf der eigenen Lane ausgeführt |
| Java (S17) | Pump-Thread (`Win32UiThread` „Uix.JabPump“) nur für `Windows_run` und Nachrichten; **ein** Aufruf-Thread („Uix.JabCalls“) mit Job-Queue für alle anderen Aufrufe und alle Freigaben (die DLL serialisiert ohnehin global, §14.3) | Watchdog: ein nativer Aufruf > 1 s macht die Bridge „busy“ – wartende und neue Java-Aufrufe schlagen sofort mit `Timeout` fehl, bis er zurückkehrt; Aufruf-Limits 5 s (Suchen 15 s, Hit-Test 1 s) | `JavaHandle` → kanonisches `JavaObject` (`JOBJECT64` + `vmID`) der `JavaObjectTable`; Registry pinnt per `Retain`/`Release`, freigegeben wird nur auf dem Aufruf-Thread zwischen zwei Jobs (§14.6) |

| UIA-Events (S24) | Registrieren/Abmelden auf der Lane des Zielprozesses; Callbacks kommen auf UIA-eigenen Threads und schreiben nur in einen Channel; Auswertung (Diff) wieder auf der Lane | Watchdog der Lane; Lanes mit Handlern sind `keepAlive`; Storm-Modus meldet die Handler eines Fensters ab | – |
| Web (S28) | async I/O über die Web-Bridge (eine Verbindung pro Sitzung = Native-Host-Prozess); kein eigener Thread, kein Aufruf in die Ziel-App außer Fenster-/UIA-Geometrie für den Viewport-Ursprung | Frist 2 s pro Bridge-Kommando (Hit-Test 250 ms); eine abgelaufene Seite gilt als hängend und schlägt sofort fehl, bis sie antwortet – nur dieser Tab | `WebHandle(session, tabId, frameId, documentId, nodeIndex)` – reine Daten; die Element-Tabelle liegt im Content-Script |
| SAP (S30) | `WorkerPool<SapContext>` mit STA-Lane pro SAP-Prozess und Message-Pump; vor jedem Aufruf `WM_NULL`-Probe und `session.Busy` | Watchdog (5 s, Suchen 15 s, Hit-Test 1 s), busy → sofort `Timeout` | `SapHandle` (Sitzungspfad, `id`, Program/Dynpro) mit optional gebundener `IDispatch`-Referenz, Freigabe nur auf der Lane |
| OCR (S25) | ein OCR-Worker (höchstens ein Lauf gleichzeitig), Aufnahme per `ScreenCapture` auf einem PerMonitorV2-Thread; kein Aufruf in die Ziel-App (nur `WindowFromPoint` für die Sichtbarkeit) | Frist 5 s pro Lauf | `OcrHandle` (Host-Identität, Rechteck, Text) – reine Daten |

Kein Treiber ruft auf dem Win32-UI-Thread (Overlay, Hooks) oder in einem RPC-Handler direkt in eine Ziel-App.

**Aktionen (ab Phase 4, §6.5):** UIA führt semantische Aktionen auf einem eigenen MTA-Action-Worker pro Aktion aus (nicht auf der
Lane: ein `Invoke`, das einen modalen Dialog öffnet, blockiert bis zu dessen Schließen); MSAA auf der STA-Lane, Java auf dem
Aufruf-Thread, CDP async; Hardware-Input auf dem Thread `Uix.Input`, daemonweit serialisiert.

### 6.5 Aktions-Pipeline (ab S19, `SPEC.md` §10, §11)
```
 RPC action.* ──► ActionService (Uix.Daemon/Actions)
                    ├─ ActionGuard: freigeschaltet? Client-IL/AppContainer (Pipe-Client-PID), gesperrte Chords (vor dem Auflösen)
                    ├─ ActionWaiter (Uix.Core): pollt Selektor/Element über den Router bis count == 1 und Prüfungen erfüllt
                    │                 (Zustände liest IActionableDriver des Treibers: Rechteck, enabled, editable, Hit-Test …)
                    ├─ ActionGuard: Zielprozess (Top-Level/UWP), blocked/guarded, Allowlist ∩ processScope, Ziel-IL, Tech/Modus,
                    │               sensible Eingabe (in jeder Prüfrunde für das aufgelöste Ziel)
                    ├─ Planner: auto → semantic | hardware (vor dem Dispatch, danach kein Wechsel)
                    ├─ Flash (Overlay 500 ms) ─► IActionExecutor aus IActionExecutors: semantisch pro Treiber (UiaActionExecutor,
                    │                            CdpActionExecutor, MsaaActionExecutor, JavaActionExecutor; Thread-Modell §6.4)
                    │                            bzw. HardwareExecutor (SendInput auf Uix.Input)
                    ├─ Verify (Wert/Auswahl/Fokus neu lesen, wo möglich; im Ausführer)
                    └─ ActionAudit (JSON Lines, Text redigiert) ─► ActionResult | Fehler -32009…-32012
```
- `dryRun` läuft dieselbe Kette bis vor „Flash“, ohne `scrollIntoView`; Policy-Verstöße stehen dann im Ergebnis.
- `IActionableDriver` liest nur Zustände (auch für `dryRun`) und führt nie etwas aus. Die Ausführer erzeugt allein die Fabrik
  `WindowsActionExecutors`, die `ActionService` nur bei `Policy.Enabled` aufruft: Ein Daemon ohne `--allow-actions` hat weder
  UIA-/MSAA-/Java-/CDP-Ausführer noch `InputInjector`/`UserInputWatch` noch eine CDP-Aktionsfreigabe (AK-G1, Vertragstest über
  `ActionHarness.FactoryCalls`).

### 6.6 Event-Pipeline (ab S24, `SPEC.md` §12)
```
 tree.watch ──► TreeWatchService (Uix.Daemon/Events): Watch-Set pro Verbindung, Pins in der Registry
                  ├─ IInspectionDriver.WatchAsync → WatchTarget(Gruppe = Top-Level-Fenster, IWatchSubscription?):
                  │     UIA: StructureChanged (Element|Children) + PropertyChanged, Registrierung auf der Lane (UiaDriver.Watch.cs)
                  │     ohne Subscription (Fremdtreiber, UIA2, Win32/WinForms, Desktop): Polling 1 Hz im Service
                  ├─ Hänger-Probe (1 Hz, WM_NULL je Fenster mit Handlern): antwortet eines nicht → alle event-basierten Knoten
                  │     zusätzlich pollen (UIA stellt Events eines Client-Prozesses seriell zu)
                  ├─ Callback ──► Channel (Fenster, RuntimeId, Art, Zeit) ──► Debouncer pro Top-Level-Fenster (150 ms / max. 500 ms)
                  │                                                         └─ Token-Bucket → Storm-Modus (Handler ab, Polling, resync)
                  ├─ Diff: Kinder + Summary der betroffenen Knoten (≤ 50 pro Runde) gegen den letzten Stand
                  └─ tree.changed { changes, resync? } nur an die beobachtende Verbindung; während eines Picks pausiert
```
Details und Probe-Ergebnisse: §16.

### 6.7 Recorder-Pipeline (ab S27, `SPEC.md` §14)
```
 recorder.start ──► RecorderService (exklusiv zu Picker und ausgeführten Aktionen → PickerBusy)
                  ├─ RecorderInputHooks (Uix.Platform.Windows/Input, Win32-UI-Thread): lassen alles durch, ignorieren injizierte
                  │                                                     Eingaben, schreiben nur in Channels (Invariante 4)
                  ├─ Hover-Verfolgung (Latest-wins) + Hit-Test beim Mouse-Down über den Router; Vorfahrenkette sofort sichern
                  ├─ Fokus-Events (S24-Infrastruktur) → Einstufung sensibel / nicht sensibel, schon beim Klick angestoßen
                  ├─ Bündelung: click/doubleClick/rightClick, type (Feldwert beim Fokuswechsel), sendKeys (benannte Tasten)
                  ├─ Generator-Queue (3 s pro Schritt) → recorder.step / recorder.stepUpdated an den startenden Client
                  └─ ● REC-Overlay (WS_DISABLED, WDA_EXCLUDEFROMCAPTURE); Verbindungsende → sofort Hooks aus
 code.export ──► Uix.Core/Codegen (zustandslos): Python · C# · PowerShell-CLI
```

### 6.8 Web-Bridge (ab S28, `SPEC.md` §8.6.1–§8.6.5)
```
 Content-Script (isolierte Welt, pro Frame) ⇄ Service Worker ⇄ connectNative("uix.bridge")
   ⇄ Uix.NativeHost (4-Byte-Längenpräfix ↔ NDJSON, Origin-Pinning, Stücke ≤ 8 MB, Daemon → Browser ≤ 1 MB)
   ⇄ \\.\pipe\uix.v1.<sessionId>.web  (nur Bridge-Methoden, CurrentUserOnly)
   ⇄ WebBridgeServer (Uix.Driver.Web, im Daemon gestartet; Sitzungen: browserPid, Profil, Extension) ⇄ WebDriver ⇄ RoutedElementService
```
- Der Daemon ruft (`tabs.*`, `dom.*`, ab S29a `dom.state` und `act.*`), die Extension antwortet; die Bridge kennt keine Client-Methoden.
- Aktionen (ab S29a, §17.3): `act.*` nur, wenn der Daemon freigeschaltet ist **und** die Policy `web` mit nicht leerem
  `allowedOrigins` erlaubt (`WebOptions.ActionsEnabled` → `daemon.hello { actions }`); die Extension lehnt `act.*` sonst selbst ab.
  Jedes `act.*` trägt Dokument- und URL-Erwartung (Frame und Top-Level), die der Service Worker vor dem Senden gegen
  `webNavigation` prüft.
- Viewport-Ursprung und Tab-Zuordnung kommen aus dem Daemon (Render-Widget, UIA-Dokument), Rechtecke in CSS-Pixeln aus der Extension.
- Claims: `web` beansprucht Chromium-Fenster eines Browser-Prozesses mit Sitzung (`supplement`); stitchen darf pro Fenster nur einer
  von `cdp` und `web` (Reihenfolge `java → cdp → web`).

## 7. Picker-Ablauf

1. Der Client ruft `picker.start` auf. Läuft schon ein Picker (anderer Client), antwortet der Daemon mit `PickerBusy`. Sonst installiert er die Hooks.
2. Bei Mausbewegungen werden die Koordinaten zusammengefasst und die Lane des Prozesses unter dem Cursor ruft gedrosselt auf ca. 60 Hz `ElementFromPoint` auf. Ein Hit-Test, der länger als 150 ms dauert (hängende App), wird verworfen, sobald eine neuere Mausposition vorliegt; deren Hit-Test läuft auf der Lane der anderen App sofort, das Overlay folgt also weiter. Bei einem neuen Element (RuntimeId verglichen) wird das Overlay mit dem Label „role · name“ verschoben, und es geht `picker.hover` an den startenden Client. Gemessen: p95 35 ms von der Bewegung bis zum verschobenen Overlay (`NfrDesktopTests`).
3. Bei einem Linksklick wird das Down-*und*-Up-Ereignis geschluckt. Erst nach dem Abbau von Hooks und Overlay werden der Pfad (`ancestors`, Control View)
   und der Selektor ermittelt, parallel und mit **einem** gemeinsamen Budget von 3 s (ab S8; der Pfad hing vorher nur am Watchdog);
   danach folgt die Notification `picker.picked`. Schlägt die Pfadermittlung fehl oder läuft das Budget ab, ist `ancestors` leer bzw. fehlt
   der Selektor – der Pick selbst gilt trotzdem.
4. `Esc` löst `picker.cancelled` aus. **`F2` (ab S8)** pausiert den Picker 3 s: `PickerInputFilter` schluckt `F2` samt Key-Up und lässt
   während der Pause Linksklicks durch (die Ziel-App bekommt sie, z. B. um ein Menü zu öffnen); `Esc` bricht weiter ab, erneutes `F2`
   startet die Pause neu. `PickerService` ignoriert Bewegungen, zeigt auf dem zuletzt gehoverten Element den Countdown
   („Paused · 3 s · clicks go to the app“), schickt `picker.paused { durationMs }` und meldet danach das Element unter der Maus ohne
   weitere Bewegung neu. Die Inspector-Statusleiste zeigt den Countdown (`PickController.pausedUntil`), `uix pick` eine Zeile `paused`.
5. **Sicherheitsregel:** Endet die Pipe-Verbindung des startenden Clients (Strg+C, Crash, Kill) oder schlägt eine Notification an ihn fehl, beendet der Daemon den Picker sofort: erst Hooks aushängen und Overlay verstecken, dann ggf. benachrichtigen. Gleiches gilt für den Daemon-Shutdown (`reason: "shutdown"`).
6. **Ab S14:** Der Hit-Test geht über den Router (§6.3): ohne `picker.start { tech }` gewinnt ein `primary`-Claim (Java), sonst UIA;
   mit `tech` als Vorliebe mit UIA-Fallback. Ein scheiternder Fremdtreiber kostet nur diesen Hover (UIA-Ergebnis, Log einmal pro
   Fenster). Das Label nennt den Tech, wenn er nicht `uia` ist.
7. Der Picker darf sich nicht selbst treffen: Overlays sind für Hit-Tests unsichtbar (`WS_DISABLED`, Color-Key). Zusätzlich verwirft der Treiber Treffer aus dem eigenen Prozess (`UiaDriverOptions.ExcludedProcessIds`).

## 8. Risiken und Gegenmaßnahmen

| Risiko | Maßnahme |
|---|---|
| Gemischte DPI-Werte, falsche Rechtecke | PerMonitorV2 per Manifest, intern nur physische Pixel, Testmatrix mit 100 %/150 % auf zwei Monitoren |
| UWP-Apps: Das Top-Level-Fenster gehört `ApplicationFrameHost.exe` | `process` wird pro Element aus der eigenen ProcessId aufgelöst. Der Generator verankert am Content-Fenster der App |
| Elevated Ziel-Apps (UIPI) | Integritätsstufe des Element-Prozesses prüfen (`ProcessIntegrity`) und bei `tree.children` den Fehler `AccessDenied` mit Hinweis zurückgeben, statt leere Bäume zu zeigen |
| Langsame `>>`-Suchen in großen Bäumen | Exakte Filter werden als UIA-Bedingungen delegiert. Dazu Timeout, Abbruch und `maxResults` |
| Hängende Ziel-App blockiert den Worker | Ein Worker pro Zielprozess (§6, ab S8): Anfragen an andere Apps laufen parallel weiter, desktopweite Selektoren überspringen das hängende Fenster nach der `WM_NULL`-Probe (≤ 250 ms, `PartialResult`). Für die App selbst Timeouts und Watchdog: Gemessen liefert eine hängende WPF-App nach ~5 s `Timeout`. Rest-Risiko: `tree.children` des Desktops (exakter UIA-Aufruf) kann bei einer frisch hängenden App bis zu diesem Timeout dauern |
| Große Container (`tree.children`) | Ein gecachter UIA-Aufruf pro Liste (§6). Die Dauer bestimmt dann fast nur der Provider (WPF-ListBox mit 500 Einträgen: ~220 ms, Uix-Anteil < 5 %) |
| Low-Level-Hook wird von Windows entfernt | Callbacks minimal halten; Health-Check, der einen verlorenen Hook erkennt und den Picker sauber beendet |
| Schema-Drift zwischen C# und TS | Generierte Dateien eingecheckt plus Contract-Test „Export ist aktuell“ |
| Router im Hot Path des Pickers (ab S14) | Claims pro HWND gecacht, Vorprüfung über die Fensterklasse ohne Aufruf in die Ziel-App, Fremdtreiber laden erst bei Bedarf; NFR-Tests unverändert |
| Regression der UIA-Selektoren durch Multi-Tech | Kompatibilitätsgarantie (ohne `tech::` reines UIA), Korpus-Test AK-T1 |
| CDP: Tab ↔ Fenster-Zuordnung, Koordinaten unter Zoom/DPI/OOPIF (S15) | Mehrere Signale für die Zuordnung, Umrechnung über `devicePixelRatio` und das UIA-Rechteck des Dokuments, UIA als Vergleichswert in Tests, Probe §14.3 |
| MSAA: keine stabile Identität, STA-Bindung (S16) | IA2 `uniqueID` → Eltern + `ChildId` → Strukturpfad; STA-Lanes; Neuauflösung über den Pfad mit Prüfung von Rolle und `uniqueID` statt Crash; Referenzen nur für registrierte Elemente, Freigabe auf der eigenen Lane (`MsaaDiagnostics` zählt Lecks und Fremd-Thread-Freigaben) |
| JAB: Hänger am EDT, globaler DLL-Zustand, 32-Bit-JVMs (S17) | Probe §14.3, eigener Thread hinter `IJabApi` (auslagerbar), Watchdog, Diagnosen statt Fehlern |
| Aktionen öffnen modale Dialoge und blockieren (Phase 4) | UIA: eigener Action-Worker, nach 1 s `dispatched: true`; `auto` meidet blockierende Wege (D2: WinForms über MSAA-Default-Aktion bzw. Hardware, Java per Hardware); MSAA: nach 1 s `dispatched`, der Lane-Worker wird aufgegeben und ein frischer übernimmt; Java: Bridge bleibt bis zur Rückkehr „busy“ (Aufrufe → sofort `Timeout`); Probe P2 (§15.1) |
| Vordergrund-Sperre für Hardware-Input (Phase 4) | D1 (`SPEC.md` §10.2.9): schon vorn → nichts; `SetForegroundWindow`; sonst Aktivierungsklick ins editierbare, unverdeckte Ziel bzw. auf nachweislich tote Caption-Fläche (`HTCAPTION` + UIA-Hit-Test auf `TitleBar`); sonst `foregroundDenied`; keine Umgehung der Sperre; Probe P1 |
| TOCTOU und Nutzereingaben bei `SendInput` (Phase 4) | Ein Batch pro Klick, Prüfung direkt davor und danach, Low-Level-Hook bricht bei physischer Eingabe ab, Key-Up-Garantie |
| Confused Deputy / UIPI (Phase 4) | Client-IL ≥ Daemon-IL, keine AppContainer-Clients, Ziel-IL ≤ min(Client, Daemon) |
| Agent tippt in Terminal/Shell (Phase 4) | `guarded`-Stufe, Win-Taste und Shell-Chords gesperrt, MCP nur mit eigenem Opt-in und Schnittmenge |
| Liegengebliebener Daemon mit Aktionen nach Testabsturz (Phase 4) | Tests nur auf privater Pipe mit `--exit-with <testhost-pid>` |
| UIA-Event-Stürme (Chromium, große Listen) (Phase 5) | Events nur als Auslöser, Debounce pro Fenster, Token-Bucket → Storm-Modus mit Polling, Budget pro Auswertung, Pause während Picks; Probe P-E1 |
| Event-Handler hängen an der Automation-Instanz der Lane (Phase 5) | Lanes mit Handlern sind `keepAlive`; Abmelden auf der Lane mit Watchdog; Zähler für Tests (AK-E3) |
| WinRT-ABI-Interop: falscher Vtable-Slot oder IID (Phase 5) | Probe P-O1 gegen die offizielle Projektion, Contract-Test der parametrisierten IIDs, Leck-Test über viele Läufe |
| OCR liest verdeckte/fremde Inhalte (Phase 5) | Sichtbarkeit pro Wort per `WindowFromPoint` gegen das Top-Level-Fenster des Hosts; Daemon-Overlays sind vom Bild ausgeschlossen |
| Recorder als Keylogger, Passwörter (Phase 5) | Text aus dem Feldwert; Zeichen nur nach Einstufung „nicht sensibel“; nur an den startenden Client, nie in Logs/Dateien; `● REC`-Overlay; Verbindungsende beendet die Hooks |
| Recorder: Ziel bei schneller Eingabe veraltet (Phase 5) | Hover-Verfolgung + Hit-Test beim Mouse-Down, Vorfahrenkette sofort sichern, Selektor danach asynchron (`unverified`) |

## 9. Umsetzung in vertikalen Slices
Jeder Slice ist lauffähig und automatisiert getestet (Unit, Contract, Desktop, CLI). Rein visuelle Prüfungen werden in `docs/manual-tests.md`
gesammelt und erst am Ende von Phase 1 vom User durchlaufen.

| Status | Slice | Inhalt | Prüfbar durch |
|---|---|---|---|
| ✅ | **S1 Skelett + Picker** | Solution, `Directory.*.props`, alle Projekte leer, aber baubar. `UixJson`, NDJSON-Pipe-Server, Discovery und Autostart, `system.hello`, `picker.start/cancel`, Notifications `hover/picked/cancelled` (ohne Selektor). UIA-Worker mit Timeouts, Win32-Thread mit LL-Hooks und Overlay, PerMonitorV2-Manifest. Minimale `Uix.TestApp.Wpf`. CLI `uix daemon`, `uix pick` | `uix pick` auf dem Desktop: Overlay folgt, Klick wird geschluckt, Ausgabe des gepickten Elements; DPI-Check |
| ✅ | **S2 Baum & Properties** | Handle-Registry (LRU, Stale-Erkennung), `tree.roots/children/ancestors`, `element.properties/fromPoint`, Watchdog, `AccessDenied`. `Uix.TestApp.WinForms`, erste Desktop-Tests. CLI `uix tree` | `uix tree`, Desktop-Tests, AK5 |
| ✅ | **S3 Selektoren** | Parser (inkl. `tech::`, offene Bezeichner), Formatter, Matcher gegen FakeTree (test-first), UIA-Bindung, `selector.parse/validate`, `highlight.show/clear` mit Overlay-Pool. CLI `uix validate`, `uix highlight`, `tools/smoke.py` | AK6, Highlight mehrerer Treffer |
| ✅ | **S4 Generator & Modell** | `SelectorModel`, `selector.generate/model/build`, Selektor im `picker.picked`. Audit-Test über alle TestApp-Elemente | AK3 (Messung), `uix pick` zeigt Selektor |
| ✅ | **S5 Inspector-Gerüst** | `tools/SchemaExport`, generierte TS-Typen, WPF-Shell mit WebView2-Bridge, React-App mit TS-Client und Verbindungsstatus, `--dev-ws` | Inspector startet, verbindet sich, zeigt `hello` |
| ✅ | **S6 Tree + Properties + Pick in der GUI** | Virtualisierter Baum (lazy, Control/Raw, Filter), Property-Panel, Pick-Button, Pfad wird aufgeklappt | AK1, AK2 |
| ✅ | **S7 Editor + Attribut-Panel** | CodeMirror-Sprache mit Diagnosen und Segment-Ergebnissen, Validate/Highlight/Kopieren, Attribut-Panel (Panel → Text live, „Neu verknüpfen“) | AK4, AK7 |
| ✅ | **S8 Härtung (DoD Phase 1)** | Worker pro Prozess, Shutdown-Race, Pick-Budget, verschachtelte `>>`, UIA2-Option, F2-Pause, NFR-Messungen, Doku-Abgleich | DoD Phase 1 (manueller Endtest) |
| ✅ | **S9 MCP (Phase 1.5)** | `Uix.Mcp`, `uix mcp`, Tool-Schemas aus dem Export, `.mcp.json` | AK-M1, AK-M2 |
| ✅ | **S10 Element-Screenshots** | Bildschirm-Aufnahme in `Uix.Platform.Windows` (BitBlt mit `CAPTUREBLT`, `StretchBlt`/`HALFTONE`), eigener PNG-Encoder (`ZLibStream`, CRC-32), Overlays per `WDA_EXCLUDEFROMCAPTURE` ausgeschlossen, `element.screenshot` + `NotCapturable`, `uix screenshot`, MCP-Tool `uix_element_screenshot` (`ImageContent`), Vorschau im Inspector | Encoder-/Clipping-Unit-Tests, Desktop-Farbflächen- und Overlay-Ausschluss-Test, CLI-Test, MCP-Test, Vitest; AK-S1…S3 |
| ✅ | **S11 Fuzzy Matching** | `~=` mit Schwellwert in Parser/Formatter/Checker/Matcher (test-first gegen `FakeTree`), OSA-Score mit Band, `FilterOp.fuzzy` + `threshold` im Modell, Tokenizer und Attribut-Panel, MCP-Syntaxreferenz | Core-, Contract-, Vitest- und Inspector-Desktop-Tests; AK-F1, AK-F2 |
| ✅ | **S12a Anker: Engine, Protokoll, CLI, Generator** | `INode`-Rechteck, Anker-Pseudos in Parser/Matcher (Abstandssortierung, Warnungen), UIA-Key `labeledby`, Generator-Schritt 4b, `selector.anchor`, `SegmentResult.anchors`, `uix validate`-Ausgabe, Tokenizer, Formular in den TestApps | Core-Tests (`FakeTree` mit Rechtecken), Driver-/CLI-Desktop-Tests, AK3-Audit; AK-A1 |
| ✅ | **S12b Anker: Inspector** | Anker im Attribut-Panel, „Pick anchor“ über `selector.anchor`, Anker-Zählung im Validate-Ergebnis | Vitest gegen `fakeDaemon`, Inspector-Desktop-Test mit Fake-Picker; AK-A2 |
| ✅ | **S13 Python-Client** | `python/` (`uix-client`, Import `uix`), Codegen in `tools/SchemaExport`, `ctypes`-Overlapped-Pipe, Autostart, typisierte Exceptions, `$/cancelRequest`, `wait_for`/`wait_for_gone`, opt-in `uix.pytest` | `unittest` gegen `TestDaemon` und TestApp (aus .NET-Tests gestartet), Contract-Test der generierten Typen; AK-P1, AK-P2 |
| ✅ | **S14 Router & Core (Phase 3)** | Tech-Wechsel in Checker/Matcher (`AttachAsync`, `CrossTech`), Namensräume, `[key]`/`FilterOp.exists`, Generator/Modell über Tech-Grenzen; `IInspectionDriver`, `RoutedElementService`, Registry `(tech, identity)` mit Freigabe, Claims, Stitching, Picker-Übergabe, `driverStatus`, `fromPoint`/`picker.start { tech }`, `alternateTechs`; Schema-Export TS + Python, MCP-Argumente | Core-Tests gegen `FakeTree` mit zwei Techs, Daemon-Tests mit Fakes, Desktop: echtes UIA + `FakeForeignDriver` auf einem HWND der WinForms-TestApp; AK-T1, AK-T2 |
| ✅ | **S15 Chromium/CDP** | `Uix.Driver.Cdp`: CDP-Client, Discovery, DOM/Shadow/Frames/OOPIF, `attr.*`, Koordinaten, Allowlist | Fake-Browser (Protokoll), Edge-Fixture (eigenes Profil, `--app`, `--remote-debugging-port=0`, Skalierung/Zoom), lokale Testseite, UIA als Vergleichswert, CLI mit Auto-Discovery; AK-C1…C3 |
| ✅ | **S16 MSAA/IA2** | `Uix.Driver.Msaa`, generischer `WorkerPool` mit STA, IA2 per `[GeneratedComInterface]`, `Uix.TestApp.Msaa` | Desktop gegen die TestApp (prozessübergreifend über `ia2comproxy.dll`); AK-M1 |
| ✅ | **S17 Java Access Bridge** | `Uix.Driver.Java` hinter `IJabApi`, Message-Loop-Thread, Claims für `SunAwt*`, DPI-Kalibrierung, Diagnosen | `FakeJab` (mit Leck-Zählung), Swing-TestApp per `javac` (übersprungen ohne JDK), `-Dsun.java2d.uiScale=1.5`; AK-J1, AK-J2 |
| ✅ | **S18 Multi-Tech-Inspector & Abschluss** | Badges, „Inspect with …“, `attr.*`/`exists` im Panel, CDP-Alternative im Generator, MCP-Hilfe, Python, Phase-3-AKs | Vitest, Inspector-Desktop, MCP- und Python-Tests; AK-X1 |
| ✅ | **S19 Sicherheit, Auto-Wait, Protokoll (Phase 4)** | `ActionPolicy` (config/CLI), `ActionGuard` (Default-Deny, Client-/Ziel-IL, `blocked`/`guarded`, Allowlist ∩ `processScope`, sensible Eingabe, Chords), `ActionAudit` mit Redaction, `ActionWaiter` + `KeyChordParser` in Core (test-first), `action.*`-DTOs, Capability `actions`, `hello.actionPolicy`, Fehlercodes -32009…-32012, Schema-Export TS + Python, `ActionService` mit `FakeActionDriver`, UIA-Zustandslesen für `dryRun`, `uix daemon --allow-actions/--allow-process/--policy/--replace/--exit-with/--pipe` | Core-, Daemon-, Contract-Tests, Desktop-`dryRun` gegen WPF; AK-G1…G3, AK-W1 (Fake) |
| ✅ | **S20 UIA-Aktionen & Win32-Input** | UIA-Patterns auf Action-Workern, `InputInjector`/`KeyboardMap`/`ForegroundControl`/`UserInputWatch`, Moduswahl, UIPI, Cursor-Restore, Flash; TestApps mit Action-Log, verzögerten/bewegten/verdeckten Elementen, PasswordBox, ComboBox, Modaldialog | Desktop (semantisch), `Category=Input` mit `UIX_TEST_INPUT=1`; AK-U1, AK-H1, AK-W1 |
| ✅ | **S21a CDP-Aktionen** | CDP-Aktionsstufe mit `CdpActionGrant` und Funktionskatalog `CdpActionFunctions`, Zustände (`visible`/`enabled`/`editable`/`sensitive`, `receivesEvents` per `DOM.getNodeForLocation`), `Input.*`, `insertText`, `selectOption`, `DOM.focus`; Action-Log in der Web-TestApp | Fake-Browser (inkl. Read-only-Beweis), Edge-Desktop mit privater Pipe; AK-C4 |
| ✅ | **S21b MSAA- und Java-Aktionen** | MSAA `accDoDefaultAction`/`accSelect`/`put_accValue` auf der STA-Lane, JAB-Aktionen hinter `IJabApi`; Action-Logs in MSAA- und Swing-TestApp | FakeJab/Desktop; AK-MS2, AK-J3 |
| ✅ | **S22 CLI, Python, MCP** | `uix click/type/send-keys/invoke/select/focus`, Python-Ergonomie und Exceptions, `uix.pytest`-Fixture, `uix mcp --allow-actions` mit `processScope` | CLI-, Python-, MCP-Tests; AK-P3, AK-MC1 |
| ✅ | **S23 Inspector-Sandbox & Abschluss** | „Test action“-Leiste mit getrennten Knöpfen „Dry run“/„Execute“, Read-only-Status, Abbruch, Pick-Sperre, Maskierung; Phase-4-NFR-Tests, Review, Doku | Vitest, Inspector-Desktop; AK-I1, AK-T3 |
| ✅ | **S24 Tree-Events & Live-Refresh (Phase 5)** | `tree.watch/unwatch`, `tree.changed`, UIA-Handler (`UiaDriver.Watch.cs`, Lane, `keepAlive`), Polling, Debouncer/Diff/Storm-Schutz, Pins, Cleanup; Capability `treeWatch`; Schema-Export TS + Python, `UixClient.TreeChanged`; Inspector „Live refresh“ | Daemon-Tests mit Fake-Quelle und manueller Uhr, Desktop gegen dynamische TestApp-Bereiche, Vitest, Inspector-Desktop; AK-E1…E4 |
| ✅ | **S25 OCR-Treiber** | `Uix.Driver.Ocr` mit WinRT-ABI-Interop, `IOcrEngine`/`FakeOcrEngine`, Attach an UIA-Elemente mit Rechteck, `region/line/word`, Cache, Kacheln, Sichtbarkeit, Generator-Profil, Hardware-Aktionen, `guarded` RDP/VM-Clients; Canvas-Fläche in der TestApp | Fake-Tests, IID-Contract-Test, Desktop gegen die Canvas-Fläche, `Category=Input`-Klick; AK-O1…O5 |
| ✅ | **S26 LLM-Snapshot & Set-of-Mark** | `page.snapshot`, `page.annotatedScreenshot`, interaktive Rollen pro Treiber, Verdichtung, Textformat, Ziffernschrift, CLI `uix snapshot`/`screenshot --annotate`, Python, MCP-Tools 13/14 mit Phase-5-Baseline | Core-/Daemon-Tests, Pixeltests, MCP-Snapshot- und Präfix-Test, Desktop multi-tech; AK-V1…V4 |
| ✅ | **S27 Recorder & Code-Export** | `recorder.*`, `code.export`, Recorder-Hooks, Bündelung, Zielauflösung, Datenschutz, `● REC`, `Uix.Core/Codegen` (Python/C#/PowerShell), ergonomische Überladungen in `Uix.Client`, Recorder-Ansicht im Inspector; Probe P-R1 vorab | Fake-Hooks, Codegen-Snapshots + Ausführung, Inspector, `Category=Input` mit markierter Eingabe; AK-R1…R5, AK-T4 |
| ✅ | **S28 Browser-Extension lesend (Phase 6)** | `Uix.NativeHost` (+ `uix native-host`), `uix ext install/uninstall/status` (HKCU, App-Hive-Tests), Bridge-DTOs + `SchemaExport`, MV3-Extension `src/browser-extension` (Service Worker, Content-Scripts, Shadow-DOM, Frames/OOPIF, Popup, Test-Build), `Uix.Driver.Web` + Web-Bridge + Claims/Stitching, Koordinaten, `driverStatus`; Probes P-W1…P-W5 vorab | Host-Fuzzing, App-Hive, Vitest, Playwright-Chromium mit Test-Bridge gegen die Web-TestApp, CDP/UIA als Vergleich; AK-W1…W5 |
| ✅ | **S29a `web::`-Aktionen** | `dom.state` + `act.*` in der Extension (Gate `daemon.hello.actions`, Frame-Prüfung per `webNavigation`, Einmal-Token-Handshake), `WebActionableDriver`/`WebActionExecutor`, `web` in `ActionPolicy.techs` mit Pflicht-`allowedOrigins` (Top-Level + Frame), `SyntheticEvents`, `sendKeys` nur Hardware | Fake-Extension (Read-only-Beweis, Origins, TOCTOU, Fehlerabbildung), Vitest (Handshake-Spoofing, Gate), Playwright-Chromium und Edge **ohne** Debug-Port mit Test-Bridge gegen `actions.html`; AK-W6 (Hardware-`sendKeys` als `Category=Input` offen) |
| ✅ | **S29b `web::`-Integration** | Snapshot/Set-of-Mark (`WebDriver.GetSnapshotAsync`, nie Werte, Shadow-Inhalt auch für CDP), Recorder (`web::`-Selektor, Geheimfeld-Prüfung über `web`), Inspector (Badge, Hinweise, `SyntheticEvents`), Popup-Status (`host.daemonClosed`), CLI (`--pipe` für validate/generate, Techs in `uix status`), Python, MCP-Baseline | Fake-Extension (`WebSnapshotDaemonTests`, `WebRecorderDaemonTests`), Vitest, Edge **ohne** Debug-Port mit `uix.exe`/Python/`uix mcp` (`WebSnapshotDesktopTests`); AK-W7 |
| ✅ | **S30a SAP lesend** | `Uix.Driver.Sap` (`ISapGuiApi` mit rohem `IDispatch` und DISPID-Cache, ROT, `WorkerPool<SapContext>` mit STA-Lane pro SAP-Prozess, `WM_NULL` + `Busy` vor jedem Aufruf), Lese-Allowlist + Verbotsliste, Vokabular, Identität mit Bildschirm, Tabellen/Grids ohne Scrollen, Passwort nie gelesen, Generator, Snapshot, Diagnosen ohne COM; `SapInspectionDriver` (Claim `supplement` ohne Stitching), Inspector-Badge/-Hinweis; Test-COM-App `Uix.TestApp.Sap`; Probe P-S1 vorab | `FakeSapGuiApi` (Zähler: 0 COM-Aufrufe ohne `sap::`), Router-Tests, Test-COM-App über die ROT (prozessübergreifend, Hänger, Busy, Kalibrierung), `uix.exe` mit `UIX_SAP_TEST_ROT`; AK-S1…S3 |
| ✅ | **S30b SAP-Aktionen & Abschluss** | Aktionen hinter dem Guard (`sap` in `ActionPolicy.techs`, `guarded` `saplogon.exe`/`saplgpad.exe`, `actions.sap.allowOkCode`, `ActionDenied okCodeNotAllowed`), `SapActionGrant`, 1 s → `dispatched` + `TargetBusy`, Passwort-Redaction; Python/MCP-Prüfung, manueller Prüfplan, Phase-6-Abschluss | `FakeSapGuiApi`, Test-COM-App mit Action-Log; AK-S4, AK-S5 |
| ✅ | **S31 Release 1.0 (Abschluss)** | `SPEC.md` v1.0 (verlustfrei konsolidiert, Teil-Specs nach `docs/archive/`, Anhang A alt → neu), `README.md` (Deutsch, mit Badges), `LICENSE` (MIT), `THIRD-PARTY-NOTICES.md` (`tools/third_party.py`), `SECURITY.md`, `CONTRIBUTING.md`, `CHANGELOG.md`; Version `1.0.0-rc.1` zentral (`tools/version.ps1`); `tools/package.ps1` + `tools/smoke-release.ps1` → `artifacts/release/`; CI- und Release-Workflow | Smoke-Tests gegen die gepackten Artefakte, CI-Befehle lokal, Link-Prüfung, Review-Agent |

### Plan Phase 2 (Stand 2026-11-29)
- **Was:** `docs/archive/SPEC-PHASE2.md` (verbindlich). Reihenfolge S10 → S11 → S12a → S12b → S13; das Python-Paket kommt zuletzt, damit die
  generierten Typen alle neuen DTOs enthalten. UIA-Events/Auto-Refresh sind bewusst verschoben.
- **Leitplanken:** `protocolVersion` bleibt 1, neue Funktionen als Capabilities (`screenshot`, `fuzzy`, `spatial`); Clients tolerieren
  unbekannte Enum-Werte und Diagnose-Codes. Fuzzy und Anker liegen treiberneutral in `Uix.Core` (Invarianten 1/2); `labeledby` ist
  UIA-Vokabular. Der manuelle Endtest des Users findet gesammelt am Ende von Phase 2 statt (zusammen mit dem offenen Endtest von Phase 1).

### Plan Phase 3 (Stand 2026-12-01)
- **Was:** `docs/archive/SPEC-PHASE3.md` (verbindlich). Reihenfolge S14 → S15 → S16 → S17 → S18; vor S14 zwei Wegwerf-Probes im Scratchpad
  (JAB-Threading/Hänger, CDP-OOPIF-Koordinaten), Ergebnisse in §14.3.
- **Leitplanken:** `protocolVersion` bleibt 1 (additiv, Capability `multitech`, `driverStatus`). Selektoren ohne `tech::` bleiben
  reines UIA. Keine neuen NuGet-Abhängigkeiten (CDP über .NET-Bordmittel, COM-Source-Generator, JAB per `NativeLibrary`). Uix startet
  oder konfiguriert nie Browser/JVMs; Tests aktivieren die Access Bridge pro JVM (System-Property), nie per `jabswitch`. Der manuelle
  Endtest von Phase 1–3 findet gesammelt am Ende statt.

### Plan Phase 4 (Stand 2026-12-03)
- **Was:** `docs/archive/SPEC-PHASE4.md` (verbindlich). Reihenfolge S19 → S20 → S21a (CDP) → S21b (MSAA + Java) → S22 → S23; vor S19 die Wegwerf-Probes
  P1–P5 im Scratchpad (Ergebnisse §15.1).
- **Leitplanken:** `protocolVersion` bleibt 1 (Capability `actions`, `hello.actionPolicy`, Fehlercodes -32009…-32012). Default-Deny:
  Autostart und Standard-Daemon bleiben read-only, die Policy steht nur beim Start fest. Höchstens eine Ausführung pro Aufruf, nie bei
  Mehrdeutigkeit. Kein getippter Text in Logs/Fehlern. Hardware-Input-Tests nur mit `UIX_TEST_INPUT=1` und Ankündigung; Daemons mit
  Aktionen in Tests nur auf privater Pipe mit `--exit-with`. Keine neuen NuGet-Abhängigkeiten.

### Plan Phase 5 (Stand 2026-12-04)
- **Was:** `docs/archive/SPEC-PHASE5.md` (verbindlich). Reihenfolge S24 → S25 → S26 → S27; vor S24/S25 die Wegwerf-Probes P-E1 (UIA-Events) und
  P-O1 (WinRT-ABI ohne TFM), vor S27 P-R1 (Fokus-Latenz, Hooks und elevated Fenster, `ToUnicodeEx`); Ergebnisse in §16.1.
- **Leitplanken:** `protocolVersion` bleibt 1 (Capabilities `treeWatch`, `snapshot`, `recorder`; Treiber `ocr`). Keine neuen
  NuGet-Abhängigkeiten und kein Windows-SDK-TFM (D1: eigene WinRT-ABI-Interop; kippt P-O1 das, erst Rückfrage beim User). OCR nur
  explizit (`ocr::`, `tech: "ocr"`). Recorder nur Aufnahme + Code-Export, Text aus dem Feldwert, nie in Logs. MCP: 14 Lese-Tools, die
  ersten 12 byte-gleich zu Phase 3; kein Recorder/Watch über MCP. Lokal ist nur die OCR-Sprache `de-DE` installiert (Tests mit
  lateinischer Schrift, ohne Sprache übersprungen).

### Plan Phase 6 (Stand 2026-12-05)
- **Was:** `docs/archive/SPEC-PHASE6.md` (verbindlich, Entscheidungen E1–E12 mit dem User abgestimmt). Reihenfolge S28 → S29a → S29b → S30
  (ggf. S30a/S30b); vor S28 die Wegwerf-Probes P-W1…P-W5, vor S30 P-S1 (Ergebnisse §17.1). Stopp-Regel: Kippt eine Probe eine
  Kernentscheidung (Laden der Extension, Koordinaten, Reconnect, Framing), erst Rücksprache mit dem User.
- **Leitplanken:** `protocolVersion` 1, keine neue Client-Methode; Bridge intern mit eigener Version und eigener Pipe. MCP-Baseline
  unverändert. Registry nur über `uix ext install` (HKCU), Tests im App-Hive (`RegLoadAppKey`), echte HKCU-Schreibvorgänge nur opt-in
  (`UIX_TEST_REGISTRY=1`). Test-Browser ist Playwright-Chromium (Skip ohne). Neue Dev-Abhängigkeit nur `@types/chrome` (MIT). SAP
  clean-room ohne SAP-Binaries, nur explizit, `guarded`.

### Übergabe (Stand nach S31 · Release 1.0.0-rc.1 · 2026-12-09)
- **Stand:** S31 ist fertig und in zwei Commits übergeben: S31a (Spezifikation und Open-Source-Doku) und S31b (Versionierung,
  Packaging, CI). Es gibt keine neue Funktion und keine Protokoll- oder MCP-Änderung (`protocolVersion` 1, `tools/list` byte-gleich zu
  `*.phase5.json`). **Phase 1–6 sind damit automatisiert abgeschlossen.** Offen ist nur noch der manuelle Gesamt-Endtest gegen
  `artifacts/release/` (`docs/manual-tests.md`, Abschnitt „Release-Endtest“). Danach folgt der Tag `v1.0.0` (bzw. erst `1.0.0-rc.2`).
- **Spezifikation:**
  - `SPEC.md` v1.0 entstand per Skript aus `SPEC.md` v0.8 und `docs/archive/SPEC-PHASE2..6.md`, Abschnitt für Abschnitt wörtlich. Abschnittsverweise
    wurden automatisch umnummeriert, mehrdeutige „SPEC §x“ in ARCHITECTURE/manual-tests von Hand.
  - Neu geschrieben sind nur die Übersichten (§1.3, §2.1, §4.6, §5.15, §6.5/§6.6, §7.6.1, §7.8, §7.9, §8.1, §11.10, §16.8, §17.5, §18.7,
    §19, §20.1) und Anhang A/B.
  - Geprüft: Jede Textzeile der Vorgänger steht (bis auf die Verweisnummern) im Ergebnis.
  - Die meistzitierten Nummern blieben stabil (§3, §5.1–§5.6, §6.1–§6.4, §7.1–§7.3).
  - Code-Kommentare zitieren weiter `SPEC-PHASEn §x`: Das meint die unveränderte Archivdatei, Anhang A nennt den neuen Ort.
    Ausnahme: Der Contract-Test `ActionPolicyTests.Protected_process_lists_match_the_specification` liest jetzt `SPEC.md` §11.5.
- **Version:**
  - Einzige Quelle ist `<Version>` in `Directory.Build.props`. `tools/version.ps1 -Check|-Set` spiegelt sie nach `pyproject.toml` und
    `uix.__version__` (PEP 440 `1.0.0rc1`, daher heißen Wheel und sdist `uix_client-1.0.0rc1-…`), nach beide `package.json` samt Lockfile
    und ins Extension-Manifest (`version` `1.0.0` + `version_name`, erzeugt von `scripts/manifest.mjs`).
  - Die Extension meldet `version_name` in `ext.hello` und zeigt ihn im Popup.
- **Packaging:**
  - `tools/package.ps1` publiziert `uix`, `Uix.Inspector` und `Uix.NativeHost` als Release, framework-abhängig und `win-x64`, in einen
    Ordner (`-SelfContained` optional) mit `-p:SkipMcpMirror=true`; `artifacts/mcp` bleibt unberührt.
  - Der Inspector bekommt `wwwroot/` beim Publish über das neue Target `PublishInspectorWeb`.
  - Ins Paket kommen außerdem `extension/` (Prod-Bundle), `LICENSE`, die Notices und die README, ohne `.pdb`/`.xml`. Daneben entstehen
    das Extension-Zip, Wheel und sdist (gebaut aus einer Kopie von `python/`, `python/LICENSE` ist eine Kopie von `LICENSE`) und
    `SHA256SUMS.txt`.
  - `tools/smoke-release.ps1` prüft die gepackten Artefakte in einem Temp-Ordner:
    - `--version`/`--help`/`status` auf privater Pipe;
    - Native Host verweigert fremde Origins;
    - `uix ext install/status/uninstall` im App-Hive, findet den Host im Release-Ordner;
    - Inspector-Assets;
    - Manifeste ohne Test-/WebSocket-Code;
    - Wheel in frischem venv.
  - `uix ext install` nennt jetzt den mitgelieferten `extension/`-Ordner, falls vorhanden.
- **CI:**
  - `ci.yml` läuft auf `windows-latest`: Release-Build, `SchemaExport --check`, Versions- und Lizenzprüfung, Web/Extension, Python sowie
    .NET ohne `Category=Desktop|Input|Registry`. Dafür trägt `RegistryOptInTests` jetzt den Trait `Category=Registry`.
  - Danach Packaging mit Smoke-Tests und Upload.
  - `release.yml` (Tags `v*`) ruft `ci.yml` auf, prüft „Tag = Version“ und die Prüfsummen und legt mit `GITHUB_TOKEN` ein
    **Entwurfs**-Release an.
  - Alle CI-Befehle liefen lokal; der .NET-Lauf war 4× in Folge grün mit 1870 Tests.
  - Dabei fielen drei lastabhängige Tests auf und sind jetzt ohne Wanduhr-Rennen:
    - `HardwareExecutorTests.A_window_that_comes_to_the_front_*` zählt Abfragen statt 30 ms.
    - `WorkerPoolTests.Stuck_worker_*` hat eine Warm-up-Lane und 300 ms.
    - `OcrPipelineTests.Jobs_queued_before_the_shutdown_*` nutzt ein Start-Signal und wartet auf den begonnenen Shutdown.
  - `WebViewBridgeHostTests.A_new_connect_replaces_the_old_session` scheiterte zweimal unter Volllast (`connectFailed`): Der Daemon
    bietet immer nur eine wartende Pipe-Instanz an, der zweite Connect lief in den 300-ms-Timeout. Der Connector des `TestDaemon`
    wartet jetzt 5 s (Produktwert unverändert).
  - Erste Läufe auf GitHub: Das neuere SDK (10.0.405 per `rollForward`) meldete zwei ungenutzte `using`s, danach rissen zwei
    Zeitbudgets auf dem Hosted Runner, weil mehrere Testmodule gleichzeitig liefen. Die fünf reinen Laufzeit-Budgets tragen jetzt
    `Category=Performance` und laufen in der CI in einem eigenen Schritt, mit unveränderten Budgets. Auch der Unit-Schritt führt die Testmodule dort nacheinander aus.
  - Dabei gefunden: ein echter Fehler im Nachrichtenweg (seit S1). StreamJsonRpc las Parameter aus einem schon zurückgegebenen Puffer,
    unter Last also auch aus einer anderen Nachricht. Behoben in `UixWire` (`OwnedBufferFormatter`), Regressionstest
    `WireBufferLifetimeTests`; 240 Stressläufe von `Uix.Driver.Sap.Tests` danach ohne Fehler (vorher 1 von 120).
- **Review (Sub-Agent):** 3 mittlere und 11 kleine Befunde, alle behoben:
  - §1.3 widersprach der Roadmap;
  - eine verdrehte Bereichsangabe;
  - `version.ps1 -Set` scheiterte an alten Extension-Manifesten (jetzt `-SkipBuildOutputs`);
  - `-OutDir` nur noch `artifacts/release` oder Temp;
  - Source-Maps des Inspectors aus dem Paket entfernt;
  - schneller Tag-Check vor dem CI-Lauf in `release.yml`;
  - Doku-Details (Node ≥ 22.12, Chromium nur mit `--browser`, Python-Picker).
  Verlustfreiheit per Zeilenvergleich und 94 Verweise per Skript bestätigt, keine Lecks in Paket oder Workflows.
- **Offen:**
  - manueller Endtest (inkl. Screenshots für die README-Platzhalter);
  - danach `CHANGELOG.md` „Unreleased“ füllen, `tools/version.ps1 -Set 1.0.0`, Tag `v1.0.0` und das Entwurfs-Release veröffentlichen;
  - Veröffentlichung in Registries (PyPI, Web Store) ist bewusst nicht Teil von 1.0.

### Übergabe (Test-Härtung vor dem Endtest · 2026-12-09)
- **Stand:** Härtungsrunde ohne neue Funktionen und ohne Änderung an `SPEC.md`/Protokoll. Alle vier Punkte erledigt; Budgets und
  Test-Sicherheitsregeln unverändert.
- **Snapshot-NFR (`CliSnapshotDesktopTests.NFR_snapshot…`, rot seit S29b):** Ursache war der Treiber, nicht die Messmethode (die misst
  `durationMs` des Daemons, verwirft den ersten Aufruf und nimmt den Median aus drei Messungen). Der eine `Subtree`-`CacheRequest` las
  alle ~1070 Knoten der WPF-TestApp mit 23 Properties, auch die ~495 Listenzeilen außerhalb des sichtbaren Bereichs, die die Verdichtung
  ohnehin verwirft. Jetzt läuft ohne `includeOffscreen` ein gestufter Gang (`UiaDriver.PrunedSnapshot`, Details und Messwerte in §16.4):
  ~330 statt 1250–1700 ms, NFR 5× hintereinander grün, `UiaSnapshotDesktopTests` sichert ab, dass derselbe verdichtete Text herauskommt.
- **PNG-Budget-Wackler (`PngEncoderTests.Full_hd_*`, seit S10):** Es gab zwei Ursachen. Erstens wurde unter der Last des Parallellaufs nur
  einmal gemessen. Zweitens war der Hot Path skalar und lief beim ersten Aufruf als Tier-0-Code. Filter und Score laufen jetzt mit
  `Vector128` und `AggressiveOptimization` (bytegleich, §12): Full HD 90 → 45 ms. Der Test misst nach einem Warm-up mit voller Größe
  das Beste aus drei Läufen, das Budget bleibt 250 ms. Ebenso der Set-of-Mark-Test (Canvas-Allokation aus der Messung genommen,
  50 ms). Im wiederholten Parallellauf wackelten noch zwei weitere Tests:
  - `FuzzySimilarityTests.Ten_thousand_*` misst sequenziell ~30 ms. Unter Volllast waren alle drei Messungen gestreckt. Jetzt zählt das
    Beste aus bis zu fünf Läufen (Abbruch beim ersten im Budget), das Budget bleibt 100 ms.
  - `ActionWaiterTests.A_target_that_hangs_after_an_earlier_round_*` mit echter Uhr: Bei 600 ms blieben nach einer verzögerten ersten
    Runde weniger als die 300 ms Hänger-Schwelle übrig. Damit griff die Regel des Nachbartests („kurzer Rest behält den Grund“). Jetzt
    sind es 2 s Gesamtfrist, die geprüfte Regel ist unverändert.
- **Exit-Hänger der Testhosts („Offen nach S8“ (2), S28/S29a/S29b):** trotz gezielter Suche **nicht reproduziert**:
  - 18 Läufe von `Uix.Driver.Cdp.Tests`;
  - 30 Läufe eines Reproduzierers mit UIA-Workern, auch mit abgebrochenem Worker in einer hängenden App;
  - zwei komplette Desktop-Läufe unter einem Wächter, der jeden beendeten, aber noch rechnenden `Uix.*`-Prozess sofort per Dump und
    Stacks (dbghelp) festhalten sollte. Kein Treffer.

  Das Audit fand drei Wege, auf denen beim Prozessende UIA-Threads mitten in einem Aufruf stecken konnten:
  1. `WorkerDispatcher.WaitForExit` wartete nur auf den aktuellen Worker, nie auf abgebrochene. Jetzt joint es auch die abgebrochenen
     (innerhalb derselben Frist), sobald deren Aufruf zurückkehrt. Sie geben ihren Kontext dann selbst frei.
     Test: `WorkerDispatcherTests.Wait_for_exit_also_joins_abandoned_workers_*`.
  2. `EdgeFixture` entsorgte den UIA-Treiber vor Edge (UIA-Worker steckten dann noch in Aufrufen an Edge). Jetzt wird zuerst Edge
     beendet, wie in `ExtensionFixture`.
  3. Der neue `UiaSnapshotDesktopTests` entsorgte seinen Treiber nicht.

  Als Netz enden alle Testhosts, die `tests/Shared/**` einbinden, jetzt wie `uix daemon` seit S8 (`tests/Shared/TestHostExit.cs`):
  `ProcessExit` → `ProcessExit.TerminateCurrent(Environment.ExitCode)`, also erst nachdem MTP bzw. xUnit alles gemeldet und `Main`
  verlassen haben. Weder MTP noch xUnit hängen sich an `ProcessExit`. `TestHostExitTests` prüft, dass ein echter Testhost sofort endet,
  seinen Exit-Code behält und seine Ausgabe geschrieben hat. Mit `UIX_TEST_NORMAL_EXIT=1` gibt es den normalen Exit, zum Nachstellen.
  Nebenwirkungen:
  - `WorkerPool.Dispose` wartet jetzt bei einem Worker, der noch in einer weiter hängenden App steckt, die volle `ShutdownJoin` (2 s).
    Danach beendet sich der Daemon wie bisher hart.
  - Später registrierte `ProcessExit`-Handler (z. B. Coverage-Sammler) laufen in Testhosts nur noch mit `UIX_TEST_NORMAL_EXIT=1`.

  Die eigentliche Ursache im DLL-Detach bleibt ungeklärt. Wer den Hänger wieder sieht: mit `UIX_TEST_NORMAL_EXIT=1` laufen lassen und
  den rechnenden Prozess dumpen, bevor man ihn per CIM beendet.
- **Opt-in-Test Hardware-`sendKeys` über `web::`:** `WebHardwareInputDesktopTests` (`Category=Desktop` + `Input`, nur mit
  `UIX_TEST_INPUT=1`, sonst übersprungen) läuft über eine eigene Fixture `ExtensionEdgeHardwareFixture`: privates Edge ohne DevTools,
  In-Process-Daemon mit Hardware, Allowlist = voller Pfad von `msedge.exe`, `techs: ["web"]`, `allowedOrigins` = Test-Server. Geprüft
  werden `sendKeys` (`End Left Shift+Home Escape` → `sendInput.keys`, Tasten im Seiten-Log als DOM-Namen), Hardware-Klick ohne
  `SyntheticEvents`, Hardware-Tippen mit Umlauten und ein Passwortfeld (`sensitiveTarget`, nichts im Audit). Jeder Test endet mit
  „ungestört, keine Taste gedrückt, Cursor unverändert“.
- **Opt-in-Lauf `UIX_TEST_INPUT=1` (mit Freigabe des Users): 8/8 grün** – `CliHardwareInputTests` 5/5, `WebHardwareInputDesktopTests`
  2/2, `RecorderHookInputTests` 1/1. Auf dem Weg dahin:
  - Der Web-`sendKeys`-Test scheiterte zuerst an „Unknown key 'ArrowLeft'“: Uix-Tastennamen sind `Left`/`Right`…, die Seite loggt die
    DOM-Namen (`ArrowLeft`). Der Testfehler ist behoben, das Produkt blieb unverändert.
  - `AK_H1_clicks…` verlor in zwei Läufen je einen injizierten Klick: einmal den Doppelklick, einmal den Mittelklick mit Alt. Uix meldete
    beide als gesendet, ohne Warnung. Ein Zusammenfallen mit dem vorherigen Klick ist ausgeschlossen: 75 px Abstand > 4 px Doppelklick-
    Rechteck, WPF zählt nur dieselbe Taste weiter, Doppelklick-Zeit 500 ms. Die Klicks stehen im selben `SendInput`-Batch wie die
    Bewegung, der Cursor-Restore ist ein späterer, eigener Batch.
  - Die Diagnose ist jetzt eingebaut. Danach lief der Test 4× hintereinander grün (3 Einzelläufe plus der Gesamtlauf), mit laufendem
    Logitech G HUB und SteelSeries GG. Der Verlust kam nicht wieder, die Ursache ist **nicht belegt**. Verdächtig bleiben Low-Level-Hooks
    dieser Maus-Software.
  - Die Diagnose bei einem erneuten Verlust:
    - Der Fehlertext liest erst beim Timeout aus (`Wait.UntilAsync` mit `Func<string>`, auch `ActionLogFile.WaitForAsync`).
    - Er zeigt Ergebnis und Ziel der Aktion.
    - Er zeigt die `hardware click …`-/`cursor restored …`-Zeilen des Daemons, mit `Environment.TickCount` vor und nach dem Batch.
    - Er zeigt das Eingabe-Log der WPF-TestApp (`--input-log PFAD`, `InputDiagnostics`) auf derselben Uhr:
      - die Maus- und Tastennachrichten aus der Queue mit `msg.time`;
      - Aktivierung, Capture und Menü-Modus aus der Fensterprozedur;
      - die WPF-Mausereignisse auf Fensterebene, auch behandelte.
    - Fehlt der Klick im Eingabe-Log ganz, erreichte er den Thread nie (Gegenprobe ohne G HUB/SteelSeries). Steht er dort, aber nicht im
      Action-Log, liegt es in WPF bzw. an der Auswertung.
- **Tests (ohne `UIX_TEST_INPUT`/`UIX_TEST_REGISTRY`):** Build 0 Warnungen, `SchemaExport --check` aktuell, Inspector-Web lint/Vitest 333,
  Extension lint/Vitest 46. Unit/Contract komplett parallel 1872/1872 grün (vor den letzten
  Änderungen 3 weitere Parallelläufe 1869/1869 grün). Desktop/CLI komplett seriell 368 Tests, 0 Fehler, 13 Skips (7 Hardware-Input, 6
  „anderes Fenster verdeckt Edge/Test-Browser“), 15:22 min, alle Testhosts sofort beendet.
- **Offen:** der manuelle Endtest Phase 1–6, S31. Beobachten: ob `AK_H1_clicks…` wieder einen Klick verliert; dann das Eingabe-Log aus
  der Fehlermeldung auswerten.

### Übergabe (Stand nach S30b · Phase 6 automatisiert fertig · 2026-12-09)
- **Stand:** Phase 6 ist automatisiert fertig: S28, S29a, S29b, S30a und S30b umgesetzt (AK-W1…W7, AK-S1…S4; AK-S5 = manueller Prüfplan
  auf einer SAP-Workstation). S30b: SAP-Aktionen hinter dem Guard – Details, Entscheidungen, Review-Befunde und Tests in §17.6.
  Client-Protokoll unverändert (`protocolVersion` 1, kein DTO geändert; neuer `reason` `okCodeNotAllowed` und `method`s `sap.*` sind
  Strings); `SchemaExport --check` aktuell; MCP `tools/list`/`instructions` byte-gleich zu `*.phase5.json`; `SPEC.md` unverändert.
- **Tests (seriell, ohne `UIX_TEST_INPUT`/`UIX_TEST_REGISTRY`):** Build 0 Warnungen; Unit/Contract grün (1 Skip = Registry-Opt-in);
  Desktop/CLI vollständig: alles grün außer dem bekannten `CliSnapshotDesktopTests.NFR_snapshot…` (seit S29b) und Skips für
  Hardware-Input/verdeckte Fenster; im Gesamtlauf scheiterte einmal die Fixture der `WebActionChromiumDesktopTests` (Rennen beim ersten
  `page`-Target, behoben, Klasse danach 7/7, `Uix.Driver.Web.Tests` Desktop 34/34). SAP 83/83 (inkl. Test-COM-App), `CliSapDesktopTests`
  + `CliSapActionDesktopTests` 7/7; Inspector-Web lint/Vitest 333/Build, Extension lint/Vitest 46/Build.
- **Wichtige Entscheidungen:** `sendKeys` geht von jedem SAP-Element an dessen `wnd[n]` (Fenster-Objekte sind in Selektoren
  transparent); Table-Control-Zellen über `GetCell` (ohne Scrollen), Table-Control-Zeilen ohne semantische Auswahl; ohne
  `allowOkCode` für `sap` nur eine Taste pro `sendKeys` und kein Text mit Tab/Zeilenumbruch; `sapgui.exe` zusätzlich `guarded`; der
  Recorder bleibt UIA-only (SAP Logon `guarded` → Text redigiert).
- **Offen:** manueller Endtest Phase 1–6 (inkl. S30a-01…13, S30b-01…15, „Schnelldurchlauf Phase 6“, SAP-Workstation: ROT-Name,
  `ScreenLeft/Top` physisch oder logisch, `sapgui.exe`), Opt-in-Lauf `UIX_TEST_INPUT=1` (Hardware-`sendKeys` über `web::`), das rote
  NFR `CliSnapshotDesktopTests.NFR_snapshot…`, Ursache des Exit-Hängers von Testprozessen.
- **Ausblick S31:** `docs/archive/SPEC-PHASE2..6.md` in `SPEC.md` übernehmen (Protokoll-Tabelle, Fehler-`reason`s inkl. `okCodeNotAllowed`,
  `guarded`-Liste), README, Befunde des Endtests einarbeiten.

### Übergabe (Stand nach S30a · 2026-12-09)
- **Stand:** Phase 6 läuft. P-S1 ist ausgewertet (§17.1, Strategie hält) und S30a (SAP GUI Scripting `sap::` lesend; AK-S1…S3) ist
  umgesetzt – Details, Entscheidungen und Tests in §17.5. Client-Protokoll unverändert (`protocolVersion` 1, Tech `sap` nur als neuer
  Wert in `drivers`/`driverStatus`/`tech`); MCP unverändert (`*.phase5.json`).
- **Tests:** Build 0 Warnungen, `SchemaExport --check` aktuell, Inspector-Web lint/Vitest 332/Build; Unit/Contract seriell 1797 grün
  (1 Skip = Registry-Opt-in; parallel scheitert gelegentlich der Zeitbudget-Test `SetOfMarkRendererTests…few_milliseconds`, seriell
  grün); Desktop/CLI seriell ohne `UIX_TEST_INPUT`/`UIX_TEST_REGISTRY`: 360 (353 grün, 6 Skips = Hardware-Input/AK-R1 live, 1 rot =
  das bekannte `CliSnapshotDesktopTests.NFR_snapshot…`, siehe S29b).
- **Wichtige Entscheidungen:** Lese-Allowlist und Verbotsliste in `SapMembers`, Zugriff nur über `SapCall` (Aktionen nur mit
  `SapActionGrant`, in S30a ungenutzt). `WM_NULL` vor jeder Lane, `Busy` vor jedem Sitzungszugriff. Fenster-Objekte sind
  transparente Einstiegswurzeln. `DisabledByServer` → `PartialResult` (wie `web` `SPEC.md` §8.6.3.3; `SPEC.md` §8.7.7 angeglichen – vorher stand dort
  `NoForeignContent`). Testprofil `UIX_SAP_TEST_ROT` statt Registry. Fix im `WorkerDispatcher`: selbst geworfene
  `TimeoutException`s behalten Typ und Meldung.
- **Nächster Schritt S30b (`SPEC.md` §8.7.8, Invariante 26):** `sap` in `ActionPolicy.KnownTechs`, `saplogon.exe`/`saplgpad.exe`
  `guarded`, Policy `actions.sap.allowOkCode` + `ActionDenied okCodeNotAllowed` (Invariante 11: DTO → `SchemaExport` → `SPEC.md`-
  Tabelle → Contract-Snapshots), `SapActionableDriver`/`SapActionExecutor` über `WorkerPool.InvokeActionAsync` mit `SapActionGrant`
  (`press`, `Text`, `Selected`, `Key`, `Select`, `SetFocus`, `SetCurrentCell`/`SelectedRows`, `SendVKey` nur benannte Tasten), 1 s →
  `dispatched` + `TargetBusy` (die Test-COM-App hat `btnUIX-SLOW`/`--slow-ms`, das Modell sollte dabei `Busy` setzen), Passwort nur mit
  `sensitiveInput: allow` und redigiert; Recorder-Einstufung für `sap`; Python/MCP-Checks; Prüfplan S30b; Abschluss-Review Phase 6.
- **Offen:** wie nach S29b (manueller Endtest Phase 1–6 inkl. S30a-01…13, `Category=Input`-E2E für `web::`, Ursache des Exit-Hängers
  von Testprozessen), S30b, S31.

### Übergabe (Stand nach S29b · 2026-12-08)
- **Stand:** Phase 6 läuft. S28, S29a und S29b (`web::`-Integration in Snapshot, Set-of-Mark, Recorder, Inspector, Popup, CLI, Python,
  MCP; AK-W7) sind umgesetzt – Details, Entscheidungen und Tests in §17.4. Client-Protokoll unverändert (`protocolVersion` 1, keine
  neue Methode, `uix validate`/`generate` nur um `--pipe` ergänzt); Bridge intern erweitert (`host.daemonClosed`, `BridgeNode.checked/
  selected`, `bridgeVersion` bleibt 1). MCP unverändert (`*.phase5.json`, 14 Lese-Tools; `uix_tree_roots` zeigt `web` in `Drivers:`).
- **Tests:** Build 0 Warnungen, `SchemaExport --check` aktuell, Extension lint/Vitest 46, Inspector-Web lint/Vitest 330/Build;
  Unit/Contract 1768 (1 Skip = Registry-Opt-in; unter Parallel-Last scheitert gelegentlich ein Zeitbudget-Test aus
  `Uix.Platform.Windows`, einzeln grün, unberührt); Desktop/CLI nacheinander ohne `UIX_TEST_INPUT`/`UIX_TEST_REGISTRY`: 349 (340 grün, 6 Skips = Hardware-Input/AK-R1 live,
  3 rot: zwei MSAA-Aktionstests mit 1–3-s-Fenstern direkt nach einem CDP-Testhost im bekannten UIA-Detach-Hänger – einzeln grün, S29b
  berührt MSAA nicht – und das NFR unten). `Uix.Driver.Web.Tests` komplett grün (Unit 69, Desktop inkl. `WebSnapshotDesktopTests` 8). `CliSnapshotDesktopTests.NFR_snapshot…`
  (Median ~1,25 s) scheitert auf dieser Maschine auch auf dem S29a-Stand (per Worktree gemessen) – keine Regression.
- **Wichtige Entscheidungen:** Schatten-Wurzeln übernehmen im Snapshot den Offscreen-Zustand ihres Hosts (Web **und** CDP; vorher
  verwarf die Verdichtung allen Shadow-Inhalt). Der Recorder bevorzugt `cdp::`, sonst `web::` (geparstes Ziel-Segment) und stuft
  Chromium-Inhalt über beide Web-Treiber ein; antwortet ein bereiter Web-Treiber nicht, ist das Ziel `unclassified` (fail closed).
  Dafür lässt `WebDriver.FromPointAsync` Zeitüberschreitungen durch (wie CDP); nur geschlossene Bridge/Fehlerantwort = „nichts da“.
  Textarea-Text verlässt die Seite nie (Content-Script). Popup: `host.daemonClosed` vom Host, `daemonEpoch` gegen späte Antworten an
  einen neuen Daemon, `host.*` vom Daemon verwirft der Host.
- **Nächster Schritt S30 (SAP GUI Scripting `sap::`, `SPEC.md` §8.7, §6.7.4, §17.4, Invariante 26):** zuerst Probe **P-S1** (ohne SAP GUI auf
  diesem Rechner: ROT-Zugriff, `IDispatch`-Aufrufe über `GetIDsOfNames`/`Invoke` gegen eine eigene Test-COM-App, STA-Lane mit Pump,
  Ergebnis in §17.5). Dann `Uix.Driver.Sap`: `ISapGuiApi` (rohes `IDispatch`, kein Interop-Assembly von SAP), `GetObject("SAPGUI")`
  über die ROT, Aufrufe und Freigaben nur auf der STA-Lane des SAP-Prozesses (`WorkerPool`), feste Member-Allowlist lesend bzw. für
  Aktionen (nie `StartTransaction`, `SendCommand`, Sitzungen/Verbindungen öffnen/schließen, Recording), `password-field` nie lesen;
  nur explizit (`sap::`, `tech: "sap"`, „Inspect with sap“), Claims ohne COM und ohne Stitching; `saplogon.exe`/`saplgpad.exe`
  `guarded`, OK-Code-Feld nur mit Policy-Flag. Tests gegen `FakeSapGuiApi` (Unit) und die Test-COM-App (Desktop), AK-S1…S5;
  bei Umfang Teilung in S30a (lesend) / S30b (Aktionen).
- **Registry-Opt-in (DoD Phase 6, 2026-12-08):** `RegistryOptInTests` einmal nach Ankündigung mit `UIX_TEST_REGISTRY=1` gelaufen
  (2/2 grün). Vorher/Nachher-Vergleich von `HKCU\Software\Chromium` (rekursiv) ohne Unterschied: kein `uix.test.*`-Eintrag, der vom
  Test angelegte leere `NativeMessagingHosts`-Schlüssel ist wieder entfernt, `uix.bridge` existierte vorher nicht und nachher nicht.
- **Offen:** gesammelter manueller Endtest Phase 1–5 plus S28-01…06, S29a-01…05, S29b-01…05 (`docs/manual-tests.md`);
  `Category=Input`-E2E für Hardware-`sendKeys`/-Klick über `web::` (nur mit `UIX_TEST_INPUT=1`); Ursache des sporadischen
  Exit-Hängers von Testprozessen (ein Thread dreht nach dem Prozess-Ende in der DLL-Detach-Phase, zuletzt `Uix.Driver.Cdp.Tests`;
  wie „Offen nach S8“ (2): Dump ziehen, Ursache klären, Testprozesse sauber bzw. hart beenden); S30, S31 (Übernahme der Phasen-Specs
  in `SPEC.md`).

### Übergabe (Stand nach S29a · 2026-12-08)
- **Stand:** Phase 6 läuft. S28 und S29a (Aktionen über `web::`, AK-W6) sind umgesetzt – Details, Entscheidungen und Tests in §17.3.
  Spec-Abgleich aus S28 (`SPEC.md` §8.6.3.3 `PartialResult`, §6.7.4 `web` ab S29a in `ActionPolicy.techs`) ist nachgezogen. Client-
  Protokoll unverändert (`protocolVersion` 1, keine neue Methode); Bridge intern erweitert (`dom.state`, `act.click/type/select/focus/
  scroll`, Fehler -32106 `NotDelivered`/-32107 `DocumentChanged`, `bridgeVersion` bleibt 1). MCP unverändert (`*.phase5.json`).
- **Tests:** Gesamtlauf (`--max-parallel-test-modules 1`) 2079 Tests, 2068 grün, 8 bewusst übersprungen (Hardware/`UIX_TEST_INPUT`,
  `UIX_TEST_REGISTRY`, verdecktes Inspector-Fenster). `Uix.Driver.Web.Tests`: 59 Unit-/Vertragstests (u. a. `WebActionTests`,
  `WebActionDaemonTests` gegen die Fake-Extension) + 26 Desktop (S28 + `WebActionChromiumDesktopTests` 7 +
  `WebActionEdgeDesktopTests` 8, ohne DevTools-Port); Extension-Vitest 44, Inspector-Web 323, `SchemaExport --check` grün, Build
  0 Warnungen. Flakes: zwei Inspector-Desktop-Tests (einzeln grün) und `CliSnapshotDesktopTests.NFR_snapshot…` (Median 1,3–1,7 s bei
  Last; der S28-Stand ist auf derselben Maschine gleich langsam, keine S29a-Regression). Der OCR-Testhost hing einmal im bekannten
  UIA-Detach beim Exit (per CIM beendet, Tests grün).
- **Wichtige Entscheidungen:** Doppelte Sperre für `act.*` (Daemon schickt nur mit `WebOptions.ActionsEnabled`, `WebSession.ActAsync`
  wirft sonst; Extension prüft `daemon.hello.actions`). `allowedOrigins` wird dreimal geprüft: Guard (Seiten- und Frame-URL aus der
  Aufnahme der Extension, die URLs kommen aus `webNavigation`/`tabs`), Ausführer auf einer frischen Aufnahme, Service Worker direkt vor
  dem Senden gegen `webNavigation` (`DocumentChanged`). Werte verlassen die Seite nie; `verified` rechnet das Content-Script selbst
  aus, bei sensiblen Feldern ohne Lesen. Die Action-E2E laufen zweimal: in Playwright-Chromium (Navigation nur durch den Test-Harness
  per DevTools) und in einem privaten Edge **ohne** `--remote-debugging-port` (Playwright-Chromium ignoriert jede Start-URL).
- **Nächster Schritt S29b (`web::`-Integration, `SPEC.md` §8.6.7, AK-W7):** Snapshot (`page.snapshot` über `IInspectionDriver.
  GetSubtreeAsync` bzw. eigener Pfad für `web`, Werte nie – `WebActionableDriver.ReadValueAsync` liefert nur `Unsupported`/`Secret`)
  und Set-of-Mark; Recorder: `web`-Ziele einstufen, `preferTech: "web"`, `data-testid` bevorzugen, Feldwert beim Fokuswechsel gibt es
  für `web` nicht (Text nur aus Tastenanschlägen nach Einstufung „nicht sensibel“, Invariante 19); Inspector (Badges, „Inspect with
  web“, „Test action“ mit Warnung `SyntheticEvents`), CLI (`uix status` mit Aktionszeile für `web`), Python, MCP-Baseline byte-gleich.
  Dazu der offene `Category=Input`-Test für Hardware-`sendKeys`/-Klick über `web::` (Fixture mit `WindowsActionExecutors` statt
  `WebOnlyExecutors`) und das Popup-„verbunden“ nach Daemon-Ende (§17.2 „Bekannt“).
- **Offen:** gesammelter manueller Endtest Phase 1–5 plus S28-01…06 und S29a-01…05 (`docs/manual-tests.md`); `UIX_TEST_REGISTRY`-
  Opt-in-Test einmal nach Ankündigung (DoD Phase 6); S29b, S30 (Probe P-S1 vorab); S31.

### Übergabe (Stand nach S28 · 2026-12-06)
- **Stand:** Phase 6 läuft. Probes P-W1…P-W5 ausgewertet (§17.1, keine Kernentscheidung gekippt). S28 (Browser-Extension lesend,
  Treiber `web::`, AK-W1…W5) ist umgesetzt – Details, Entscheidungen und Tests in §17.2. Client-Protokoll unverändert
  (`protocolVersion` 1, keine neue Methode); intern neu: Bridge-DTOs `bridgeVersion` 1 mit `bridge.schema.json`/`bridge.ts`. MCP
  unverändert (`*.phase5.json`).
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Extension lint/Vitest (23) grün, Inspector-Vitest (323) grün;
  Unit/Contract 1716 (1715 grün, 1 Skip = `RegistryOptInTests` ohne Opt-in); Desktop/CLI nacheinander ohne `UIX_TEST_INPUT`/`UIX_TEST_REGISTRY`: 326 (320 grün, 6 Skips = Hardware-Input). Im parallelen Unit-Lauf scheiterten einmal unter Last `SetOfMarkRendererTests` (Zeitbudget) und `TreeRpcTests.Unexpected_driver_failure…` (abgeschnittenes `system.hello`); einzeln und sequenziell grün, S28 berührt diesen Code nicht. Die Web-E2E-Tests
  brauchen Playwright-Chromium unter `%LOCALAPPDATA%\ms-playwright` (sonst Skip).
- **Wichtige Entscheidungen:** Die Bridge (`WebBridgeServer`) liegt in `Uix.Driver.Web`, der Daemon startet sie nur; der Kanal besitzt
  und schließt die Pipe. Die Vorfahren-Prüfung des Browsers ist im Daemon immer an, nur In-Process-E2E schalten sie ab. `web` wird nur
  gestitcht, wo `cdp` nichts stitcht. `web` ist noch kein Policy-Tech (`techNotAllowed`), das kommt mit S29a (`SPEC.md` §6.7.4 nachgezogen, vom User bestätigt 2026-12-08).
- **Nächster Schritt S29a (`web::`-Aktionen, `SPEC.md` §11.9.3/§8.6.6, AK-W6):** `act.*` in `rpc.ts`/`commands.ts` und im Content-Script
  (nur nach `daemon.hello { actions: true }`, fester Katalog; `insertText` zuerst, Fallback nativer Setter, Warnung `SyntheticEvents`),
  `WebOptions.ActionsEnabled` aus `--allow-actions` (heute in `DaemonHost` fest `false`), `ActionPolicy.KnownTechs` + `web` mit
  Pflicht-`allowedOrigins` (gegen die URL aus `tabs.list`/Frame, nicht aus der Seite), Warnzeile für Policies ohne `techs`,
  `WebActionableDriver`/`WebActionExecutor` (Frist 1 s → `dispatched` + `TargetBusy`), `sendKeys` nur über die Hardware-Pipeline;
  Contract-Test „read-only-Daemon schickt nie `act.*`“ gegen `FakeBridge` (`Requests`). E2E wie S28 über `ExtensionFixture`, mit
  einem Aktions-Daemon auf privater Pipe (`--exit-with`) bzw. In-Process mit `ActionHarness`.
- **Offen:** gesammelter manueller Endtest Phase 1–5 plus S28-01…06 (`docs/manual-tests.md`, echtes Profil nur manuell, schreibt
  HKCU); `UIX_TEST_REGISTRY`-Opt-in-Test einmal nach Ankündigung (DoD Phase 6); S29b, S30 (Probe P-S1 vorab); S31.

### Übergabe (Stand nach S27 · Phase 5 automatisiert fertig · 2026-12-05)
- **Stand:** S24–S27 sind fertig (`SPEC.md` §18.5 „automatisiert erfüllt“). S27 (Aktions-Recorder mit Code-Export, `SPEC.md` §14,
  AK-R1…R5) – Details, Entscheidungen und Review in §16.5. Protokoll: `recorder.start/pause/resume/stop`, `code.export`, Notifications
  `recorder.step/stepUpdated/state`, Capability `recorder` (`protocolVersion` 1), `SPEC.md` §6 ergänzt. MCP unverändert (14 Lese-Tools,
  Snapshots unberührt; Invariante 21). `Uix.Client` hat ergonomische Aktions-Überladungen und `UixClientOptions.FromEnvironment()`.
- **Tests (nach den Review-Fixes):** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Web lint/test (323)/build grün;
  Unit/Contract 1656 grün (bekannte Last-Wackler im Parallellauf: `PngEncoderTests.Full_hd_*`, `PickerServiceTests.Slow_hit_test_*`,
  einzeln stabil); Python + ruff grün; Desktop/CLI nacheinander ohne `UIX_TEST_INPUT`: 315 Tests, 309 grün, 6 `Category=Input`
  übersprungen (ein Wackler in `Fuzzy_operator_and_threshold_in_the_attribute_panel`: Chromium verlor gelegentlich die UIA-Auswahl
  eines `<select>` – `SelectOption` prüft jetzt den Wert und wählt erneut; danach 5× und das Inspector-Projekt komplett grün). `RecorderHookInputTests` (AK-R1 mit echten
  Hooks, `Category=Input`) lief nach Rücksprache mit dem User live mit `UIX_TEST_INPUT=1`: grün (~11 s, 2026-12-05).
- **Offen:** gesammelter manueller Endtest Phase 1–5 (`docs/manual-tests.md`, Schnelldurchläufe, neu S27-01…09 und „Schnelldurchlauf
  Phase 5“); S31 (Übernahme der Phase-Specs in `SPEC.md`); danach Phase 6.
- **Ausblick Phase 6 (S28–S30, `SPEC.md` §20.2):** Chrome-/Edge-Extension (Manifest V3 + Native Messaging) als zweiter Web-Weg neben CDP
  (ohne Debug-Port, im Profil des Users – braucht ein eigenes Sicherheitsmodell analog Invariante 13, eine Freigabe pro Origin und
  einen Native-Messaging-Host, der nur mit dem Daemon spricht) und SAP GUI Scripting (`sap::`, COM, nur mit aktiviertem Scripting
  auf Server und Client; STA-Lanes wie MSAA). Davor eine eigene `docs/archive/SPEC-PHASE6.md` mit dem User abstimmen und Probes (MV3-Service-
  Worker-Lebensdauer, Native Messaging aus dem Paket, SAP-Scripting-Verfügbarkeit). Der Recorder kann dann Web-Schritte über die
  Extension statt CDP aufnehmen (`preferTech`). **S31:** `SPEC-PHASE2..6` in `SPEC.md` übernehmen, README, Befunde des Endtests.

### Übergabe (Stand nach S26 · 2026-12-05)
- **Stand:** S26 (LLM-Snapshot und Set-of-Mark, `SPEC.md` §13, AK-V1…V4) ist fertig; Details und Review-Befunde in §16.4.
  Protokoll: `page.snapshot`, `page.annotatedScreenshot`, Capability `snapshot` (`protocolVersion` 1), `SPEC.md` §6/§7.2 ergänzt; CLI
  `uix snapshot` und `uix screenshot --annotate`, Python `client.snapshot`/`annotated_screenshot`, MCP-Tools 13/14
  (`uix_page_snapshot`, `uix_annotated_screenshot`; Phase-3-Präfix byte-gleich, `*.phase5.json` neu aufgenommen).
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Web lint/test (310)/build grün; Unit/Contract 1543 grün;
  Python + ruff grün; Desktop/CLI nacheinander ohne `UIX_TEST_INPUT`: 310 Tests, 5 `Category=Input` übersprungen; der einzige Befund
  des Laufs (Inhalt einer `textarea` im Label der CDP-Seite) ist behoben und die betroffenen Klassen sind erneut grün. Bekannte
  Wackler unter Last: `NfrDesktopTests.Overlay_follows_*` (p95 51 ms bei parallelem Build), `PngEncoderTests.Full_hd_*` im Parallellauf.
- **Entscheidungen S26:** (a) Unbenannte, nicht interaktive Container sind transparent; OCR-Zeilen gelten als interaktiv. (b) Werte liest
  nur UIA (live, nie `IsPassword`) und CDP (nie geheime Felder, `textarea`-Inhalt nie als Name/Label); der Standardweg nie. (c) Am
  Desktop nur Top-Level-Fenster, kein Stitching. (d) Gestitchter Inhalt ersetzt UIAs eigene Kopie (`DropHostCopy`). (e) IDs werden erst
  für gezeigte Zeilen/Marken registriert, eine ID pro Zeile bzw. Marke. (f) Marken: größte zuerst, sichtbar = gleiches Top-Level-Fenster
  am Mittelpunkt. (g) Rollen/Techs als Tokens, Namen escaped inkl. Format-Zeichen; Legende identisch in C# und Python.
- **Offen:** manuelle Prüfungen S26-01…06 im gesammelten Endtest; Speicher registrierter UIA-Snapshot-Elemente (§16.4).
- **Übergabe an S27 (Aktions-Recorder mit Code-Export):** `SPEC.md` §14 und „Plan Phase 5“ (§9); zuerst die Probe P-R1
  (durchlassende Hooks, Erkennung injizierter Eingaben, Fokuswechsel-Werte). Capability `recorder`; nie über MCP (Invariante 21),
  Recorder nur lesend mit `● REC`-Overlay und `PickerBusy`-Ausschluss (Invariante 23), Text-Redaktion nach Invariante 19, Verbindungsende
  beendet die Aufnahme (Invariante 4a). Code-Export (Python, C#, CLI) nutzt die Selektor-Generierung; kein Replay, keine Speicherung im
  Daemon.

### Übergabe (Stand nach S25 · 2026-12-05)
- **Stand:** S25 (OCR-Treiber `ocr::`, `SPEC.md` §8.5, AK-O1…O5) ist fertig; Details in §16.3. Kein Protokoll-DTO geändert
  (`protocolVersion` 1, keine neue Capability; OCR erscheint als Treiber `ocr` in `driverStatus`). Neues Projekt `Uix.Driver.Ocr` mit
  eigener WinRT-ABI-Interop (kein Windows-SDK-TFM, keine NuGet-Abhängigkeit), Testprojekt `tests/Uix.Driver.Ocr.Tests`.
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Web lint/test (310)/build grün; Unit/Contract 1477, grün bis
  auf den bekannten Zeitbudget-Flake `PngEncoderTests.Full_hd_encodes_within_the_budget` im Parallellauf (einzeln grün);
  `Uix.Driver.Ocr.Tests` komplett (72, inkl. Desktop) 3× grün in je ~11 s (ein einzelner früherer Lauf hing ohne Ausgabe und war nicht
  reproduzierbar). Desktop/CLI nacheinander ohne `UIX_TEST_INPUT`: 301 Tests, 5 `Category=Input` übersprungen; zwei CLI-Tests
  prüften die Treiberzeile wörtlich und kennen jetzt `ocr` (`(, ocr)?`), `MsaaActionDesktopTests.A_late_return_*` wackelte einmal
  (Zeitmessung 3020 ms, einzeln 3× grün).
- **Entscheidungen S25:** (a) Die Status-Probe läuft beim Start einmal auf einem kurzlebigen Thread: verfügbare Sprachen, dazu ohne
  konfigurierte Sprache einmal `TryCreateFromUserProfileLanguages` (nur so ist die tatsächlich verwendete Sprache bekannt; die Engine
  wird sofort freigegeben). Worker, dauerhafte Engine und Aufnahmen gibt es erst beim ersten expliziten Gebrauch (`SPEC.md` §8.5.2,
  Invariante 14). (b) `upscale` auto
  ist für AK-O2 nötig (1×: bis ~7 px Abweichung). (c) Sichtbarkeit pro Wort über den Mittelpunkt (`WindowFromPoint` → Root =
  Host-Fenster); Zeilen werden aus den sichtbaren Wörtern neu gebildet. (d) OCR-Aktionen: `click`/`focus` → `sendInput.click`, alles
  andere `noSemanticEquivalent` (auch `mode: semantic`), ohne Hardware in der Policy `modeNotAllowed`; Zielprozess = Prozess des
  Host-Fensters. (e) „Inspect with ocr“ für jeden UIA-Knoten mit Rechteck unterhalb des Desktops, nur wenn `ocr` bereit ist.
- **AK-O4 live** (`UIX_TEST_INPUT=1`, mit Freigabe des Users, 2026-12-05): grün – Hardware-Klick trifft „Speichern“ auf der Canvas,
  keine Taste gedrückt, Cursor zurück. Die Probe-Ausnahme zu `SPEC.md` §8.5.2 ist mit dem User abgestimmt und dort nachgetragen.
- **Offen:** manuelle Prüfungen S25-01…06 im gesammelten Endtest. Lokal nur `de-DE` – andere Sprachen ungetestet.
- **Übergabe an S26 (LLM-Snapshot und Set-of-Mark):** `SPEC.md` §13. `includeOcr` nutzt `OcrDriver.AttachAsync` +
  `FindAsync` (Wörter haben keine semantischen Aktionen, also nur Hardware-Klick); IDs `e:N` aus der Registry. Snapshots lesen Werte
  sensibler Felder nie (Invariante 19). MCP bekommt zwei Lese-Tools (14), die ersten 12 byte-gleich (`*.phase5.json`).

### Übergabe (Stand nach S24 · 2026-12-04)
- **Stand:** Probes P-E1/P-O1 ausgewertet (§16.1; D1 Option B bestätigt, D4 nur verfeinert: Win32/WinForms werden gepollt). S24
  (`tree.watch`/`tree.unwatch`/`tree.changed`, Capability `treeWatch`, Inspector „Live refresh“; `SPEC.md` §12, SPEC-PHASE5 v0.3,
  AK-E1…E4) ist fertig. Details in §16.2. Protokoll: neue DTOs in `Uix.Protocol/Dtos/WatchDtos.cs`, Schema-Export (TS, Python),
  `UixClient.TreeChanged`, `SPEC.md` §6 ergänzt; `protocolVersion` bleibt 1.
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Web lint/test (309)/build grün; Unit/Contract inkl. Python
  1406 grün (der Zeitbudget-Test `PngEncoderTests.Full_hd_encodes_within_the_budget` wackelte einmal im Parallellauf, einzeln 3× grün);
  Desktop/CLI nacheinander ohne `UIX_TEST_INPUT` nach den Review-Fixes 293 Tests: 288 grün, 4 `Category=Input` übersprungen, einmal
  `NfrDesktopTests.Overlay_follows_a_new_element_within_50_ms_p95` mit p95 50,3 ms (Median 20 ms; nutzt kein `tree.watch`, im Lauf
  davor grün, einzeln 3× grün). Zwei CLI-Tests prüfen die Capability-Liste wörtlich und kennen jetzt `treeWatch`.
- **Entscheidungen S24:** (a) `tree.watch` antwortet erst nach Registrierung und Erfassung der neuen Knoten; der Inspector lädt die
  Kinder neu beobachteter Knoten danach einmal nach (sonst ginge eine Änderung zwischen Laden und Watch verloren). (b) UIA stellt die
  Events aller Ziele eines Client-Prozesses seriell zu: Eine hängende App hätte die Events gesunder Apps bis zum Ende des Hängers
  verzögert (gemessen ~6 s). Abhilfe: `WM_NULL`-Probe der Fenster mit Handlern (1 Hz); antwortet eines nicht, pollt der Service alle
  event-basierten Knoten zusätzlich (`EventsDegraded`). (c) Pins in der `ElementRegistry` (verdrängt keine beobachteten Elemente).
  (d) Neue TestApp-Modi `--live` (WPF `LiveWindow`, WinForms `LiveForm`, stdin-Befehle) und WPF `--title`; `tests/Shared/LiveTestApp.cs`.
- **Offen:** wie nach S23 (gesammelter manueller Endtest inkl. S24-01…06). Recorder-Fokus-Events (S27) bauen auf
  `UiaDriver.Watch.cs` auf; MCP bekommt kein `tree.watch` (Invariante 21).
- **Übergabe an S25 (OCR-Treiber):** `SPEC.md` §8.5 und ARCHITECTURE §16.1 (P-O1: IIDs/Slots aus `WinMetadata`, parametrisierte IIDs per
  UUID v5, Pixel über `Buffer` + `IBufferByteAccess`, `IAsyncInfo`-Polling, nur `de-DE`). Neues Projekt `Uix.Driver.Ocr` (nur Core +
  Platform.Windows, kein Windows-SDK-TFM – bei Problemen erst den User fragen), `IOcrEngine`/`FakeOcrEngine`, `OcrInspectionDriver`
  ohne Claim (`CanAttachTo("uia")`), eigener OCR-Worker, Canvas-Fläche in der WinForms-TestApp; AK-O1…O5. Ein OCR-Element hat keine
  Watch-Subscription (der Default von `IInspectionDriver.WatchAsync` pollt).

### Übergabe (Stand nach S23 · Phase 4 automatisiert fertig · 2026-12-04)
- **Stand:** S23 (Inspector-Sandbox „Test action“; `SPEC.md` §7.9.4, SPEC-PHASE4 v0.9, AK-I1, AK-T3) ist fertig, damit **Phase 4 (S19–S23)
  automatisiert fertig**. Details in §15.7. Keine Protokolländerung (`SchemaExport --check` aktuell); `SPEC.md` §6 nennt jetzt
  `action.*`, `actionPolicy`, -32009…-32012 und die Capability `actions` (Invariante 11, keine Übernahme der Phase-Specs).
- **Tests (AK-T3):** Clean-Build ohne Warnungen; Web lint/test (298)/build grün; Unit/Contract inkl. Python 1369 grün; Desktop/CLI
  nacheinander ohne `UIX_TEST_INPUT` 287 Tests: 283 grün, 4 `Category=Input` übersprungen (Hardware-Code in S23 unverändert). Neu:
  Phase-4-NFRs (`ActionRpcTests.NFR_…` Overhead p95 ≤ 30 ms, `HardwareExecutorTests.NFR_…` „bereit“ → Batch p95 ≤ 100 ms mit der echten
  50-ms-Stabilitätsprüfung); „keine Hooks ohne Freischaltung“ belegt `ActionRpcTests` über `FactoryCalls == 0`.
- **Review (Phase 4 gesamt):** keine blockierenden Befunde. Behoben: Verbindungsabbruch während Execute bleibt nach dem Reconnect als
  „ob ausgeführt, ist unbekannt“ sichtbar; Redaction mit dem Text des Laufs; React-Keys; Doku (§6.5 Ausführer/Chords, §8 D1 und
  MSAA-Lane-Ersatz, Client-Frist + 5 ms je Zeichen, `SPEC.md` §6). Bewusst teilautomatisiert: AK-H1 (nur mit `UIX_TEST_INPUT=1`) und
  echtes UIPI (AK-G2, manuell S19-01); Cross-Tech-Akzeptanz (F22) über die CLI-/Python-Desktop-Tests pro Treiber, die Inspector-Leiste
  ist tech-neutral (Selektor bzw. `elementId`) und per UIA getestet.
- **Offen:** gesammelter manueller Endtest Phase 1–4 (`docs/manual-tests.md`, Schnelldurchläufe Phase 1–4, S19–S23), einmal die
  `Category=Input`-Tests mit `UIX_TEST_INPUT=1` nach Ankündigung; danach Übernahme von `docs/archive/SPEC-PHASE2.md`/`-PHASE3.md`/`-PHASE4.md`
  in `SPEC.md`.

### Übergabe (Stand nach S22 · 2026-12-04)
- **Stand:** S22 (CLI-Aktionsbefehle, Python-Ergonomie und `uix_actions`, MCP-Opt-in; `SPEC.md` §7.5, §7.6.3, §7.7.7 (SPEC-PHASE4 v0.8), AK-P3,
  AK-MC1) ist fertig. Details in §15.6. Keine Protokolländerung (`SchemaExport --check` aktuell; nur der Python-Generator ist erweitert).
- **Tests:** Clean-Build ohne Warnungen; Web lint/test (266)/build grün; Unit/Contract 1367 grün; Desktop nacheinander 285 Tests:
  alle grün bis auf die 4 übersprungenen `Category=Input`-Tests, 3 CDP-Tests, die sich wegen eines verdeckenden Fensters übersprangen
  (einzeln danach 42/42 grün), und einen Ausreißer im S21b-Timing-Test `MsaaActionDesktopTests.A_late_return_…` (oleacc kehrte nach
  ~3 s zurück; einzeln 3× grün, ohne Bezug zu S22). Nach den Review-Fixes `Uix.Mcp.Tests` (58), Python ohne Desktop, die neuen
  Desktop-Klassen und `Uix.Cli.Tests` komplett erneut grün.
- **Entscheidungen S22:** (a) Aktionsbefehle verbinden nie per Autostart (E2), Exit 1 mit Startbefehl. (b) MCP setzt `processScope`
  selbst und weist ein mitgeschicktes ab; die Aktions-Tools stehen hinter den 12 unveränderten Lese-Tools (Byte-Snapshots). (c) Python-
  `timeout` in Sekunden (Daemon-Wartezeit), Client-Frist + 5 s. (d) `uix.exe` liest keine Response-Files mehr (`@datei`), und Parserfehler
  von `type`/`send-keys` nennen keine Tokens.
- **Übergabe an S23 (Inspector-Sandbox & Abschluss):** „Test Action“-Leiste unter dem Selektor-Editor (Dry Run per Default, ohne
  Capability `actions` ausgeblendet, Read-only-Status aus `hello.actionPolicy`), Cross-Tech-Akzeptanz, Review, Doku, Übernahme der
  Phase-2–4-Specs in `SPEC.md` nach dem gesammelten manuellen Endtest. Das Frontend kann `ActionResult`/`ActionErrorData` direkt aus
  `src/generated/protocol.ts` nehmen; Fehlertexte/Hinweise wie in `Uix.Mcp/ActionText.cs`.

### Übergabe (Stand nach S21b · 2026-12-04)
- **Stand:** S21b (MSAA- und Java-Aktionen; `SPEC.md` §8.3.1/§8.4.1, SPEC-PHASE4 v0.7, AK-MS2, AK-J3) ist fertig, damit S21 komplett. Details
  und Befunde in §15.5 (oleacc kehrt bei `accDoDefaultAction` selbst nach ~1 s/~3 s zurück; `JList`-Zellen = `label`; Bridge-Pufferlimits).
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell (keine Protokolländerung); Web lint/test (266)/build grün;
  Unit/Contract 1353 grün nach den Review-Fixes (im parallelen Gesamtlauf wackelte wieder nur der Zeitbudget-Test
  `PngEncoderTests.Full_hd_encodes_within_the_budget`, einzeln 3× grün, ohne Bezug zu S21b); Desktop
  projektweise nacheinander (ein Gesamtlauf wurde wegen Speichermangel abgebrochen): 279 Tests, alle grün bis auf die 4 übersprungenen
  `Category=Input`-Tests; nach den Review-Fixes MSAA (39), Java (21), UIA (40, neu `UiaActionExecutorDesktopTests`) und
  `Uix.Cli.Tests` (86) erneut grün. Review-Agent: 6 Funde + 2 Nits,
  behoben bzw. dokumentiert (§15.5 „Review“).
- **Entscheidungen S21b:** (a) MSAA: späte Rückkehr → `dispatched`, Lane-Worker wird aufgegeben, frischer STA-Worker übernimmt;
  `WM_NULL`-Probe vor jeder Aktion. (b) Java: D2 strikt (`auto` → Hardware, verdeckt → `occluded`, `semantic`/`invoke` →
  `doAccessibleActions` mit 1-s-Wächter). (c) `java.exe` steht in Tests nur mit Policy (`java`, `semantic`, für Dry-Runs `hardware`)
  und titelverankerten Selektoren auf der Allowlist (Ausnahme in `CLAUDE.md`). (d) Keine neuen `Category=Input`-Tests.
- **Übergabe an S22 (CLI, Python, MCP):** `uix click/type/send-keys/invoke/select/focus` (Exit-Codes, `--dry-run`, `--pipe`), Python-
  Ergonomie und typisierte Exceptions (offen aus S20: `repr` der generierten `TypeParams` enthält den Text), `uix.pytest`-Fixture,
  `uix mcp --allow-actions --allow-process …` mit `processScope` (Invariante 21); AK-P3, AK-MC1. Bekannte Grenze: MSAA-`E_INVALIDARG`
  nach dem Dispatch ergibt wie bei UIA `ElementStale`.

### Übergabe (Stand nach S21a · 2026-12-04)
- **Stand:** S21a (CDP-Aktionen; `SPEC.md` §8.2.1, AK-C4) ist fertig. Details in §15.4; SPEC-PHASE4 v0.6 (§6.2 Ablauf,
  Freigabe, Fristen; `allowedOrigins` für Seite **und** Frame; `cdp.focus`).
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell (keine Protokolländerung); Web lint/test (266)/build grün;
  Unit/Contract 1336 grün (Module nacheinander; parallel wackelt der Zeitbudget-Test `PngEncoderTests.Full_hd_encodes_within_the_budget`,
  einzeln grün, nicht von S21a berührt); Desktop sequenziell nach den Review-Fixes 263: 259 grün, übersprungen nur die 4
  `Category=Input`-Tests (ohne `UIX_TEST_INPUT`), dabei `CliCdpActionDesktopTests` (AK-C4 gegen privates Edge) und alle CDP-Desktop-Tests
  (auch die Hit-Tests nach der Koordinaten-Korrektur). In einem früheren Lauf scheiterte einmal `InspectorDesktopTests.Pick_anchor_…`
  (Relation-Auswahl kam nicht im Editor an; einzeln und im Modul danach grün, ohne Bezug zu S21a). Review-Agent gegen `CLAUDE.md`/
  SPEC-PHASE4: 12 Funde (2 Defekte: Loslassen konnte verloren gehen, `allowedOrigins` per Präfix umgehbar), behoben bzw. dokumentiert
  (§15.4 „Review“).
- **Neu:** `Uix.Driver.Cdp/Actions` (`CdpActionableDriver`, `CdpActionExecutor`, `CdpKeys`), `CdpActionGrant`/`CdpActionFunctions`/
  Aktions-Stufe in `CdpMethods`, `CdpConnection.SendAsync(…, grant, timeout)`/`PostAsync`, `CdpBrowser.Grant/SendActionAsync/
  PostActionAsync/ReadAxStatesAsync`, Formularzustand in der Aufnahme (`DomNode.InputValue/IsSelected/IsChecked/IsSecretField/
  DocumentScroll`), `ICdpHost.RootWindow/RootProcessAt/ProcessOfWindow`, `ActionTargetState.PageUrl/DocumentUrl`, Guard-Grund
  `originNotAllowed`, `IActionableDriver.ReceivesEventsAsync(…, mode, …)`; Web-TestApp `actions.html` (+ Frame/OOPIF), Tests
  `CdpActionTests`, `CdpActionDaemonTests`, `CliCdpActionDesktopTests`, erweiterte `CdpMethodsContractTests` und `FakeCdpBrowser`.
- **Entscheidungen S21a:**
  - (a) Eine Freigabe gilt pro Aktion für die Seite und ihre OOPIF-Sessions und wird danach widerrufen; der Client prüft Freigabe,
    Session und Parameter vor dem Senden (auch Editierbefehle und `callFunctionOn`-Argumente).
  - (b) CDP-`invoke` ist ein Klick (`SPEC.md` §10.2.5) und braucht deshalb `visible` + `receivesEvents`; `auto` nimmt für CDP immer die
    Seiten-Events (nie blockierend).
  - (c) Antwortet die Seite nach dem ersten Event nicht binnen 1 s → `dispatched` + `TargetBusy`; Loslassen wird ohne Warten gepostet.
  - (d) `DOM.getNodeForLocation` mit Dokument-Koordinaten (Befund §15.4) – korrigiert auch den Picker-Hit-Test aus S15.
  - (e) Desktop-Tests setzen `msedge.exe` nur für das private Test-Edge auf die Allowlist, immer mit Policy-Datei (nur `cdp`,
    `semantic`, Origins des `WebTestServer`) und am Testfenster verankerten Selektoren (Ausnahme in `CLAUDE.md` vermerkt).
  - (f) `EdgeSession` startet Edge per ShellExecute (keine geerbten Ausgabe-Handles): Ein Edge-Hilfsprozess außerhalb des beendeten
    Prozessbaums ließ `dotnet test` einmal nach dem letzten CDP-Test stundenlang warten.
- **Übergabe an S21b (MSAA + Java):**
  1. `IActionExecutors.Semantic(tech)`/`Control(tech)` in `WindowsActionExecutors` um `msaa` und `java` erweitern; Zustandsleser
     `MsaaActionableDriver`/`JavaActionableDriver` im `DaemonHost` registrieren (Muster: `CdpActionableDriver`, `StateFor` mit
     `SemanticMayBlock`, `HardwarePossible`, `TopLevelWindow`).
  2. MSAA auf der STA-Lane (Invariante 3): `accDoDefaultAction` (Probe P2: kehrt nach ~1 s zurück), `accSelect` (TAKEFOCUS/
     TAKESELECTION/ADDSELECTION), `put_accValue`; die Ausnahmeliste im `MsaaReadOnlyContractTests` gezielt um die Aktionsdateien
     erweitern (wie `CdpMethodsContractTests` nur für einen `Actions`-Ordner).
  3. Java über `IJabApi` auf dem Aufruf-Thread: `doAccessibleActions` blockiert die ganze Bridge bei modalen Dialogen (D2: `auto`
     klickt per Hardware, `semantic` → `TargetBusy` nach 1 s; danach meldet der Treiber „busy“), `setTextContents`, Selection-API,
     `requestFocus`; `FakeJab` um Aktionen und Hänger erweitern.
  4. Action-Logs in MSAA- und Swing-TestApp (ohne getippten Text), AK-MS2/AK-J3 als Desktop-Tests auf privater Pipe mit `--exit-with`.
  5. Offen aus S20: Python-`repr` der generierten `TypeParams` enthält weiterhin den Text (S22).

### Übergabe (Stand nach S20 · 2026-12-03)
- **Stand:** S20 (UIA-Aktionen und Win32-Hardware-Input; `SPEC.md` §10.2.2–§10.2.9, AK-U1, AK-W1 echt, AK-H1) ist fertig.
  Details in §15.3.
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell (keine Protokolländerung); Web lint/test (266)/build grün;
  Unit/Contract 1254 grün (nach dem Review); Desktop sequenziell 261 ohne `UIX_TEST_INPUT`: 254 grün, übersprungen die 4
  `Category=Input`-Tests (wie vorgesehen) und 3 CDP-Tests, weil ein Fenster des Users über dem Test-Edge lag („Another window covers
  the Edge window“, Umgebung, wie nach S19); nach den Review-Fixes `CliActionDesktopTests` (8) und `ActionDryRunDesktopTests` erneut
  grün. Review-Agent gegen `CLAUDE.md`/SPEC-PHASE4: 9 Funde, behoben bzw. als Abweichung dokumentiert (§15.3 „Review“).
  AK-H1 mit `UIX_TEST_INPUT=1` nach Go des Users: `CliHardwareInputTests` 4/4 grün (30 s, keine Nutzereingabe, keine TestApp übrig).
- **Neu:** `Uix.Platform.Windows/Input` (`NativeInput`, `InputBatches`, `KeyboardMap`, `InputInjector` + `InputThread`,
  `ForegroundControl`, `KeyboardState`, `UserInputWatch`), `Threading/ActionWorkers`, `UiaActionExecutor`,
  `Uix.Driver.Msaa/Actions/MsaaWindowDefaultAction`, `HardwareExecutor`, `Uix.Daemon/Windows/Windows{ActionExecutors,
  HardwarePlatform,ActionFlash}`, `ActionRuntime`/`IActionFlash`/`IActionTargetControl`, `ActionExecution.Activation`,
  `ActionFailedException` (jetzt in Core, mit `Partial`/`Activation`), TestApp-Fenster `--actions`, Tests `InputBatchesTests`,
  `ActionWorkersTests`, `HardwareExecutorTests`, `CliActionDesktopTests`, `CliHardwareInputTests` (+ `ActionTestSupport`).
- **Entscheidungen S20:**
  - (a) Explizites `mode: semantic` auf WinForms plant `uia.invoke` statt `uia.msaaDefaultAction` (D2 wörtlich: der Client wählt den
    blockierenden UIA-Weg bewusst; `auto` bleibt bei MSAA).
  - (b) Cursor-Restore per injizierter Bewegung statt `SetCursorPos` (Hooks sollen ihn nie für physische Eingabe halten).
  - (c) Gehaltene Modifier des Users zählen nur vor dem ersten Batch als `userInput` (danach kann `GetAsyncKeyState` kurz noch die
    eigenen losgelassenen Modifier zeigen); später greift der Hook.
  - (d) Hooks des Wächters hängen nur während einer Hardware-Aktion (auf dem Win32-UI-Thread des Daemons).
- **Offen / zu klären:**
  1. **Vordergrund bei UIA-Patterns (geklärt):** Windows holt bei jeder UIA-Pattern-Methode das Fenster der Ziel-App nach vorn
     (§15.3 Befund). Vom User entschieden: AK-U1 in SPEC-PHASE4 präzisiert („Cursor unverändert, keine fremde App vorn, die Ziel-App
     darf nach vorn kommen“).
  2. Für S21: CDP-Aktionsstufe (`CdpActionGrant`, Funktionskatalog), MSAA `accSelect`/`put_accValue` (Ausnahmeliste im
     `MsaaReadOnlyContractTests` erweitern), JAB-Aktionen; `IActionExecutors.Semantic(tech)` und `HardwareExecutor` (Zustandsleser pro
     Tech, `IActionTargetControl` pro Tech) sind darauf vorbereitet.
  3. Python-`repr` der generierten `TypeParams` enthält weiterhin den Text (S22).
  4. ~~Zwei kleine Abweichungen von `SPEC.md` §8.1.1/§10.2.9~~ – vom User bestätigt, SPEC-PHASE4 v0.5 entsprechend angepasst.

### Übergabe (Stand nach S19 · 2026-12-03)
- **Stand:** S19 (Sicherheitsmodell, Auto-Wait, Protokoll; `SPEC.md` §11, §10.1, §10.2.8, §10.3, AK-G1…G3, AK-W1 gegen Fakes) ist
  fertig (Commit „feat: add the action security model, auto-wait and protocol (S19)“). Details in §15.2.
- **Tests:** Clean-Build ohne Warnungen; `SchemaExport --check` aktuell; Web lint/test (266)/build grün; Unit/Contract 1190 grün;
  Desktop sequenziell 249 (ohne `UIX_TEST_INPUT`): ein Smoke-Test brauchte die neue Capability `actions` (nachgezogen, grün), die
  wegen verdeckter Fenster übersprungenen CDP-/Inspector-Tests liefen einzeln grün nach; übersprungen bleibt nur der UWP-Rechner
  (Hintergrundstart). Review-Agent gegen `CLAUDE.md`/SPEC-PHASE4: Funde behoben (siehe §15.2 „Review“).
- **Neu:**
  - Core `Uix.Core/Actions`: `ActionModel` (Anfrage, Zielzustand, Plan, `IActionableDriver`/`IActionExecutor`), `KeyChordParser`,
    `ActionPlanner` + `ActionabilityRules`, `ActionWaiter` (Uhr-Abstraktion).
  - Daemon `Uix.Daemon/Actions`: `ActionPolicy` + `ActionPolicyLoader`, `ProtectedProcesses`, `ActionGuard`, `ActionAudit`,
    `ActionService`. RPC `action.*` in `DaemonRpcTarget`, `hello.actionPolicy`, Capability `actions`.
  - `WindowsActionPlatform` (Pipe-Client-PID, IL, AppContainer, Eltern-PID über `ProcessInfo` in `Uix.Platform.Windows`).
  - UIA: `UiaDriver.ReadActionFactsAsync` (ein CacheRequest), `HitTestContainsAsync`, `UiaActionableDriver` (Methode und
    Blockade-Risiko nach §5.8).
  - CLI: `uix daemon --allow-actions/--allow-process/--policy/--no-hardware/--allow-sensitive-input/--audit-log/--no-action-flash/
    --replace/--exit-with/--pipe`, `uix status [--pipe]` mit Zeile `actions:`.
  - Protokoll: `ActionDtos.cs`, Fehlercodes -32009…-32012, Schema-Export (TS, Python mit `ActionsDisabledError` …).
- **Entscheidungen S19:**
  - (a) Ein read-only-Daemon plant `dryRun` so, als wären beide Modi erlaubt; Policy-Verstöße (auch `accessDenied`) stehen in
    `policy`. Bei einem freigeschalteten Daemon wird mit der Policy geplant.
  - (b) Die Prüfungen 4–8 laufen pro Prüfrunde des Waiters (ein Selektor kann beim Warten ein anderes Element treffen); 1, 2 und 9
    vorher, ohne das Ziel aufzulösen.
  - (c) `--pipe` bekommt ein eigenes Single-Instance-Objekt und keine Discovery-Datei; `--replace` schickt `system.shutdown` an
    dieselbe Pipe und wartet ≤ 5 s.
  - (d) Hardware-`type` gilt immer als möglich; ob das Ziel Text nimmt, entscheidet die Prüfung `editable` (`notEditable` statt
    `unsupported`).
  - (e) Das Audit-Log schreibt JSON mit `UnsafeRelaxedJsonEscaping` (Datei, kein HTML), damit `<redacted N chars>` lesbar bleibt.
- **Offen für S20:**
  1. Ausführer: `IActionExecutors` im `DaemonHost` registrieren (`ActionComposition.ExecutorFactory`), UIA auf eigenem MTA-Action-
     Worker mit 1-s-Frist (`dispatched`), `uia.msaaDefaultAction` über oleacc auf eigenem STA-Thread.
  2. `Uix.Platform.Windows/Input` (`InputInjector`, `KeyboardMap`, `ForegroundControl` nach D1, `UserInputWatch` mit
     Hook-Zeitstempel), Flash, Cursor-Restore, `scrollIntoView`, Verifikation, Guard-Schritt 10 (`PickerBusy`, `desktopLocked`).
  3. Bis dahin liefert eine echte Ausführung auf einem freigeschalteten Daemon `NotActionable unsupported` („… not available in this
     daemon yet; dryRun checks the target“).
  4. Python: die generierten Dataclasses (`TypeParams`) haben das Default-`repr` mit `text` – S22 (Ergonomie-Schicht) muss den Text
     aus `repr`/Exceptions heraushalten (Invariante 19).

### Übergabe (Stand nach S18 · Phase 3 automatisiert fertig · 2026-12-03)
- **Stand:** S18 (Multi-Tech im Inspector, MCP-/Python-Abgleich, Abschluss Phase 3; `SPEC.md` §5.14.2, §6.7.2, §7.6.5, §7.9.3, §15.3, §16.4, §18.3, AK-X1) ist
  fertig (Commit „feat: add the multi-tech inspector and finish Phase 3 (S18)“). Damit sind S14–S18 umgesetzt und die DoD Phase 3
  automatisiert erfüllt (`SPEC.md` §18.3).
- **Tests:**
  - `dotnet build` (clean) ohne Warnungen; `tools/SchemaExport --check` aktuell (keine Protokolländerung).
  - Web: `npm run lint`, `test` (266) und `build` sauber.
  - .NET Unit/Contract mit Python: 1045 grün, 0 übersprungen.
  - Desktop sequenziell: 238 grün, 0 übersprungen. Nach den Review-Fixes liefen erneut: Inspector-, Python- und CDP-Desktop,
    `McpMultiTechDesktopTests` und das ganze Daemon-Projekt.
  - Keine verwaisten Edge-, JVM- oder TestApp-Prozesse.
- **Neu:** siehe §10.1 „Multi-Tech“ und §14.7.
  - Inspector:
    - Treiberstatus, Tech-Badges, „Pick driver“, „Inspect with …“ (MSAA-Elemente ohne Stitching werden unter ihrem Fenster
      angehängt);
    - `attr.`-Namensraum im Tokenizer;
    - `exists` ohne Wertfeld und mit gemerktem Wert;
    - Alternativen-Liste.
  - Daemon: CDP-Variante als erste Alternative von `selector.generate`.
  - CDP: Refresh-ahead der Snapshots für Hit-Tests (NFR p95 von 44–66 ms auf 20–28 ms).
  - MCP: `instructions` mit Multi-Tech, Treiberzeile in `uix_tree_roots`, treiberneutrale Beschreibungen.
  - AK-X1-Tests auf drei Ebenen (Inspector, `uix.exe mcp`, Python über MSAA und Java); `WebAlternativeRpcTests`.
- **Review per Sub-Agent:** gegen `CLAUDE.md` und `SPEC-PHASE3.md`. Keine Verletzung der Invarianten 1–15, keine UIA-Regression (ohne
  Präfix bleibt alles UIA; die Alternative gibt es nur über RPC, nicht im Picker). Behoben, jeweils mit Test:
  1. „Inspect with“ übernahm ein Element eines anderen Fensters (etwa des Inspectors selbst, wenn er die Mitte verdeckt). Jetzt
     wird das Top-Level-Fenster geprüft und sonst ein Hinweis gezeigt.
  2. Eine späte Antwort überschrieb eine neuere Auswahl. Sie wird jetzt verworfen.
  3. Refresh-ahead verdoppelte bei langsamen Aufnahmen (> 150 ms) die Last. Jetzt gibt es einen Kosten-Grenzwert pro Seite.
  4. Der Timing-Test war wackelig. Er läuft jetzt mit manueller Uhr und einem Test für langsame Aufnahmen.
  5. Für die CDP-Alternative fehlten Daemon-Tests. Neu: `WebAlternativeRpcTests` (Rechteck, `fw`, Treiber nicht bereit, Fehler,
     Budget, Abbruch).
  6. Fehler einer Hintergrundaufnahme blieben unbeobachtet. Jetzt werden sie beobachtet.
  7. Eine Hintergrundaufnahme konnte einen nach Detach entfernten Eintrag zurückschreiben. Jetzt ersetzt sie nur vorhandene,
     ältere Einträge.
  8. Die Doku zu Reihenfolge und Neuladen angehängter Knoten stimmte nicht mit dem Code überein; korrigiert.
  9. Der Python-Hit-Test hatte keinen Verdeckungsschutz; jetzt gibt es einen.
- **Entscheidungen S18:**
  - (a) Keine Protokolländerung: „Inspect with …“ nutzt `element.fromPoint { tech }` auf die Elementmitte; `element.alternatives`
    entfällt.
  - (b) Die CDP-Alternative gibt es nur in `selector.generate`, nicht im Picker-Budget. Bedingungen: Kanten auf ≤ 3 px, eindeutig,
    eigenes Budget 1,5 s.
  - (c) Chips und Badges tragen `aria-label` bzw. `role="img"`: Ein bloßes `title` wird in Chromium zum UIA-Namen.
  - (d) Angehängte MSAA-Knoten gelten bis zum nächsten Neuladen.
- **Offen nach Phase 3:**
  1. **Gesammelter manueller Endtest Phase 1–3** (`docs/manual-tests.md`: Schnelldurchläufe Phase 1, 2, 3 und die offenen
     Einträge bis S18-06) durch den User.
  2. Danach die Übernahme von `docs/archive/SPEC-PHASE2.md` und `docs/archive/SPEC-PHASE3.md` in `SPEC.md`, samt Protokoll-Tabelle.
  3. Bekannte Grenzen:
     - JVM-Isolation per Helper-Prozess und 32-Bit-Java;
     - kein Text-, Tabellen- oder Wert-Interface von JAB/IA2;
     - UIA-Events/Auto-Refresh weiter verschoben;
     - das Vite-Bundle > 500 kB (Warnung von Vite, schon vor S18).

### Übergabe (Stand nach S17 · 2026-12-02)
- **Stand:** S17 (Java-Access-Bridge-Treiber, `SPEC.md` §8.4, AK-J1/J2) ist fertig (Commit „feat: add the Java Access Bridge
  driver (S17)“). Tests: `dotnet build` warnungsfrei, `tools/SchemaExport --check` aktuell (keine Protokolländerung), `npm run
  lint`/`test` (242)/`build` sauber; Unit/Vertrag 1038 Tests grün; Desktop sequenziell 232 Tests (vor den Review-Fixes) mit zwei Befunden:
  ein veralteter CLI-Test (`--tech java` galt als unbekannt → jetzt `nope`, Java strikt ohne Treffer) und der CDP-Hit-Test-NFR
  (p95 ≤ 50 ms), der auf diesem Rechner auch **vor** S17 (Worktree auf 643f665) zwischen 44 und 66 ms schwankt – keine Regression, aber
  wackelig; nach den Review-Fixes `Uix.Driver.Java.Tests` 53 Unit + 21 Desktop und die CLI-Desktop-Klassen (12) grün, keine verwaisten JVMs.
  Neu: `Uix.Driver.Java` (§14.6), `JavaInspectionDriver` im Daemon, `ProcessArchitecture` (`IsWow64Process2`), Swing-TestApp
  `tests/TestApps/Swing` (Java-Quelle, zur Testzeit per `javac --release 17` nach `artifacts/swing-testapp`, Steuerung über stdin),
  `tests/Shared/Java/SwingTestApp.cs`, `Uix.Driver.Java.Tests` (`FakeJab` mit strikter Referenzbuchführung, Bridge-/Diagnose-/
  Vokabular-Tests, Desktop per RPC inkl. AK-J1 bei `uiScale` 1.0/1.5, Picker, Hit-Test-p95, Hänger-Isolation, JVM ohne Bridge),
  `CliJavaDesktopTests`. Router: `IReleasableHandle.Retain` (Registry pinnt gespeicherte Handles), `ClaimsAsync(…, primaryOnly)`.
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE3.md`: kein Use-after-Release, keine Freigabe auf falschem Thread, Invarianten
  12–15 eingehalten, keine UIA-/CDP-/MSAA-Regression; behoben (je mit Regressionstest, wo nachstellbar): (1) ein zwischen zwei
  Segmenten freigegebener Suchkontext lieferte still 0 Treffer → `Skipped` + Lebensdauer ungepinnter Objekte 30 s; (2) Elemente eines
  geschlossenen Fensters waren bei laufender JVM nicht veraltet → Fensterprüfung für jedes Element und in `Find`; (3) Zellen zahlten
  bis zu 16 `isSameObject` pro Knoten für die Suche nach verschobenen Objekten → strukturelle Identität vorher; (4) Diagnosen beendeter
  Prozesse blieben im Status (Prozessnamen-Cache) → an das Fenster gebunden; (5) ein Job konnte zwischen Busy-Prüfung und Einreihen am
  Watchdog vorbeirutschen → zweite Prüfung nach dem Einreihen (Rennen, kein eigener Test; Stresstest deckt den Pfad); (6) Retain/Release
  desselben Handles auf zwei Threads konnten einen Pin hinterlassen → Zustand `Pinning`; (7) strukturelle Identität prüft auch das
  Elternobjekt; (8) toter Code entfernt; (9) Dispose während des Bridge-Starts → Bridge wird nach dem Start entsorgt; (10) der Status liest
  den Zustand live, nur das Detail ist 1 s gecacht. Bewusst nicht geändert: ein gescheiterter Bridge-Start (z. B. `Windows_run` > 5 s)
  bleibt bis zum Neustart des Daemons `unavailable` (Detail nennt den Grund).
- **Entscheidungen S17:** (a) **Lazy-Start** der Bridge beim ersten `SunAwt*`-Fenster (Claim) bzw. `java::`-Selektor; Win32-Fakten
  beantworten alle anderen Fenster ohne Bridge. (b) **Genau ein Aufruf-Thread** (die DLL ist global blockiert, sobald ein EDT hängt):
  Watchdog 1 s → Busy, weitere Java-Aufrufe sofort `Timeout`, Suchen `Skipped`; UIA/CDP/MSAA laufen weiter. (c) **Referenzen:**
  transient pro Job, kanonisch in `JavaObjectTable`, gepinnt solange registriert, Freigabe nur zwischen Jobs; strukturelle Identität
  für Swing-Zellen. (d) **Claim `primary` mit Stitching** (Java besitzt seine Fenster; Picker ohne Tech zeigt Java-Elemente);
  Einstiegswurzeln transparent, nach den UIA-Kindern. (e) Eigener Hit-Test-Abstieg über Kinder-Rechtecke (die Bridge kennt nur Punkte
  unter der Maus). (f) Kalibrierung pro Fenster (JDK 23 meldet physisch, auch bei `uiScale` 1.5). (g) Diagnosen: fehlende DLL,
  Bridge in der JVM aus (Hinweis auf System-Property bzw. `jabswitch -enable`, nie ausgeführt), 32-Bit-JVM.
- **Offen nach S17:** (1) Manuell: `docs/manual-tests.md` S17-01…07 (Picker mit echter Maus, Multi-Monitor/DPI, 32-Bit-JVM, Rechner mit
  `jabswitch`, echte Swing-Apps, hängende App interaktiv, Inspector). (2) Java-Inhalt im Inspector (Badges, Diagnosen) folgt in S18.
  (3) Kein Text-/Tabellen-/Wert-Interface der Bridge (nur Rolle, Name, Beschreibung, Zustände, `vname`). (4) CDP-Hit-Test-NFR auf
  diesem Rechner wackelig (siehe oben; ggf. in S18 mit Warm-up oder Median prüfen). **Als Nächstes:** S18 Multi-Tech-Inspector &
  Abschluss (Slice-Tabelle oben, AK-X1): Tech-Badges und „Inspect with …“ (`alternateTechs`) im Baum, `attr.*`/`exists` im
  Attribut-Panel, CDP-Alternative im Generator, Treiberstatus/Diagnosen (inkl. Java) in der GUI, MCP-Hilfe und Python-Client für
  Multi-Tech, Phase-3-AKs abschließend prüfen; danach Übernahme von `SPEC-PHASE2`/`SPEC-PHASE3` in `SPEC.md` vorbereiten und der
  gesammelte manuelle Endtest Phase 1–3.

### Übergabe (Stand nach S16 · 2026-12-02)
- **Stand:** S16 (MSAA/IA2-Treiber, `SPEC.md` §8.3, AK-M1) ist fertig (Commit „feat: add the MSAA/IAccessible2 driver (S16)“).
  Tests: `dotnet build` warnungsfrei, `tools/SchemaExport --check` aktuell (keine Protokolländerung), `npm run lint`/`test` (242)/`build`
  sauber; nach den Review-Fixes Unit/Vertrag 983 Tests (der PNG-Budget-Test scheitert nur unter paralleler Last, allein grün),
  Desktop sequenziell 209 Tests grün nach dem Occlusion-Fix für Test-Edges (`Uix.Driver.Msaa.Tests` 67 inkl. Unit, `Uix.Driver.Cdp.Tests`
  135 + 1 bewusst übersprungener Hit-Test-NFR bei verdecktem Edge, `Uix.Cli.Tests` 48). Neu: `Uix.Driver.Msaa` (§14.5), `MsaaInspectionDriver` im Daemon, `Uix.TestApp.Msaa`
  (rohes Win32-Fenster, eigener `IAccessible`/IA2-Server per `[GeneratedComClass]`, Hänger/langsame Getter/Entfernen über benannte
  Events, optional ein Win32-Kindfenster `Hilfe`), `Uix.Driver.Msaa.Tests` (Unit/Vertrag; Desktop: Treiber, Lebenszyklus, Router per RPC inkl. AK-M1 und Picker),
  `CliMsaaDesktopTests`; `WorkerPool`/`WorkerDispatcher` generisch in `Uix.Platform.Windows/Threading` (Tests nach
  `Uix.Platform.Windows.Tests` verschoben).
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE3.md`: Invarianten 12–15 eingehalten, keine UIA-/CDP-Regression; behoben (je mit
  Regressionstest): (1) DPI: In-Process-Proxys (Win32-Standardcontrols) melden physisch, wurden aber umgerechnet → Kalibrierung pro
  Fenster; (2) gebundene Pfad-Identitäten zeigten nach einer Umordnung das alte Objekt → nur Objektidentitäten binden; (3) `keepAlive`
  hielt Lanes beendeter Prozesse ewig offen → nur bei lebendem Prozess; (4) `ChildAt` las nur `index + 1` Einträge, gefilterte Einträge
  verschoben den Index → volle gefilterte Liste wie Walker/`Children` (mit der TestApp nicht nachstellbar, kein eigener Test);
  (5) eine Freigabe konnte eine gerade geschlossene Lane neu öffnen → `existingLaneOnly`; (6) Objekte in Win32-Kindfenstern hatten einen
  Pfad ohne Fensterkette (Generator/Hit-Test uneins) → Fensterkette im Pfad, Client-Erkennung per `OBJID_CLIENT`; (7) Watchdog-Budget
  der Lane kürzer als das Suchlimit → längstes Limit. Bewusst nicht geändert: Freigaben einer Overflow-Lane können sich bis zum nächsten
  Aufruf dort verzögern; `enabled` erwartet wie bei CDP ein JSON-`false`.
- **Entscheidungen S16:** (a) **Rohe Vtbl-Aufrufe** statt der CsWin32-Wrapper (die werfen bei Fehler-HRESULTs; „Element weg“ ist hier
  Normalfall), IA2 als `[GeneratedComInterface]` mit exakter IDL-Vtable. (b) **Referenzen nur für registrierte Elemente mit
  Objektidentität:** Suchen der Selektor-Engine binden nichts (Treffer sind Daten mit Strukturpfad), erst Inspektionsaufrufe binden
  lazy im Apartment ihrer Lane, und nur bei IA2-`uniqueID`;
  fremdes/beendetes Apartment → Neuauflösung über den Pfad mit Prüfung von Rolle und `uniqueID`. (c) **Freigabe per Queue** auf der
  eigenen Lane (`WakeForRelease`), `keepAlive` hält Lanes mit gebundenen Referenzen offen, solange der Zielprozess lebt; die Registry behält bei gleichem Handle den
  gespeicherten Eintrag. (d) **Claim `supplement` ohne Stitching** für jedes Fenster fremder Prozesse (nur Win32-Fakten); `alternateTechs`
  nennt `msaa`. (e) Einstiegswurzel `OBJID_CLIENT`; eine reine IA2-Rolle ersetzt die MSAA-Rolle. (f) UIA behält die beim Poolstart
  erzeugte Desktop-Lane (`LazyDesktopLane` nur für MSAA).
- **Nebenbefunde:** (0) Ganz verdeckte Chromium-Fenster (hier eine maximierte App des Users) gelten per Native-Window-Occlusion als
  verborgen und zeigen per UIA keinen Seiteninhalt → Test-Edges starten mit `--disable-features=…,CalculateNativeWinOcclusion`. (1) Edge 139 übergibt beim Start an einen neuen Browser-Prozess (der gestartete endet mit 0) → `EdgeSession` nimmt
  den Prozess am DevTools-Port; abgebrochene Läufe hatten verwaiste Test-Edges hinterlassen, die die nächsten CDP-Tests störten.
  (2) Nach dem verwalteten UIA2-Client im selben Prozess dauerte eine desktopweite UIA3-Suche mit hängender App 8 s statt < 2 s; die
  Klassenreihenfolge von xUnit hängt vom Assembly-Pfad ab → `Uix.Driver.Uia.Tests` hat eine feste Reihenfolge mit UIA2 zuletzt
  (`ClassOrder.cs`). Der Daemon mischt UIA2 und UIA3 nie.
- **Offen nach S16:** (1) Manuell: `docs/manual-tests.md` S16-01…05 (DPI-unaware Server auf skaliertem Monitor, Picker mit
  `--tech msaa`, Firefox/Thunderbird mit IA2, klassische Win32/Office-Apps, Inspector-Pfad). (2) Uix' UIA-Treiber vergibt den einfachen
  Listeneinträgen des UIA-MSAA-Proxys dieselbe `elementId` wie der Liste (Proxy-RuntimeIds); betrifft nur UIA, ggf. in S18 ansehen.
  (3) MSAA-Inhalt im Inspector (Badges, „Inspect with msaa“) folgt in S18. (4) Kein IA2-Text/Tabellen-Interface (nur Rolle, Zustände,
  Attribute, `uniqueID`). **Als Nächstes:** S17 Java Access Bridge (`Uix.Driver.Java`, `SPEC.md` §8.4, AK-J1/J2): eigener
  Thread mit Message-Loop hinter `IJabApi` (Probe §14.3), `releaseJavaObject` auf diesem Thread (Vorbild: Freigabe-Queue und
  `MsaaDiagnostics` aus S16), Claims für `SunAwt*`-Fenster, Swing-TestApp per `javac` (Bridge pro JVM per System-Property, nie
  `jabswitch`); Router-Anbindung wie `MsaaInspectionDriver`/`CdpInspectionDriver`, Tests wie `Uix.Driver.Msaa.Tests` plus `FakeJab`.

### Übergabe (Stand nach S15 · 2026-12-02)
- **Stand:** S15 (Chromium/CDP-Treiber, `SPEC.md` §8.2, AK-C1…C3) ist fertig (Commit „feat: add the Chromium/CDP driver (S15)“). Tests nach einem Clean-Build:
  `dotnet build` warnungsfrei, `tools/SchemaExport --check` aktuell (keine Protokolländerung), `npm run lint`/`test` (242)/`build` sauber,
  voller sequenzieller .NET-Lauf nach den Review-Fixes 1118 Tests grün, 0 übersprungen (NFR CDP: `tree.children` bei 500 Kindern ~31 ms,
  Hit-Test p95 ~30 ms). Neu: `Uix.Driver.Cdp.Tests` – Unit/Vertrag/Protokoll ohne Browser
  (`CdpMethodsContractTests`, `CdpConnectionTests`, `CdpDiscoveryTests`, `CdpGeometryTests`, `PageWindowMapperTests`,
  `CdpDriverProtocolTests` gegen `FakeCdpBrowser`) und Desktop gegen ein privates Edge (`CdpDesktopTests` inkl. AK-C1/AK-C2 bei 1,0,
  `CdpScaled…`/`CdpZoomed…`/`CdpScaledZoomed…` für AK-C2, `CdpTabsDesktopTests`, `CdpFailureDesktopTests` = AK-C3, `CdpNfrDesktopTests`);
  `CliCdpDesktopTests` (echte `uix.exe`, Auto-Discovery), `TcpListenersTests`, Architektur-Regel für `Uix.Driver.Cdp`.
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE3.md`: Invarianten 12–15 eingehalten; behoben (je mit Regressionstest,
  `CdpRegressionTests` u. a.): (1) tiefe DOMs überschritten die JSON-Tiefe 64 → Seite galt als hängend; (2) nach Navigation traf ein
  alter Handle über eine wiederverwendete `backendNodeId` ein fremdes Element → `loaderId` im Handle; (3) ein abgebrochener Aufrufer
  brach einen geteilten Snapshot für alle ab; (4) Wettlauf beim „hängend“-Flag; (5) nicht abgebildete Fehlertypen (geschlossene
  Verbindung, unerwartetes JSON) bei Pfad/Describe/Hit-Test/Suche; (6) Discovery-Probe warf bei exotischen lokalen Servern;
  (7) DOM-Agent blieb an (`DOM.disable` in die Allowlist); (8) abgebrochenes Send beendete die Verbindung; (9) doppeltes Dispose;
  (10) AX-Fehler machte `name` still leer; (11)/(12) Status-Cache und kein Claim-Abruf für Nur-Ergänzungs-Treiber im Picker;
  (13) Edge/Profil-Leck bei fehlschlagender Fixture-Initialisierung; (14) WebSocket ohne Proxy; (16) `EnsureAllowed` prüft auch
  `waitForDebuggerOnStart: false` und `flatten: true`.
- **Entscheidungen S15:** (a) **Andockpunkt = äußerstes Fenster des Browser-Prozesses** über dem Render-Widget (Edge/Chrome: Top-Level),
  weil das Render-Widget kein UIA-Element hat (Befund, `SPEC.md` §4.2 Fußnote); das Render-Widget liefert nur den Viewport-Ursprung.
  (b) **Baum aus `DOM.getDocument { pierce }`, Rechtecke aus einem `DOMSnapshot` pro Session** (Geräte-Pixel, dokument-relativ, mit
  Scroll und `overflow` fürs Clipping), Frame-Versatz über `DOM.getBoxModel` der Owner; OOPIFs über Auto-Attach (nur `iframe`, nie
  pausiert), unter den Owner gehängt. (c) **Seiten↔Fenster ohne UIA:** Sichtbarkeit und Viewport-Größe gegen die Render-Widgets,
  Gleichstand über `Browser.getWindowForTarget`-Bounds; Hintergrund-Tabs am selben Fenster, `isOffscreen` ohne Rechteck.
  (d) **Snapshots kurz gecacht** (Suchen 300 ms, Describe/Properties ≤ 100 ms), AX-Name/-Rolle nur bei Bedarf. (e) **Hänger:** 2 s pro
  Kommando, danach schlägt die Session sofort fehl, bis sie antwortet; in Suchen `PartialResult`. (f) **Verfügbarkeit** aus einem
  Desktop-Scan (≤ 2 s alt; nur der allererste Aufruf wartet ≤ 1,5 s, der Daemon startet ihn im Hintergrund); konfigurierte, nicht
  erreichbare Endpoints im `detail` und als `PartialResult`. (g) `uix status` zeigt den `detail` auch bei bereiten Treibern.
- **Offen nach S15:** (1) Manuell: `docs/manual-tests.md` S15-01…06 (Alltagsbrowser, zwei Monitore, WebView2, Pinch-Zoom). (2) WebView2
  ist nur über die generische Andock-Regel abgedeckt (lokal keine WebView2-App mit Debug-Port im Test). (3) `isOffscreen` clippt an
  `overflow` ≠ `visible`, nicht an `clip-path`/Transforms; CSS-Transforms an iFrames best effort. (4) Hit-Test braucht das Fenster
  oben (`WindowFromPoint`); Picker-Übergabe für CDP nur mit `--tech cdp` (Claim `supplement`). (6) Ein `attachToTarget`, das erst nach
  seinem Timeout gelingt, hinterlässt eine Session im Browser, bis die Verbindung endet (selten, harmlos). (5) S18: CDP-Alternative im Generator für
  UIA-Elemente in Chromium-Inhalt, Badges/„Inspect with …“ im Inspector. **Als Nächstes:** S16 MSAA/IA2 (`Uix.Driver.Msaa`,
  `SPEC.md` §8.3, AK-M1): generischer `WorkerPool` mit STA-Lanes nach `Uix.Platform.Windows/Threading`, IA2 als
  `[GeneratedComInterface]`, `Uix.TestApp.Msaa`; Vorbild für Router-Anbindung und Tests ist `CdpInspectionDriver` + `Uix.Driver.Cdp.Tests`
  (Fake-Transport → für MSAA eine Fake-`IAccessible`-Schicht).

### Übergabe (Stand nach S14 · 2026-12-02)
- **Stand:** S14 (Driver-Router und Multi-Tech-Selektoren, `SPEC.md` §2.3, §4, §5.1.3–§5.14, §6.7.2) ist fertig und committet. Vorher liefen die
  Probes (§14.3). Tests nach einem Clean-Build: `dotnet build` warnungsfrei, `tools/SchemaExport --check` aktuell, voller sequenzieller
  Lauf nach den Review-Fixes 977 .NET-Tests grün, 0 übersprungen (zwei exakte Capability-Listen in `Uix.Cli.Tests` um `multitech`
  ergänzt; auch der sonst wackelige Hänger-Timing-Test war in beiden vollen Läufen grün), Web (Vitest) 242, `npm run lint` sauber. Neu: `MultiTechSelectorTests` (Core, inkl. AK-T1 auf
  Engine-Ebene), `MultiTechRoutingTests` (Router mit Fakes, RPC), `MultiTechDesktopTests` (AK-T2: echtes UIA, `FakeForeignDriver` am
  Panel `ForeignHostPanel` der WinForms-TestApp, Picker-Übergabe über die Fake-Plattform, AK-T1 auf dem echten Desktop), CLI-/MCP-Tests
  für `tech`. Bekannt: `PngEncoderTests.Full_hd_encodes_within_the_budget` reißt sein Zeitbudget gelegentlich unter paralleler Last
  (isoliert grün, von S14 unberührt).
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE3.md`: keine Regression ohne `tech::`; behoben (je mit Regressionstest): (1) die
  Registry gab ein *wiedergefundenes* Handle frei, weil der Router jedes Mal einen neuen Wrapper übergab – jetzt Wertgleichheit
  (Blocker für JAB/COM ab S16/S17); (2) die negative Claim-Antwort eines Treibers verfiel nie, sobald ein anderer Treiber das Fenster
  beanspruchte – jetzt Ablauf pro Treiber; (3) nur unerreichbare Einstiegswurzeln ergaben zusätzlich `NoForeignContent` – jetzt nur
  `PartialResult`; (4) `>>` über die Grenze übersprang verschachtelte Hosts, obwohl ein äußerer Host ohne eigenes Fenster keine
  Einstiegswurzeln hat (WebView2 in einem fensterlosen WPF-Pane) – über eine Grenze wird jetzt jeder Host durchsucht; (5) ein
  treibereigener Timeout (`TaskCanceledException`) umging den UIA-Fallback – Filter jetzt auf den Abbruch des Aufrufers;
  (6) `ElementFromHandleAsync` normalisiert auf die Control View wie der Hit-Test; (7) `alternateTechs` nennt nur bereite Treiber.
- **Entscheidungen S14:** (a) **Kreuzung in der Suche, nicht in den Kontexten:** `CrossTech.FindAsync` holt pro Host die
  Einstiegswurzeln (`AttachAsync`) und sucht darunter; Kontexte bleiben die Hosts (`:nth` pro Host, Anker erben den Fremd-Tech und
  kreuzen genauso). Bei `>` über die Grenze ist die Verschachtelung unbekannt (Treffer pro Host nacheinander). (b) **Einstiegswurzeln**
  sind im Baum sichtbar, in Selektoren transparent und nicht adressierbar; die Generator-Kette ist Host-Pfad bis zum Andockpunkt plus
  Fremdpfad ohne Wurzeln, deshalb passt `andockpunkt > tech::kind` zur `>`-Semantik. (c) **`[key]`** prüft `GetAttribute(key) is not
  null`; UIA meldet leere Werte als `null`, das Modell bietet leere Namensraum-Attribute als `exists` an. (d) **Router als
  `IElementService`** (`RoutedElementService`, plattformneutral; `UiaElementService` ist der Router mit UIA als Host); Treiber hinter
  `IInspectionDriver`, Fensterfakten hinter `IWindowProbe`; Claims gecacht (positive solange das Fenster mit gleicher PID/Klasse lebt,
  negative 5 s); `ForgetIfStale` nimmt einen Delegaten (auch synchron werfende Treiber). (e) **`ElementStaleException`/
  `ElementAccessDeniedException`** liegen jetzt in `Uix.Core.Drivers` (Fremdtreiber referenzieren `Uix.Driver.Uia` nicht).
  (f) **`DaemonServerOptions` ohne `Drivers`:** `system.hello` leitet `drivers` (bereite) und `driverStatus` aus dem Element-Service ab.
  (g) `uix.exe` registriert in S14 noch keinen Fremdtreiber; `FakeForeignDriver` gibt es nur in Tests.
- **Offen nach S14:** (1) Manuell: `docs/manual-tests.md` S14-01/02. (2) Konfiguration (`config.json`, Treiberliste) kommt mit dem ersten
  echten Fremdtreiber in S15. (3) `alternateTechs` wird nur bei Registrierung über Baum/Pfad/Hit-Test/Describe gesetzt, nicht bei
  Selektor-Treffern (synchron, ohne Claims). (4) Für JAB (S17): eine Freigabe kann mit einem laufenden Aufruf auf dem alten Handle
  konkurrieren – der Treiber braucht kanonische Handles bzw. Referenzzählung. (5) Die Normalisierung des Andockpunkts (Review (6)) ist
  ohne reines Raw-View-Fenster in den TestApps nicht per Desktop-Test belegt. **Als Nächstes:** S15 Chromium/CDP (`Uix.Driver.Cdp`, `SPEC.md` §8.2, Probe-Ergebnisse
  §14.3, AK-C1…C3).

### Übergabe (Stand nach S13 · Phase 2 abgeschlossen · 2026-12-01)
- **Stand:** S13 (Python-Client `uix-client`, §13, `SPEC.md` §7.7/§7.7.6) ist fertig und committet; damit sind **alle Slices
  von Phase 2 (S10–S13) umgesetzt** und AK-S1…AK-P2 automatisiert abgesichert, soweit möglich. Tests nach einem Clean-Build
  (`artifacts/bin`, `artifacts/obj`, `dist/` gelöscht): `dotnet build` warnungsfrei, `tools/SchemaExport --check` aktuell (inkl. der
  Python-Dateien), `npm run lint`/`build` sauber, Web (Vitest) 242, .NET Unit/Contract 775 (neu: `PythonClientContractTests`,
  `Uix.Python.Tests` mit 5 Fällen, die zusammen ~70 Python-Tests ausführen), voller sequenzieller Desktop-/CLI-Lauf 121 Tests, 120 grün
  (neu: `PythonClientDesktopTests`), rot nur der bekannte Hänger-Timing-Test (`UiaSelectorDesktopTests.A_hung_app_is_skipped…`,
  8,3 s im Modul-Lauf, siehe Offen S12a (3); auftragsgemäß nicht weiter untersucht). `pip install ./python` in ein frisches venv (mit
  Netz für `setuptools` in der Build-Isolation) installiert nur `uix-client`.
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE2.md`: keine Blocker; behoben (mit Regressionstests): (1) `close()` aus einem
  Notification-Callback ließ Pipe- und Event-Handles offen (der Leser-Thread konnte sich nicht selbst joinen) – jetzt übernimmt ein
  eigener Thread Join und Freigabe; ein Client-Aufruf im Callback wirft `RuntimeError` statt zu verklemmen; (2) `daemon.json` (pro
  User) konnte auf den Daemon einer anderen Sitzung oder Protokollversion zeigen – jetzt nur mit passender Version und Sitzungs-Pipe;
  (3) Autostart nahm per `shutil.which` auch `uix.cmd` bzw. eine `uix.exe` im Arbeitsverzeichnis – jetzt eigene PATH-Suche nach
  `uix.exe`; (4) Pipe-Fehler nach dem Autostart als `DaemonNotFoundError`, `WAIT_FAILED` als Fehler statt geordnetem Ende,
  `remove_notifications(queue)`, Test für Antworten über viele 64-KB-Lesevorgänge (3000 Kinder).
- **Entscheidungen S13:** (a) **Generator in C#** (`PythonClientGenerator`) direkt aus dem Schema-Text, Hash wie beim TS; Contract-Test
  per Datei-Link in `Uix.Protocol.Tests` (kein Exe-Verweis). (b) **Drei generierte Dateien** (`protocol`, `methods`, `errors`) plus
  `_errors_base.py`, damit die Fehlerklassen ohne Import-Zyklus generiert werden. (c) **Leser- und Schreiber-Thread** statt
  synchroner Writes: `send()` blockiert nie, `timeout=` greift auch bei voller Pipe; `close()` drainiert ≤ 200 ms. (d) **Explizite Pipe
  ohne Autostart**, Sitzungs-Pipe als letzte Discovery-Stufe. (e) **Test-Hooks im .NET-Host** statt eines Python-Fake-Servers:
  hängendes `tree.ancestors` (zählt Abbrüche) und `highlight.show`-Label `test:children=N` als Steuerkanal für `wait_for`. (f) **AK-P1**
  automatisiert über ein Wheel aus einer Kopie und `pip install --no-index` in ein frisches venv. (g) `wait_for(count=1)` als
  Mindestzahl; semantische Selektorfehler als `SelectorSyntaxError` mit Position der Diagnose.
- **Offen nach S13 / Phase 2:** (1) **Manueller Endtest** von Phase 1 und 2 (`docs/manual-tests.md`: Schnelldurchläufe Phase 1 und
  Phase 2, dann S1…S13). (2) Danach `docs/archive/SPEC-PHASE2.md` in `SPEC.md` übernehmen (Kopfzeile der Phase-2-Spec). (3) Flaky
  Hänger-Timing-Tests wie nach S12a (3). (4) Python: kein Auto-Reconnect nach Daemon-Verlust (neuer `connect()` nötig), keine
  Client-seitige Prüfung des Pipe-Server-Besitzers (wie `smoke.py`), Strg+C während eines Aufrufs nur manuell geprüft (S13-03);
  Python 3.11 nicht automatisiert getestet (lokal 3.12, Code ohne 3.12-Syntax). **Als Nächstes:** Endtest des Users.

### Übergabe (Stand nach S12b · 2026-12-01)
- **Stand:** S12b (Anker im Inspector) ist fertig und committet; damit sind S10–S12 umgesetzt, offen ist nur **S13 Python-Client**
  (`SPEC.md` §7.7, AK-P1/AK-P2). **S12a-Nachprüfung bei entsperrter Sitzung:** voller sequenzieller Desktop-/CLI-Lauf
  119 Tests, 118 grün, 0 übersprungen; rot nur der bekannte Hänger-Timing-Test (`UiaSelectorDesktopTests.A_hung_app_is_skipped…`,
  8,3 s statt < 2 s im Modul-Lauf, siehe Offen S12a (3)). Alle sperrbedingten Fehler aus S12a (Hit-Test/Picker, Overlay, Screenshot,
  `uix at`) sind damit grün. Tests nach S12b: .NET Unit/Contract 761, Web (Vitest) 242, Inspector-Desktop 7 (neu:
  `Pick_anchor_adds_a_spatial_anchor_and_validates`), voller sequenzieller Desktop-/CLI-Lauf nach S12b 120 Tests, 119 grün, rot nur
  derselbe Hänger-Timing-Test; `dotnet build`/`npm run lint` warnungsfrei,
  `tools/SchemaExport --check` aktuell. Kein Protokoll-Delta (S12b nutzt nur `selector.anchor`/`build`/`validate` aus S12a).
  Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE2.md`: keine Blocker; behoben (mit Regressionstests): (1) scheiterte ein Panel-Build,
  während `selector.anchor` lief, blieb „Adding the anchor …“ für immer stehen – jetzt bricht der Build-Fehler den Anker-Pick ab, und
  eine Antwort bei nicht synchronem Panel wird als Fehler gemeldet; (2) Test für einen Panel-Edit während `selector.anchor`;
  (3) Ergebnis-Meldung und „Cancel anchor pick“ liegen außerhalb des gesperrten Fieldsets (bei „out of sync“ bedienbar);
  (4) ein erneut gepickter, abgehakter Anker wird wieder eingeschaltet statt als Duplikat abgelehnt; (5) kein „Pick anchor“ am
  Fenster-Segment (Kontext Desktop, jedes Element liegt im Fenster); (6) eigene Meldung während eines Relinks; (7) Fake-`near` setzt
  `maxDistance` nur über 100 px (wie der Daemon); eindeutige ARIA-Namen der Anker-Listen in Panel und Validate.
- **Entscheidungen S12b:** (a) **Pick-Zweck im `PickController`** statt eines zweiten Pickers: `start(anchorFor)`, Zustand
  `anchorFor` für Statusleiste/Banner, eigene Abbruchmeldungen „… The selector is unchanged.“, Anker-Picks gehen an `onAnchorPicked`
  (kein `applyPick`, kein Reveal). (b) **`addAnchor` im `SelectorEditor`** mit eigenem Abbruch; Text-Edit, Relink, Load und
  Verbindungsabbruch brechen ihn ab, ein Panel-Edit während `selector.anchor` ebenfalls (der Anker käme sonst auf ein anderes Modell).
  (c) **Anker sofort ins Modell**, Text per einem `selector.build` ohne Entprellung (AK-A2); Validierung wie gehabt entprellt.
  (d) **Anker-Sektion** auch ohne Capability sichtbar, wenn das Segment schon Anker hat (Relink), dann ohne „Pick anchor“ – analog zu
  `~=` in S11. (e) Fake-Daemon: rekursiver Parser über die Tokenizer-Tokens, Geometrie wie `SPEC.md` §5.8, `formTree()`;
  `TestDaemon` meldet `spatial`. (f) `useSyncExternalStore` bekommt den Getter auch als Server-Snapshot (nur für Render-Tests mit
  `renderToStaticMarkup`). (g) Zusammengesetzte Status-/Ergebnistexte sind je ein Textknoten (exakte UIA-Namen in Desktop-Tests).
- **Offen nach S12b:** (1) Manuell: `docs/manual-tests.md` S12b-01…05 (echter Picker, Optik, DPI). (2) Flaky Hänger-Timing-Tests wie
  nach S12a (3). (3) AK-A2 „≤ 100 ms“ ist strukturell abgesichert (kein Timer zwischen Anker und Build, Vitest); im E2E-Test nur grob
  messbar (Picker, Generator und UIA-Polling liegen dazwischen). **Als Nächstes:** S13 Python-Client (`python/`, Codegen in
  `tools/SchemaExport`, `ctypes`-Overlapped-Pipe, `wait_for`, opt-in `uix.pytest`; `SPEC.md` §7.7, AK-P1/AK-P2).

### Übergabe (Stand nach S12a · 2026-12-01)
- **Stand:** S12a (räumliche Anker, `labeledby`, Generator-Schritt 4b, `selector.anchor`) ist fertig und committet. Tests: .NET
  Unit/Contract 761, Web (Vitest) 195, `dotnet build`/`npm run lint` warnungsfrei, `tools/SchemaExport --check` aktuell. **Desktop:** Der
  volle sequenzielle Lauf (119 Tests) fand die Windows-Sitzung **gesperrt** vor (`LogonUI.exe`, Hit-Tests treffen
  `LockScreenBackstopFrame`): 90 grün, 2 übersprungen, 27 rot – davon 3 echte Anpassungen (Capability-Listen um `spatial`, Generator
  wählt für den dritten „Löschen“ jetzt `:below(text[name="Links"])` statt `:nth(3)`), danach grün; 23 rein sperrbedingt (Hit-Test/Picker,
  Overlay, Screenshot-Pixel, `uix at`), 1 der bekannte Hänger-Timing-Test. Alle neuen S12a-Desktop-Tests (Treiber, AK-A1-Generator, AK3-Audit,
  CLI) sind grün; `UiaSelectorDesktopTests`, `SelectorGeneratorDesktopTests`, `CliSelectorDesktopTests` nach den Review-Fixes erneut
  komplett grün. **Ein voller Desktop-Lauf in entsperrter Sitzung steht aus** (erster Schritt im S12b-Chat).
  Review per Sub-Agent: keine Blocker; behoben (mit Regressionstests): (1) ein Anker-Text, der nur als Teil des Gesamttexts parst
  (`text, 5`, `text) >> button:near(text`), schmuggelte ohne Fehler Struktur in `selector.build` – jetzt Fehler mit Position;
  (2) Verschachtelung nach einem Anker-`>>`-Segment galt als disjunkt – jetzt aus `FindResult.Containers` (der Folgeschritt sucht nicht doppelt);
  dazu kanonischer Anker-Text in Warnungen, `MissingBounds` ohne Doppelzählung, kein `labeledby` für Top-Level-Fenster im Modell.
  **Als Nächstes:** S12b (Inspector: Anker im Attribut-Panel, „Pick anchor“ über `selector.anchor`, Anker-Zählung im Validate-Ergebnis;
  `SPEC.md` §7.9.2, AK-A2).
- **Entscheidungen S12a:** (a) **Anker-AST** als `Segment.Spatial` mit relativem `SelectorAst` (Kombinator des ersten Schritts =
  `>`/`>>`), ausgewertet über dieselbe Matcher-Funktion (`RunAsync`) mit dem Kontext als Start – eine Engine, keine zweite Semantik.
  (b) **Rechtecke** aus dem vorhandenen Summary-CacheRequest (`NodeBounds`, kein Extra-Roundtrip). (c) **`labeledby` bei Bedarf** über
  `IDriver.FindAsync(…, keys, …)` (Default-Interface-Methode) und `withLabels` im UIA-Treiber; Label-Name live gelesen.
  (d) **Schritt 4b** nur bei eindeutigem Fenster-Anker und nach dem Zwischen-Anker; Profilfelder `LabelRoles`/`LabelKeys`.
  (e) **`selector.anchor`**: `SpatialAnchorGenerator` (Relation in Generator-Reihenfolge, sonst `near` mit aufgerundetem Abstand);
  Ziel/Anker kommen frisch aus der Registry (ohne Label), Anker-Selektoren nutzen daher nie `labeledby`. (f) **Protokoll additiv:**
  `anchors` fehlt ohne Anker (v1-Form unverändert), `SegmentResult.anchors` gemäß Spec (nicht `anchorCandidates`). (g) **TestApp:**
  Gruppe „Formular“ (`AnchorForm`), Fenster 860 px hoch; `LabeledOnlyTextBox`, weil WPF den Label-Text sonst in `Name` kopiert.
- **Offen nach S12a:** (1) Voller Desktop-Lauf in entsperrter Sitzung (siehe Stand). (2) Manuell: `docs/manual-tests.md` S12a-01…05.
  (3) **Flaky Hänger-Tests** (`UiaSelectorDesktopTests.A_hung_app_is_skipped…`, `UiaWorkerLaneDesktopTests.Hung_app_does_not_block…`):
  Befund der zeitlich begrenzten Analyse – nur im Lauf des ganzen Projekts `Uix.Driver.Uia.Tests` (6–8 s statt < 2 s), als Klasse bzw.
  einzeln grün (auch in diesem Slice: Klasse 13/13), auch auf dem Stand vor S11; welcher der beiden scheitert, hängt von der
  Testreihenfolge ab. Keine geteilte Lane (jeder Test hat einen eigenen `UiaDriver`), TestApps werden per Kill beendet (FlaUI
  `Close` wartet bei einer hängenden App bis zu 5 s, dann Kill). Vermutung: ein Zustand zwischen den Hänger-Tests (z. B. Ghost-Fenster
  einer > 5 s hängenden App oder spät laufende Kill-Wartezeit); nicht gefixt. (4) Ein Anker an einer zufällig eindeutigen
  Gruppenüberschrift (`:below(text[name="Links"])`) ist laut Spec besser als `:nth`, kann aber layoutempfindlich sein – im Endtest
  bewerten. (5) `AnchorCounts` sind bei `maxResults` + 1 (`StopAfter`) unvollständig (dokumentiert); `ReadLabel` schluckt Fehler
  (Label gilt dann als fehlend).

### Übergabe (Stand nach S11 · 2026-11-29)
- **Stand:** S11 (unscharfe Treffer `~=`) ist fertig und committet. Automatisierte Tests: .NET Unit/Contract 678, Desktop/CLI 115
  (sequenziell; neu: `uix validate` mit `~=` gegen die WPF-TestApp, Operator/Schwellwert im Inspector), Web (Vitest) 194; `dotnet
  build` und `npm run lint` warnungsfrei, `tools/SchemaExport --check` aktuell. Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE2.md`:
  keine Blocker; behoben (mit Regressionstests): (1) das Schwellwertfeld übernahm beim Segmentwechsel einen halb getippten Entwurf
  (`key` pro Segment), (2) `00.5`/`01` wurden still akzeptiert – jetzt Syntaxfehler gemäß Grammatik `digit ['.' digit{1,3}]` (Parser
  und `parseThreshold`), (3) ein einzelnes Surrogate schaltete NFC für den ganzen Wert ab (jetzt erst U+FFFD, dann NFC).
  **Als Nächstes:** S12a (Anker: Engine, Protokoll, CLI, Generator; `SPEC.md` §5.8, §5.9, §5.12, §6.7.1).
- **Entscheidungen S11:** (a) **`FuzzySimilarity` in `Uix.Core`** (treiberneutral), Matcher normalisiert den Filterwert einmal pro
  Auswertung; `~=` wird nie delegiert. (b) **`k` dezimal** (`(1 − 0.8) · 10` ist in `double` 1.999…). (c) **Vorfilter:** Längen- und
  Häufigkeits-Untergrenze vor dem Band; NFC-Prüfung nur, wenn ein Zeichen ≥ U+0300 vorkommt (darunter ist Text immer NFC, vom Review
  gegen die Unicode-Daten geprüft). (d) **`Optimize=true` für `Uix.Core`** plus `AggressiveOptimization` (Debug brauchte ~60 der 100 ms
  des NFR, optimiert ~30 ms). (e) **Modell:** geschriebenes 0.8 → `threshold` fehlt; `selector.build` prüft den Schwellwert bei `fuzzy`
  (`InvalidParams`) und ignoriert ihn sonst; der Generator erzeugt nie `~=`. (f) **Inspector:** `~=` nur mit Capability `fuzzy` (oder wenn
  schon genutzt), unbekannte Operatoren bleiben in der Auswahl stehen (§2), Operatorwechsel entfernt den Schwellwert, das Feld hält
  halb getippte Werte lokal. `TestDaemon` meldet `fuzzy`.
- **Offen nach S11:** (1) Nur manuell: Editor-Optik, Warnung, Feldverhalten, Claude Code mit `~=` (`docs/manual-tests.md`
  S11-01…04). (2) Ein Vergleich mit nur einer sehr langen Seite und sehr niedrigem Schwellwert ist nicht abbrechbar (SPEC-PHASE2
  §4.2). (3) **Flaky:** Die Hänger-Timing-Tests in `Uix.Driver.Uia.Tests` (`UiaSelectorDesktopTests.A_hung_app_is_skipped…`,
  `UiaWorkerLaneDesktopTests.Hung_app_does_not_block…`) überschreiten im Modul-Lauf derzeit ihr 2-s-Budget (~6–8 s), isoliert bzw. als
  Klasse grün – auch auf dem unveränderten Stand nach S10 (Gegenprobe im Worktree), also keine S11-Regression; vermutlich
  Reihenfolge/Zustand zwischen den Hänger-Tests, in S12a untersuchen.

### Übergabe (Stand nach S10 · 2026-11-29)
- **Stand:** S10 (Element-Screenshots) ist fertig und committet. Automatisierte Tests: .NET 694 (Unit/Contract 581, davon 44 in
  `Uix.Mcp.Tests`; Desktop/CLI 113, sequenziell, keine übersprungen), Web (Vitest) 162; alle grün, `dotnet build` und `npm run lint`
  warnungsfrei, `tools/SchemaExport --check` aktuell. Review per Sub-Agent gegen `CLAUDE.md`/`SPEC-PHASE2.md`: keine Blocker; behoben (je
  mit Regressionstest, wo prüfbar): (1) `uix screenshot` mit Syntaxfehler endete mit Exit 2 statt 1, (2) ein Kindfenster eines anderen
  Prozesses im Fenster des Elements (WebView2, UWP-CoreWindow unter ApplicationFrameHost) galt als Verdeckung – jetzt zählt auch der
  Besitzer des Top-Level-Fensters (`WindowProbe.ProcessIdsAt`, `GetAncestor(GA_ROOT)`), (3) ein später verweigertes
  `WDA_EXCLUDEFROMCAPTURE` (Pool-Overlays entstehen bei Bedarf) wird jetzt im Moment des Fehlers geloggt
  (`HighlightOverlay.CaptureExclusionRefused`), (4) höchstens eine Aufnahme gleichzeitig (bis ~0,5 GB bei 8192²), (5) nicht
  schreibbares `--out` ergibt Exit 1 statt Absturz, (6) „Refresh“ im Inspector nimmt das gezeigte Element auf.
  **Als Nächstes:** S11 (Fuzzy `~=`, `SPEC.md` §5.7).
- **Entscheidungen S10:** (a) **Bildschirm statt Fenster:** GDI-`BitBlt` vom Bildschirm-DC (`CAPTUREBLT`) – zeigt, was der User sieht,
  spricht die Ziel-App nie an; Verdeckung wird nur gemeldet (`occluded`). (b) **Overlays per `WDA_EXCLUDEFROMCAPTURE`** auf jedem
  Overlay-Fenster: wirkt mit Color-Key-Rahmen und Alpha-Label (Desktop-Test mit Gegenprobe); kein Hide/`DwmFlush`-Fallback nötig.
  (c) **Eigener Box-Filter statt `StretchBlt`/`HALFTONE`** (verschob einfarbige Flächen um bis zu 18 Stufen). (d) **Eigener PNG-Encoder**
  (`ZLibStream`, CRC-32, adaptive Filter) statt WIC/System.Drawing: keine Abhängigkeit, kein COM, deterministisch; dafür
  `Optimize=true` für `Uix.Platform.Windows` (Debug-Build sonst > 300 ms für Full HD). (e) **`structuredContent` ohne `data`** bei
  `uix_element_screenshot` (bewusste Ausnahme von S9 (c)); Text vor dem `ImageContent`. (f) **Inspector:** Vorschau automatisch zur
  Auswahl (480 px, Abbruch wie Properties), nur mit Capability `screenshot`; `data:`-URL unter der unveränderten CSP.
  (g) **TestApp:** Farbfläche `ColorSwatch` (Label mit vier Rechtecken – Panels/Shapes haben keinen Automation-Peer) und
  `--software-rendering`, weil hardware-gerenderter WPF-Inhalt in automatisierten Sitzungen weiß war (auch per `PrintWindow`).
- **Offen nach S10:** (1) Nur manuell prüfbar: DPI 100/150 % auf zwei Monitoren, hardware-gerenderte WPF-Apps, Nebenwirkung im
  Snipping Tool, Bild kommt in Claude Code beim Modell an (`docs/manual-tests.md` S10-01…07). (2) HDR-Monitore/DRM nur dokumentiert.
  (3) Nach einem Pick kann der nach vorn geholte Inspector das Element verdecken (Hinweis + „Refresh“); ein Abwarten der Aktivierung
  wäre möglich, ist aber nicht umgesetzt. (4) Abbruch wirkt zwischen Aufnahme und Kodierung, nicht mitten im Kodieren einer großen Fläche.

### Übergabe (Stand nach S9 · 2026-11-29)
- **Stand:** S1–S9 sind fertig und committet; Phase 1 und Phase 1.5 sind automatisiert abgeschlossen. Automatisierte Tests: Unit/Contract
  .NET 528 (davon 36 in `Uix.Mcp.Tests`), Web (Vitest) 154, Desktop/CLI 104 (sequenziell); alle grün, auch wiederholte volle Läufe, `dotnet build` und `npm run lint` warnungsfrei. Abschluss-Review
  per Sub-Agent gegen `CLAUDE.md`/`SPEC.md`: keine Code-Blocker für AK-M1/AK-M2; behoben (je mit Regressionstest): (1) das
  letzte `picker.cancelled` vor einem Shutdown ging im vollen Testlauf verloren (Wire-Handler mit Hintergrund-Kopie, §11 „Wire“),
  (2) ein Daemon, der nie antwortet, hielt Aufrufe über ihr Budget und den Prozess nach EOF am Leben (`WaitAsync`, `Abort`,
  `MuteDaemon`-Tests), (3) negatives `timeoutMs` ergab eine generische SDK-Meldung statt `isError` (Bereichsprüfungen, Catch-all),
  (4) Pick: doppeltes `picker.cancel` und ein Klick kurz vor dem Timeout ging verloren; dazu Tests für Host-Abbruch, `PickerBusy`
  und `picker.cancel` anderer Clients, Kürzen ohne zerschnittene Surrogate. **Als Nächstes:** der manuelle Endtest des Users
  (`docs/manual-tests.md`, Schnelldurchlauf plus S9-01…07 mit echtem Claude Code), danach Phase 2.
- **Entscheidungen S9:** (a) **SDK:** `ModelContextProtocol.Core` 2.4.0 (Apache-2.0, permissiv; nicht MIT wie zunächst angenommen),
  nur Low-Level-Handler (`ListToolsHandler`/`CallToolHandler`), kein Hosting/DI und keine Attribut-Tools – so kommen die Schemas
  unverändert aus dem Export. Transitiv nur `Microsoft.Extensions.AI.Abstractions` und `Logging.Abstractions` (MIT).
  (b) **Schemas inline** statt `$ref`/`$defs` (wie Claude Code `$ref` behandelt, ist nicht dokumentiert); MCP-Dokumentation
  (`description`/`default`/`minimum`/`maximum`) nur als Overlay, Contract-Test „Schema minus Overlay == Export“. Kein `outputSchema`.
  (c) **Text vollständig, `structuredContent` = Protokoll-Result:** ob ein Host `structuredContent` an das Modell gibt, ist nicht
  garantiert. (d) **Kleinere Standardwerte** nur in der MCP-Schicht (Kinder 50/500, Treffer 20/200, Pick 60 s); Argumentfehler sind
  `isError`-Ergebnisse, damit das Modell sich korrigiert. (e) **EOF bricht alles ab** (eigener EOF-Stream, siehe §11), zusätzlich
  bricht der Daemon Requests getrennter Clients ab. (f) **Daemon-Verlust einmal melden**, dann neu verbinden – wegen der ab `e:1`
  neu vergebenen Ids. (g) **Lazy Connect:** `initialize`/`tools/list` starten keinen Daemon. (h) **`artifacts/mcp`-Spiegel** statt
  `artifacts/bin` in `.mcp.json` (gesperrte Dateien würden sonst jeden Build brechen), Kopie nur ganz oder gar nicht.
  (i) `uix mcp` beendet den geteilten Daemon nicht (wie CLI und Inspector). (j) **Wire-Handler** schreibt direkt in den Stream
  (`PipeWriter.Create`), damit der Drain vor dem Schließen greift (gilt für alle Endpunkte). (k) **Budgets per `WaitAsync`**, weil
  StreamJsonRpc nach `$/cancelRequest` weiter auf die Antwort wartet.
- **Offen nach S9:** (1) Nur manuell prüfbar: echter Pick aus Claude Code (S9-03/04), Registrierung über `.mcp.json` inkl.
  `${CLAUDE_PROJECT_DIR:-.}` (S9-01). (2) Ob Claude Code `structuredContent` an das Modell reicht, ist unbekannt; `uix_selector_build`
  braucht das Modell aus `uix_selector_generate` – ohne `structuredContent` bleibt dem Agenten „Text ändern + validieren“. (3) Ein
  während der Sitzung neu gebauter Spiegel greift erst nach Neustart des MCP-Servers und `uix stop`; solange der vom Spiegel
  gestartete Daemon läuft, sprechen auch `artifacts/bin`-Clients mit ihm (ältere Version). Prüfung „frei“ und Kopie sind nicht atomar,
  aus dem Build entfernte Dateien bleiben im Spiegel. (4) Jeder Pipe-Abbruch gilt als Daemon-Verlust, auch ein Protokollfehler bei
  lebendem Daemon (dann verbindet der nächste Aufruf neu; die alten Ids werden als ungültig gemeldet, obwohl sie es nicht sind).
  Offene Punkte aus S8 (unten) bleiben.

### Übergabe (Stand nach S8 · 2026-11-29)
- **Stand:** S1–S8 sind fertig und committet; Phase 1 ist automatisiert abgeschlossen. Automatisierte Tests: Unit/Contract .NET 490,
  Web (Vitest) 154, Desktop/CLI 100 (sequenziell); alle grün nach einem Clean-Build (`artifacts/` und `dist/` gelöscht),
  `dotnet build` und `npm run lint` warnungsfrei. NFRs gemessen: Overlay-Update p95 35 ms, Daemon-Start ~310 ms, Leerlauf 69 MB.
  Abschluss-Review per Sub-Agent gegen `CLAUDE.md`/`SPEC.md`: keine Blocker; behoben (je mit Regressionstest): ein abgebrochener statt
  abgelaufener hängender Aufruf ließ eine Lane ohne Watchdog stecken (jetzt gibt der nächste in der Queue abgelaufene Aufruf den Worker auf;
  eine Lane mit laufendem Aufruf gilt nie als leerlaufend), die `>`-Anker-Pfade wurden vorab und ohne Fehlerbehandlung geholt (jetzt
  lazy, ein unlesbarer Pfad heißt „kein Anker“), Overlay-Updates nach dem Sitzungsende werden wieder versteckt. **Als Nächstes:** der manuelle Endtest des Users
  (`docs/manual-tests.md`, Schnelldurchlauf oben), danach **S9 MCP (Phase 1.5)**.
- **Entscheidungen S8:** (a) **Worker pro Prozess** (§6, Invariante 3 geändert): `WorkerPool` mit Desktop-Lane, Prozess-Lanes (max. 16,
  LRU-Ersatz, sonst Overflow-Lane), ≤ 2 hängende Worker pro Lane, Idle-Cleanup 60 s; Elemente tragen ihre Lane im `UiaElementHandle`.
  (b) **Desktop ohne Blockade** (§4.2): Top-Level-Fenster für Selektoren aus `EnumWindows` (sichtbar, nicht cloaked) mit
  `WM_NULL`-Probe, parallel auf den Prozess-Lanes; der Picker verwirft Hit-Tests > 150 ms, sobald die Maus weiter ist.
  (c) **`>>`-Suche** als gefilterter Cache-Baum statt `FindAll`: gleiche Kosten und Reihenfolge, dazu `FindResult.Containers`; der
  Matcher überspringt verschachtelte Kontexte und sortiert `>`-Kinder innerer Kontexte über den Anker ein. (d) **F2 = Pause** (nicht
  „Einfrieren des Overlays“): 3 s, Klicks gehen an die App, Countdown im Overlay, `picker.paused` (additive Notification, kein
  Versionssprung; Capability `pause`). (e) **UIA2** ohne Umbau: `UiaContext` nur gegen `AutomationBase`, `FlaUI.UIA2` (MIT, zieht die
  WPF-Desktop-Runtime nach), `uix daemon --automation uia2`, Capability `uia2`; Autostart bleibt UIA3. (f) **Shutdown-Race:** Sweep erst
  nach dem Ende der Accept-Schleife. (g) **Pick-Budget:** Pfad und Selektor parallel in gemeinsamen 3 s. (h) `manual-tests.md`
  entschlackt: vollständig automatisierte Punkte stehen in der Tabelle „Automatisiert abgedeckt“. (i) **Exit:** Ein gestoppter Daemon
  blieb gelegentlich mit gesetztem Exit-Code in der Prozessliste, ein Thread drehte dauerhaft in der DLL-Detach-Phase (vermutlich ein Lock,
  den ein beim Exit beendeter UIA-Worker hielt). Jetzt: `WorkerPool.Dispose` wartet mit gemeinsamer Frist (2 s) auf alle Lane-Threads,
  und `uix daemon` endet nach vollständigem Aufräumen per `TerminateProcess` (`ProcessExit.TerminateCurrent`).
- **Offen nach S8:** (1) `tree.children` des Desktops ist weiter ein UIA-Aufruf über alle Fenster und kann bei einer *frisch* hängenden
  App bis zum UIA-Timeout (5 s) dauern (Selektoren und Picker sind davon frei). (2) Ursache des in S8 gefundenen Exit-Spins (siehe (i)) nicht bis ins Letzte
  geklärt; abgefangen durch den harten Exit, abgesichert durch `CliNfrDesktopTests` (Prozess muss aus der Prozessliste verschwinden).
  (3) Bewusst nicht in S8:
  Editor-Autocomplete (bräuchte Vokabular vom Daemon), Inline-Bruchmarkierung im Editor (`SegmentResult` ohne Textpositionen),
  elementloses Relink (Relink nur auf das Modell-Element); nach einem Pick validiert der Editor einmal zusätzlich zum Generator.
  (4) Nur manuell prüfbar: Testmatrix Notepad/Rechner/Explorer/Edge inkl. AK3 ≥ 90 % (S4-06), UWP (S2-14/15, S4-05), zwei Monitore
  100 %/150 % (S1-15/16, S3-06), echte Hooks inkl. F2 (S8-01…03). (5) Aus S5: Node-`net`-Pipe-Client ohne unaufgeforderte
  Notifications in Tests (kein Produktpfad), kein WebView2-Bootstrapper, Vite-Port fest 5173.
- **Entscheidungen S7:** Editor-Logik im React-freien `SelectorEditor` (`src/selector`, §10.1); CodeMirror 6 nur als View
  (`@codemirror/state`, `view`, `commands`, `lint`; MIT; transitiv über `commands` auch `@codemirror/language`,
  `@codemirror/streamparser`, `@lezer/*`, `style-mod`, `crelt`, `w3c-keyname`, alle MIT und im Bundle). Highlighting über einen eigenen, nachsichtigen Tokenizer
  (`selectorTokens.ts`, Mark-Decorations, keine Lezer-Grammatik): Er kennt kein Vokabular, Syntax und Semantik kommen nur vom Daemon.
  Diagnosen: `selector.parse` 150 ms nach der letzten Eingabe (vorheriger Request per `$/cancelRequest` abgebrochen), nie ein
  automatisches Validate beim Tippen; nach Panel-Änderungen sind die Diagnosen von `selector.build` das Parse-Ergebnis. Validate
  (Button/`Strg+Enter`, wartet auf einen laufenden Build) mit `maxResults` 50 (Registry schonen) und Highlight; ein Edit macht das
  gezeigte Ergebnis sofort „outdated“, auch während ein neuer Lauf noch rechnet.
  Panel-Änderungen → `selector.build`, nur die neueste Antwort zählt und nur, solange kein Edit dazwischenkam; danach eine
  entprellte Validierung (300 ms, ohne Highlight). Tippen entkoppelt das Panel (`outOfSync`, gesperrt), „Relink“ ruft
  `selector.model { elementId, text }` und übernimmt das Modell nur ohne Fehler-Diagnosen (Warnungen wie `LooseMapping`,
  `TargetNotMapped`, `UnmappedSegment` werden angezeigt); „Reset text to panel“ baut neu. **CSP:** CodeMirror (style-mod) schreibt in
  ein `document` `<style>`-Elemente, die `style-src 'self'` blockiert; deshalb läuft der Editor in einem Shadow Root (adoptierte
  Stylesheets, CSP-konform), sein Aussehen kommt aus `selectorTheme` mit den CSS-Variablen der Seite. Die S6-Vorschau
  (`SelectorPreview`) ist entfallen.
- **Entscheidungen S6:** Die GUI-Logik liegt in React-freien, getesteten Klassen (§10 „GUI-Struktur“); React rendert nur. Der Baum lädt
  nur Wurzeln und aufgeklappte Knoten (Seiten à 500, „Load more“); der Filter durchsucht ausschließlich geladene Knoten. Aufklapp-Zustand
  und Auswahl hängen an der `elementId` und überleben Refresh und Ansichtswechsel. Properties brechen den vorherigen Request per
  `AbortSignal` ab (→ `$/cancelRequest`). Während des Picks schlucken die Hooks Klick und Esc systemweit: Ein Klick ins Inspector-Fenster
  kommt als Pick eines Host-Prozesses an und gilt als Abbruch (Seiten-Elemente gehören dem WebView2-Browserprozess, per Desktop-Test
  geprüft); „Cancel pick“ ist per Tastatur erreichbar. Nach dem Pick holt die Shell das Fenster per `activate` nach vorn (Restore,
  kurz Topmost, `Activate`; ohne Eingabe-Injektion). Neue Abhängigkeiten: `@tanstack/react-virtual` (MIT), `lucide-react` (ISC).
- **Entscheidungen S5:** Schema-Export über `ProtocolMethods` + `ProtocolSchema` (§5); das TS bekommt Typen, Methoden-Map und
  Fehlercodes generiert, ein Hash-Header koppelt es an das Schema. Die Shell hängt nur an `Uix.Client` (neu: `DaemonConnection` =
  rohe Pipe mit Autostart); Steuerung per `postMessage`-Objekt, JSON-RPC als String (§10). Automatische Reconnects starten den Daemon
  **nicht** (ein gestoppter Daemon bleibt aus), erster Connect und „Reconnect“ schon. Dev-Bridge mit eigenem minimalem
  WebSocket-Handshake auf `TcpListener(127.0.0.1)` (kein http.sys, keine URL-ACL), danach `WebSocket.CreateFromStream`. Das Interop
  Web-Client ↔ echtes StreamJsonRpc läuft über die Dev-Bridge (`TsClientInteropTests` → `scripts/interop-check.ts`, Node führt TS direkt aus).

## 10. Inspector-Shell und Web-Frontend (ab S5)
```
 React-App (inspector-web)                 Uix.Inspector (WPF)                          uix daemon
 ConnectionManager ─ JsonRpcClient
   ├ WebViewTransport ── postMessage ──►  WebViewBridgeHost ─ LineBridge ─ Named Pipe (NDJSON) ─► ClientSession
   └ WebSocketTransport ─ ws://127.0.0.1 ► DevWebSocketServer ─ LineBridge ─ Named Pipe ─────────► …
```
- **Shell = dumme Bridge:** `LineBridge` reicht Zeilen unverändert weiter und prüft nur das Framing (eine Nachricht mit rohem CR/LF
  ergäbe zwei NDJSON-Nachrichten und wird abgewiesen). JSON-RPC wird in der Shell nie geparst.
- **postMessage-Protokoll** (`BridgeControl` ↔ `webViewTransport.ts`): JSON-RPC-Zeilen als **Strings**, Steuerung als **Objekte** mit
  der Seiten-`session`. Seite → Shell: `connect { session, autoStart }`, `disconnect { session }`, `activate { session }` (ab S6: Fenster
  nach vorn, nur für die verbundene Session). Shell → Seite: `connected { session, daemonStarted, hostProcessIds }` (Shell- und
  WebView2-Browserprozess), `connectFailed { session, message }`, `disconnected { session, reason }`. `connected` geht vor
  der ersten weitergereichten Zeile raus. Nachrichten alter Sessions werden auf beiden Seiten verworfen: Die Shell prüft „Session noch
  aktuell“ erst auf dem UI-Thread unmittelbar vor dem Posten, und die Seite beginnt ihre Session-Nummern zufällig, damit eine neu
  geladene Seite keine Nummer der alten wiederverwendet.
- **Lebensdauer:** Neue Session, `disconnect`, jede Navigation (Reload, HMR-Full-Reload), Renderer-Absturz und Fensterschließen
  schließen die Pipe. Damit greift Invariante 4a auch für die GUI: Ein Picker der Seite endet mit ihr (`WebViewBridgeHostTests`).
- **WebView2-Härtung:** Frontend aus `wwwroot/` über `SetVirtualHostNameToFolderMapping("inspector.uix.example", …, Deny)`; Navigation
  nur im Seiten-Origin, keine neuen Fenster, `WebMessageReceived` nur vom Seiten-Origin, keine Host-Objekte, kein Autofill; DevTools und
  Kontextmenü nur in Debug oder mit `--dev-ws`. CSP (nur im Build, per `<meta>`): `default-src 'none'; script-src 'self'; style-src 'self';
  connect-src 'none'; …`. WebView2-Profil und Log liegen unter `%LOCALAPPDATA%` (`Uix/Inspector/WebView2`, `Uix/logs/inspector.log`).
- **Dev-Bridge (`--dev-ws`):** `TcpListener` nur auf `127.0.0.1` (freier Port oder `--dev-ws-port`). `WebSocketHandshake` lässt nur
  `GET /?token=…` zu, `Host` exakt `127.0.0.1:<port>` (gegen DNS-Rebinding), `Origin` exakt der Origin von `--dev-url` (Default
  `http://localhost:5173`, nur Loopback erlaubt), Token mit 256 bit pro Shell-Start im konstanten Zeitvergleich; doppelte
  `Host`/`Origin` → 400. Ein Socket = eine Pipe, Textframes = Nachrichten (Fragmente zusammengesetzt, max. 16 MB, Binärframes → Close
  1003, rohes CR/LF → 1007). Pipe-Ende → Close 1001 mit Grund, kein Daemon → 1011 mit der Connect-Meldung. Die Shell navigiert ihr
  Fenster auf `--dev-url?bridge=ws://127.0.0.1:<port>/&token=…` und schreibt die URL ins Log (für einen normalen Browser).
- **Daemon-Autostart:** `DaemonConnection.ConnectAsync` (Uix.Client) mit `uix.exe` neben dem Inspector oder aus
  `artifacts/bin/Uix.Cli/<pivot>/` (`DaemonLocator`); `--daemon` überschreibt. `--pipe`/`--no-autostart` sind für Tests; `--pipe`
  schließt den Autostart ein, weil `uix daemon` immer auf der Sitzungs-Pipe lauscht.
- **Web-Client:** `JsonRpcClient` (generisch über die generierte Methoden-Map): Ids, `AbortSignal` → `$/cancelRequest` + sofort
  `RequestCancelled` (-32800, wie StreamJsonRpc), `timeoutMs` → `ClientTimeout` (-31901), Verbindungsende → `ConnectionClosed`
  (-31902; beide außerhalb des von JSON-RPC reservierten Bereichs); Fehler sind `RpcError` mit `code`, `codeName`, `data`
  (`selectorSyntaxData`). `ConnectionManager`: `system.hello` (Timeout 20 s, über der Daemon-Startwartezeit der Shell) mit
  Versionsprüfung (`incompatible` ohne Retry), Backoff 1/2/5/10 s ohne Autostart, genau ein Retry-Timer pro Abbruch (auch wenn die
  Verbindung während `system.hello` fällt), Zustand für `useSyncExternalStore`. Transport: `?bridge=…&token=…` → WebSocket, sonst
  `window.chrome.webview`, sonst „unavailable“.
- **Build:** `Uix.Inspector.csproj` ruft inkrementell `npm ci` (falls nötig) und `npm run build` auf und kopiert `dist/` nach
  `wwwroot/`; `-p:SkipInspectorWeb=true` überspringt npm. `npm test` startet Vitest über `scripts/run-vitest.mjs` (normalisiert einen
  kleingeschriebenen Laufwerksbuchstaben im Arbeitsverzeichnis, sonst lädt Vitest sich doppelt).

### 10.1 GUI-Struktur (ab S6)
```
 main.tsx ─ ConnectionManager ─ bindWorkspace ─► Workspace ─┬ TreeStore        (src/tree)       Baum, Filter, Reveal
                                                           ├ PropertyLoader   (src/properties) element.properties mit Abbruch
                                                           ├ PickController   (src/picker)     picker.* + Host-Erkennung, Zweck Ziel/Anker
                                                           └ SelectorEditor   (src/selector)   Text, Diagnosen, Validate, Modell ↔ Text, Anker
 App ─ Toolbar · TreePane (TanStack Virtual) · DetailsPane (SelectorPanel + CodeMirror, AttributePanel + AnchorSection, Properties) · StatusBar
```
- **Prinzip:** Zustand und Abläufe stecken in React-freien Klassen mit `subscribe`/`getVersion` bzw. `getState`
  (`useSyncExternalStore`); sie bekommen nur eine `UixRequest`-Funktion und ein `onNotification`. Getestet werden sie gegen
  `src/testing/fakeDaemon.ts` (In-Memory-Baum mit Views, Paging, Fehlern, haltbaren Requests). Komponenten rendern nur.
- **`bindWorkspace`:** jeder (Re-)Connect lädt den Baum neu, ein Abbruch leert Baum, Properties und Pick (ein neu gestarteter Daemon
  vergibt neue `elementId`s).
- **`TreeStore`:** `tree.roots`, dann `tree.children` nur für aufgeklappte Knoten (Seiten à `CHILD_PAGE_SIZE` = 500, Zeile „Load more“),
  gleichzeitige Expands desselben Knotens teilen sich einen Request. Ein Generationszähler verwirft Antworten nach Refresh oder
  Ansichtswechsel. `rows(filter)` liefert die flachen Zeilen für den Virtualizer: ohne Filter der aufgeklappte Baum mit
  Lade-/Fehler-/More-Zeilen, mit Filter alle **geladenen** Treffer (role/name/aid/class, ohne Groß-/Kleinschreibung) samt Pfad, ohne
  Request. `reveal(path)` klappt einen Pfad (`picker.picked.ancestors` bzw. `tree.ancestors` für Raw/Content) auf, blättert bei Bedarf
  durch Kinderseiten (max. 2000, deutlich unter der 4096er-Registry des Daemons, sonst würden die Ids des Baums verdrängt), wählt aus
  und fordert das Scrollen an. Fehlt das nächste Glied in einer vollständig geladenen, älteren Kinderliste (z. B. ein seitdem geöffnetes
  Fenster oder Popup), wird sie einmal neu geladen; fehlt es dann noch, wird der tiefste gefundene Vorfahre gewählt.
  `Workspace.setView` klappt nach einem Ansichtswechsel die Auswahl über `tree.ancestors` der neuen Ansicht wieder auf; das
  Property-Panel folgt immer der Auswahl (`syncProperties`).
  Fehler pro Knoten (`ElementStale` → „Refresh“, `AccessDenied` → Hinweis auf erhöhten Prozess, `Timeout`) erscheinen als Zeile mit „Retry“.
- **Tastatur** (`navigateTree`, WAI-ARIA-Tree): ↑/↓, Pos1/Ende, → (aufklappen bzw. erstes Kind), ← (zuklappen bzw. Elternteil);
  `aria-activedescendant` auf dem fokussierbaren Baum.
- **`PropertyLoader`:** jede neue Auswahl bricht den laufenden Request ab (`AbortSignal` → `$/cancelRequest`); nur das Ergebnis der
  aktuellen Auswahl wird angezeigt, auch wenn eine ältere Antwort später kommt.
- **`PickController`:** `picker.start` → `picking` (Hover aus `picker.hover`) → `picked`/`cancelled`. `PickerBusy` wird erklärt. Ein
  Pick in `hostProcessIds` (Klick ins Inspector-Fenster) gilt als Abbruch. Am Ende ruft der Workspace `activateHost`. Ab S8 setzt
  `picker.paused` `pausedUntil` (Statusleiste mit Countdown); es endet nach `durationMs` oder mit dem nächsten `picker.hover`.
- **`Workspace.applyPick`:** Selektor und Modell aus `picker.picked` in den Editor laden (`SelectorEditor.load`, Panel exakt wie
  generiert, AK7), Properties laden, Pfad aufklappen. Ohne Selektor (Generator > 3 s) werden Editor und Panel geleert und
  `selector.generate` (5-s-Budget) läuft einmal automatisch; „Generate selector“ (`generateForSelection`) macht dasselbe für die
  Baum-Auswahl. Treffer einer Validierung zeigt `revealElement` im Baum
  (`tree.ancestors` der aktuellen Ansicht), `highlightElement`/`highlightMatches` markieren einzelne bzw. alle (≤ 50).
- **`SelectorEditor`** (React-frei, Zustand per `getState`): `text`/`revision`, `parse` (idle/pending/done/failed), `validate`
  (idle/running mit vorigem Ergebnis/done/failed), `model` (`target`, `SelectorModel`, gewähltes Segment, `sync`:
  `synced`/`building`/`outOfSync`/`relinking`, Diagnosen, Problemtext), `generating`. Abgeleitet: `isValidateStale`
  (Text ≠ validierter Text oder Build läuft), `editorDiagnostics` (Parse- plus passende Validate-Diagnosen, `undefined` = Marker
  behalten, bis die Antwort für den aktuellen Text da ist). Jeder Request hat einen eigenen `AbortController`; eine Antwort zählt nur,
  wenn ihr Controller noch der aktuelle ist (und bei Build/Relink, wenn kein Edit dazwischenkam). Ein Verbindungsabbruch verwirft
  Modell und Ergebnisse, der Text bleibt. Der Frontend-Code formatiert nie selbst Selektoren (nur `selector.generate/build`).
- **Anker (ab S12b):** `Workspace.startAnchorPick(segment)` startet `PickController.start(anchorFor)`; ein Pick mit Zweck „Anker“
  geht an `onAnchorPicked` → `SelectorEditor.addAnchor` (`selector.anchor` mit eigenem `AbortController`, Kontext = letztes verwendetes
  Segment davor) statt an `applyPick`. Die Antwort zählt nur bei unverändertem Ziel/Segment und synchronem Panel; Ergebnis (`resolving`/
  `added`/`failed`) steht in `ModelState.anchorPick`. Anker-Edits (`setAnchorIncluded/Relation/Selector/MaxDistance`, `removeAnchor`)
  laufen wie Attribut-Edits über `editSegment` → `selector.build` (Sequenzierung wie S7). Ansichten: `AnchorSection.tsx` (Panel),
  Statusleiste im Anker-Modus, `SegmentResults` mit `SegmentResult.anchors`, Hinweise per `diagnosticHint`.
- **CodeMirror-Anbindung** (`editorExtensions.ts`): `bindSelectorEditor` verbindet View und Controller in beide Richtungen; Edits →
  `setText`, Controller-Text → Transaktion mit Annotation `externalChange` (kein Echo), Diagnosen → `setDiagnostics` (nur bei
  Änderung). Meldet der Controller sich aus dem Update-Listener heraus, wird der Rück-Dispatch per Microtask
  danach ausgeführt (kein verschachteltes Dispatch); der Dedupe-Schlüssel enthält den Text, damit gleiche Diagnosen für neu getippten
  Text die gemappten Marker ersetzen. `Mod-Enter` (Prec.highest) validiert. Die View
  hängt in einem Shadow Root (CSP, siehe Übergabe S7); `#selector-editor` ist die AutomationId für Desktop-Tests.
- **Multi-Tech (ab S18, `SPEC.md` §7.9.3):** Alles hängt an der Capability `multitech` und am Treiberstatus aus `system.hello`
  (`bindWorkspace` reicht `drivers` + `driverStatus` als `WorkspaceConnection.drivers` durch; `driverStatusesOf` erzeugt für ältere
  Daemons Status `ready` aus `drivers`).
  - `Workspace.inspectTechs(node)`: `alternateTechs` des Knotens und seiner Vorfahren desselben Techs, nur bereite Treiber, nie der
    eigene Tech.
  - `inspectWith(tech)`: `element.fromPoint { tech }` auf die Mitte des Rechtecks, dann `tree.ancestors` → `reveal` →
    `generate(replace)`. Schutzregeln:
    - Liegt das Ergebnis in einem anderen Top-Level-Fenster als die Quelle (z. B. weil der Inspector darüber liegt), erscheint ein
      Hinweis statt des Ergebnisses.
    - Hat der User inzwischen etwas anderes gewählt, wird die Antwort verworfen.
    - `NotFound` erscheint als Hinweis.
  - `pickTech` geht nur an `picker.start`, wenn der Treiber bereit ist; ein Anker-Pick bevorzugt den Tech seines Segments.
  - `TreeStore.reveal` hängt ein Fremdelement, das in `tree.children` fehlt (MSAA ohne Stitching), als `attachedIds` unter sein
    Elternteil. Das gilt nur bei Tech-Wechsel, nie für Lücken desselben Treibers. `shownChildren()` = Kinder + angehängte.
    Ein Neuladen (Refresh, Ansichtswechsel) beginnt wieder bei `tree.children`; das Element erscheint erst nach erneutem Aufdecken.
  - `SelectorEditor`: `exists` setzt `value ""` und merkt den alten Wert (`stashedValues`, bis zum nächsten `load`); ein Wert
    schaltet auf `=` zurück.
  - Ansichten:
    - `TechBadge` (`role="img"` + `aria-label`, Tooltip = Treiber);
    - `DriverStatusList` (Fußzeile/Status-Panel, Chips mit `aria-label`, Hinweise der nicht bereiten Treiber);
    - Toolbar mit „Pick driver“ und „Inspect with T“;
    - Alternativen-Liste im Selector-Panel;
    - Tokenizer-Typ `namespace` für `attr.`.
  - Tests gegen `fakeDaemon.multiTechTree()` (UIA-Fenster mit `alternateTechs`, gestitchter CDP-Teil, ungestitchter MSAA-Teil) und
    einen tech-bewussten `fakeSelectors`.
- **Test action (ab S23, `SPEC.md` §7.9.4):** `ActionSandbox` (`src/actions`, React-frei) hält Formular und Lauf
  (`idle`/`running`/`done`/`failed`/`cancelled`) und bekommt vom Workspace nur `request`, die Policy (`hello.actionPolicy` über
  `WorkspaceConnection.actionPolicy`), „Pick aktiv?“ und das Ziel (`Workspace.actionTarget`: Editor-Text oder Baum-Auswahl). Details in
  §15.7; Ansicht `ActionPanel.tsx` unter dem `SelectorPanel` (nur mit Capability `actions`), Texte/Hinweise in `actionText.ts`.

## 11. MCP-Server (`Uix.Mcp`, ab S9)
```
 MCP-Host (Claude Code) ── stdio, NDJSON ──► uix mcp: McpHost ─ McpServer (SDK, Low-Level-Handler) ─ UixToolset ─ DaemonGateway
                                                                                                         └ UixClient ─ Pipe ─► Daemon
```
- **`McpHost.RunAsync(input, output, options, ct)`** baut `StreamServerTransport` auf den übergebenen Streams (CLI: rohe
  `Console.OpenStandardInput/Output`, vorher `Console.SetOut(stderr)` als Schutz gegen versehentliche Ausgaben). Der Input steckt in
  `EofSignalingStream`: Der erste Read mit 0 Bytes bricht `stop` ab, `RunAsync(stop.Token)` kehrt zurück, und die `await using`-Kette
  entsorgt Server und Transport; eine vorher registrierte Callback-Funktion ruft danach `DaemonGateway.Abort()` (Pipe sofort zu,
  ohne auf das Gate zu warten). Grund: Das SDK bricht laufende Handler bei EOF **nicht** ab und wartet auf sie (gemessen: Prozess
  nach 10 s noch am Leben); mit Token und `Abort` endet er in ~15 ms, auch gegenüber einem Daemon, der nie antwortet
  (`McpRobustnessTests` mit `MuteDaemon`).
- **`McpLog`** schreibt Zeilen `uix mcp: <Zeit> <level> …` auf stderr und ist zugleich die `ILoggerFactory` des SDK (Warnungen und
  Fehler, mit `--verbose` alles). Auch die Autostart-Meldung von `Uix.Client` (`UixClientOptions.Status`) geht dorthin.
- **`UixToolset`**: `Define<TParams>(name, …, ToolArgument[], annotations, budget, handler, prepare)` pro Tool. Das Schema ist
  `ProtocolSchema.BuildInputSchema(typeof(TParams))` plus `additionalProperties: false` plus die `ToolArgument`-Dokumentation; der
  Start scheitert, wenn eine Dokumentation eine fehlende Property nennt oder eine Property undokumentiert ist. Ein Aufruf:
  Argumente streng deserialisieren (`UixJson` + `UnmappedMemberHandling.Disallow`) → `prepare` (MCP-Standardwerte, Bereiche) →
  `DaemonGateway.AcquireAsync` → Handler mit verkettetem Budget-Token, abgewartet per `WaitAsync(budget)` (StreamJsonRpc schickt
  bei Abbruch `$/cancelRequest`, wartet aber weiter auf die Antwort; ohne `WaitAsync` begrenzte das Budget nichts) →
  `ToolResult(Text, Structured, IsError)` → `CallToolResult`
  (`structuredContent` mit `UixJson.Options`). Fehlerabbildung: `UixRpcException` → Code-Name + Hinweis, `DaemonLostException` bzw.
  `ConnectionLostException`/`IOException` während des Aufrufs → Verlustmeldung, Budget abgelaufen → „did not answer within N s“,
  kein Daemon → „not reachable“, alles Übrige → „Internal error in uix mcp (Typ): …“; Abbruch durch den Host (EOF,
  `notifications/cancelled`) wird durchgereicht.
- **`DaemonGateway`**: eine Verbindung, lazy beim ersten Aufruf (mit Autostart), Zugriff serialisiert; `ConnectAsync` samt
  `system.hello` per `WaitAsync` am Token (ein spät fertiger Client wird entsorgt). `DaemonSession.TryReportLoss` markiert den
  Verlust: Gemeldet wird er den laufenden Aufrufen bzw. dem nächsten (`SPEC.md` §7.3), danach verbindet der nächste neu. `Abort()` schließt
  die Pipe ohne Gate und bricht ein laufendes Connect über ein eigenes Lifetime-Token ab.
- **`uix_pick`**: Notifications werden vor `picker.start` abonniert, dann `WhenAny(Ergebnis, Verbindungsende, Timeout)`; bei Timeout
  oder Abbruch genau ein `picker.cancel` (1 s per `WaitAsync`, best effort – sonst beendet spätestens das Schließen der Pipe den
  Picker). Nach einem Timeout wartet der Server bis zu 4 s auf die abschließende Notification, damit ein Klick kurz vor dem Timeout
  (Pfad und Selektor brauchen bis zu 3 s) nicht als Timeout gemeldet wird. Ein Semaphor erlaubt einen Pick gleichzeitig.
- **`ToolText`**: Zeilenformat für Knoten, Pfade, Diagnosen und Caret; Werte gekürzt (Namen 80, Property-Werte 200 Zeichen).
- **Daemon (S9):** `ClientSession` setzt `CancelLocallyInvokedMethodsWhenConnectionIsClosed`, damit die Requests einer getrennten
  Verbindung sofort abbrechen (`DaemonRpcTests.Requests_of_a_client_that_disconnects_are_cancelled`).
- **Wire (S9):** `UixWire.CreateHandler` gibt dem `NewLineDelimitedMessageHandler` `PipeWriter.Create(stream)`/`PipeReader.Create(stream)`
  statt der Stream-Überladung. Diese kopiert über eine interne Pipe im Hintergrund: Ein abgeschlossener Send hieß nur „in der internen
  Pipe“, der Drain vor dem Schließen (`ClientSession.DrainAsync`) sah eine leere OS-Pipe, und das letzte `picker.cancelled` vor einem
  Shutdown ging verloren – sichtbar wurde das erst durch das geänderte Dispose-Timing mit dem Abbruch-Schalter
  (`DaemonRpcTests.Shutdown_stops_the_server_and_notifies_an_active_picker_owner` schlug im vollen Testlauf zuverlässig fehl).
- **Spiegel für MCP-Hosts:** Das Target `MirrorForMcp` in `Uix.Cli.csproj` kopiert die Debug-Ausgabe nach `artifacts/mcp/`
  (`.mcp.json`). Die Inline-Task `UixMirrorInUse` prüft vorher jede Datei auf exklusiven Zugriff: Ist eine gesperrt (`uix mcp` oder
  der davon gestartete Daemon läuft), bleibt der Spiegel als Ganzes unverändert (Meldung, kein Fehler), damit nie alte und neue
  Assemblies gemischt werden. `-p:SkipMcpMirror=true` überspringt ihn.

## 12. Element-Screenshots (ab S10)
```
 RPC element.screenshot ─ DaemonRpcTarget (Parameter) ─ ScreenshotService (Daemon, plattformneutral)
        ├ IElementService.DescribeAsync ── Lane des Element-Prozesses (frisches Rechteck, isOffscreen)
        ├ Padding, Clip am virtuellen Bildschirm, 8192er-Grenze, Verdeckungsprobe (5 Punkte, WindowFromPoint)
        └ IScreenCapturePlatform ── WindowsScreenCapturePlatform (Threadpool): ScreenCapture (GDI) → ImageScaler → PngEncoder
```
- **`ScreenshotService`** löst das Ziel auf (Element: `DescribeAsync` wie beim Highlight, also UIA auf der Lane des Prozesses;
  Rechteck: direkt), vergrößert um `padding` und clippt mit 64-bit-Arithmetik (kein Überlauf an den `int`-Grenzen). Ein leerer Bereich
  ergibt `NotCapturableException` (→ -32008), ein zu großes `rect` `InvalidScreenshotRequestException` (→ `InvalidParams`), ein zu großes
  Element `NotCapturable`. Die Verdeckungsprobe fragt Mitte und Viertelpunkte des sichtbaren Element-Rechtecks
  (`IScreenCapturePlatform.OwnersAt`: Besitzer des getroffenen und seines Top-Level-Fensters) und bricht beim ersten Punkt ab, an dem
  keiner der beiden der Prozess des Elements ist; eigener Prozess (Overlays) und „kein Fenster“ zählen nicht.
  `WindowsScreenCapturePlatform` lässt nur eine Aufnahme gleichzeitig zu (`SemaphoreSlim`). Ohne Plattform (`NullScreenCapturePlatform`, Tests) ist
  jede Aufnahme `NotCapturable`.
- **`ScreenCapture`** (Platform): `GetDC(NULL)` → 32-bpp-Top-down-DIB-Section → `BitBlt(SRCCOPY | CAPTUREBLT)` → `GdiFlush` → Kopie der
  Bits. Der aufrufende Thread wird für die Dauer per `SetThreadDpiAwarenessContext` auf Per-Monitor-V2 gestellt (physische Pixel auch in
  Hosts, deren Prozess-Default anders ist). Kein Aufruf an die Ziel-App: eine hängende App kann nur das Holen des Rechtecks verzögern.
- **`ImageScaler`**: Flächenmittelung mit ganzzahligen Quellbereichen pro Zielpixel (nie leer); `ScaledSize` hält das Seitenverhältnis,
  jede Kante ≥ 1 px, nie Vergrößerung. **`PngEncoder`**: RGB8, pro Zeile der Filter mit der kleinsten Summe der Beträge (None, Sub, Up,
  Average, Paeth in getrennten Schleifen), ein IDAT über `ZLibStream` (Optimal), eigenes CRC-32. Getestet gegen einen unabhängigen
  Decoder (`tests/Shared/Imaging/PngTestDecoder.cs`). `Uix.Platform.Windows` baut mit `Optimize=true` (Full HD im Debug-Build sonst
  ~320 ms nur für das Kodieren). **Test-Härtung vor S31 (2026-12-09):** Filter und Score laufen mit `Vector128` (Sub/Up direkt,
  Average als `(a & b) + ((a ^ b) >> 1)`, Paeth in 16 Bit, Score über `Abs` der `sbyte`s mit 16-Bit-Lanes, alle 128 Runden geleert);
  bytegleich zur skalaren Referenz (`Vector_filters_match_the_scalar_reference`, `Vector_score_…`, Vergleich alter/neuer Encoder auf
  Full HD und 50 Zufallsbildern). `EncodeBgra` und die Filter sind `AggressiveOptimization`: Tier-0-Code (Intrinsics nicht expandiert,
  Zeilenschleife wartet auf OSR) machte die ersten Aufnahmen eines Prozesses doppelt so langsam. Full HD: 90 → 45 ms, erster Aufruf
  103 → 50 ms (davon ~35 ms zlib).
- **Overlays:** `HighlightOverlay.CreateOverlayWindow` setzt `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` auf Rahmen und Label
  (Highlight-Pool und Picker-Overlay); `HighlightOverlay.CaptureExclusionFailed` meldet ein Scheitern (Warnung im Daemon-Log). Test-Hooks:
  `OverlayWindowState.DisplayAffinity`, `SetCaptureExclusionAsync(false)` für die Gegenprobe.
- **CLI** (`ScreenshotCommand`): `e:N` per Regex, sonst Selektor über `selector.parse` + `selector.validate { maxResults: 2 }` (genau ein
  Treffer, sonst Exit 2); `--out -` schreibt die Bytes auf stdout und die Infozeile auf stderr; `--json` ohne `data`, mit `path`.
- **MCP:** `uix_element_screenshot` (Standard `maxDimension` 1568, höchstens 4096) liefert `TextContentBlock` + `ImageContentBlock`
  (`ToolResult.ImagePngBase64`), `structuredContent` = Result ohne `data`.
- **Inspector:** `ScreenshotLoader` (`src/screenshot`, React-frei, Abbruch wie `PropertyLoader`) mit `maxDimension` 480;
  `Workspace.syncProperties` lädt Properties und Vorschau zur Auswahl, nur mit Capability `screenshot` (`WorkspaceConnection.capabilities`
  aus `system.hello`). `<img id="screenshot-preview" src="data:…">` – die Build-CSP erlaubte `img-src 'self' data:` bereits.


## 13. Python-Client (`python/`, ab S13)
```
 Skript / pytest ── uix.Client (GeneratedMethods: ein typisierter Wrapper pro Methode) ── _request ── PipeTransport ─► Daemon
                          │  pending: id → Event/Ergebnis        ▲ Leser-Thread: NDJSON-Zeilen → Antworten / Notifications
                          └ wait_for / wait_for_gone (waiting.py) │ Schreiber-Thread: Ausgangs-Queue → WriteFile (overlapped)
```
- **Generiert** (`_generated/`, `PythonClientGenerator` in `tools/SchemaExport`): `protocol.py` (Dataclasses `frozen/slots/kw_only`,
  `from_dict`/`to_dict`, tolerante `StrEnum`s über `_enum()`), `methods.py` (`PROTOCOL_VERSION`, `METHODS`, `NOTIFICATIONS`,
  `ERROR_CODES`, Mixin `GeneratedMethods` mit `_request(method, params, timeout, cancel)`), `errors.py` (eine Klasse pro Fehlercode,
  `Timeout` → `UixTimeoutError`, Mixins aus `_errors_base.py`). Hand geschrieben: `_pipe.py`, `_discovery.py`, `_autostart.py`,
  `_client.py`, `errors.py` (Client-Fehler, `WaitTimeoutError`, `error_from_response`), `waiting.py`, `pytest.py`.
- **Transport (`_pipe.py`):** `ctypes` mit eigener `WinDLL("kernel32", use_last_error=True)`-Instanz. `CreateFileW` mit
  `FILE_FLAG_OVERLAPPED` (und `SECURITY_IDENTIFICATION`), `ERROR_PIPE_BUSY` → `WaitNamedPipeW` bis zur Frist. Leser und Schreiber haben je
  ein I/O-Event und teilen ein manuelles Stop-Event; jede Operation wartet per `WaitForMultipleObjects` auf beide, beim Stop
  `CancelIoEx` auf genau diese Operation und `GetOverlappedResult(wait=TRUE)`, damit der Kernel die Puffer nicht mehr anfasst. Der Leser
  sucht Zeilenenden nur im neuen Block (große Screenshots bleiben linear). EOF/Fehler beenden die Verbindung über einen eigenen
  Shutdown-Thread (der den Leser joinen kann); `on_closed` kommt genau einmal. `close()` lässt die Queue ≤ 200 ms abfließen, setzt das
  Stop-Event, `CancelIoEx(handle, NULL)`, joint beide Threads ≤ 2 s und schließt Handles nur, wenn beide beendet sind.
- **Client (`_client.py`):** Ids aus `itertools.count`, `_pending` unter einem Lock. Ein Aufruf reiht die Zeile ein und wartet in
  20-ms-Scheiben auf sein Event (prüft `cancel`, Frist, Strg+C). Abbruch: aus `_pending` nehmen, `$/cancelRequest` einreihen, sofort
  werfen; hat die Antwort das Rennen gewonnen, zählt sie. Späte Antworten ohne Eintrag werden verworfen; ein `error` ohne `id` beendet
  alle offenen Aufrufe mit diesem Fehler; Verbindungsende → alle `ConnectionLostError`. Notifications werden über `NOTIFICATIONS`
  typisiert (sonst roher dict) und an Callbacks auf dem Leser-Thread verteilt; `notifications()` ist ein Callback auf `Queue.put`.
- **Connect:** `resolve_pipe` (Argument → `UIX_PIPE` → `daemon.json` → Sitzungs-Pipe), `open_pipe`; `FileNotFoundError` → bei
  nicht expliziter Pipe `find_uix_exe` + `start_daemon` (`DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW`,
  `close_fds`, stdio `DEVNULL`) und neu verbinden bis zur Frist; dann `system.hello` (mind. 2 s) mit Versionsprüfung.
- **Tests (§9.6 der SPEC-PHASE2):** `python/tests` mit `unittest`, Hosts aus .NET (`PythonTestDaemon` mit Hänge- und
  Kinderzahl-Hook, `MuteDaemon`), `PythonRunner` startet Python mit `-X utf8 -E -s` (nicht `-I`: das entfernt das Arbeitsverzeichnis aus
  `sys.path`, `-m unittest tests.x` fände das Paket `tests` nicht) und verlangt, dass kein Test übersprungen wurde.

## 14. Multi-Tech (Phase 3, ab S14)
### 14.1 Begriffe
- **Host-Treiber** `uia` (Desktop-Wurzel), **Fremdtreiber** `cdp`/`msaa`/`java` mit virtueller **Treiber-Wurzel**, deren Kinder die
  **Einstiegswurzeln** sind (CDP `#document` pro Seite, Java-Top-Level-Fenster, MSAA `OBJID_CLIENT`). Jede Einstiegswurzel trägt das
  HWND ihres **Andockpunkts** (`INode.NativeWindow`); der Andockpunkt ist das UIA-Element dieses HWND.
- Einstiegswurzeln erscheinen im Baum (Tech-Badge, Properties), sind in Selektoren aber transparent (`SPEC.md` §5.3.1) und nicht
  adressierbar (§5.1).

### 14.2 Testtreiber `FakeForeignDriver` (S14)
- Deterministischer Fremdtreiber `fake` in `tests/Shared`: beansprucht HWNDs, deren Fensterklasse bzw. AutomationId ein Test festlegt
  (z. B. ein Panel der WinForms-TestApp), und liefert darunter einen skriptbaren Baum mit Rechtecken innerhalb des Panels, `attr.*`,
  leeren und fehlenden Attributen. Dient für AK-T2 im In-Process-`TestDaemon` mit echtem UIA; `uix.exe` kennt ihn nicht.

### 14.3 Ergebnisse der Probes (vor S14, 2026-12-01; Wegwerf-Code im Scratchpad, danach gelöscht)
**Probe A – Java Access Bridge** (Python/`ctypes` gegen `System32\WindowsAccessBridge-64.dll`, zwei Swing-Fenster aus JDK 23, Bridge
pro JVM per System-Property; Fenster A blockiert seinen EDT 8 s, B mit `-Dsun.java2d.uiScale=1.5`):
- **Initialisierung:** `Windows_run()` kehrt sofort zurück; danach muss *dieser* Thread Nachrichten pumpen. `isJavaWindow` war 26–34 ms
  nach dem Erscheinen der Fenster wahr (Handshake über Fensternachrichten).
- **Aufrufe von beliebigen Threads funktionieren:** 3 fremde Threads gleichzeitig, 600 × (`getAccessibleContextFromHWND` +
  `getAccessibleContextInfo` + `releaseJavaObject`) in 430–480 ms ohne Fehler (~0,8 ms pro Dreiergruppe). Der Pump-Thread muss die
  Aufrufe nicht selbst ausführen.
- **Ein blockierter EDT blockiert die ganze Bridge:** `getAccessibleContextInfo` auf A hing 6,0 s (bis der EDT wieder lief) und kam
  dann *erfolgreich* zurück – es gibt keinen Timeout in der DLL. **Gleichzeitig hing ein Aufruf an B von einem anderen Thread 5,7 s**:
  Die DLL serialisiert alle Aufrufe global, über VMs hinweg. Auch `isJavaWindow(A)` hing in einem Lauf 5,9 s.
- **Koordinaten:** JDK 23 liefert physische Pixel – Wurzel-Context = `GetWindowRect` exakt, auch mit `uiScale=1.5`
  (`(690,60,540,240)` für ein logisch bei `460,40` mit `360×160` platziertes Fenster).

**Folgen für S17 (J2 bestätigt, präzisiert):** In-Process hinter `IJabApi`. Ein Pump-Thread nur für `Windows_run` und Nachrichten, ein
*einziger* Aufruf-Thread mit Queue und Watchdog (Lanes pro VM brächten nichts, die DLL serialisiert ohnehin). Überschreitet ein Aufruf
sein Budget (1 s), gilt die Bridge als „belegt durch VM X“: alle weiteren Java-Aufrufe schlagen sofort mit `Timeout` fehl (Meldung nennt
das Fenster), bis der hängende Aufruf zurückkehrt – UIA, CDP und MSAA sind davon nie betroffen (eigene Threads). Eine dauerhaft
hängende JVM legt damit nur den Java-Treiber lahm, bis sie endet; echte Isolation brächte nur ein Helper-Prozess (später, zusammen mit
32 Bit). Die DPI-Kalibrierung bleibt als Prüfung (Wurzel-Rechteck vs. `GetWindowRect`) für ältere JDKs, ist bei JDK 23 aber die Identität.
Eine `WM_NULL`-Probe erkennt den Hänger nicht: Die Fensternachrichten verarbeitet der AWT-Toolkit-Thread, nicht der EDT.

**Probe B – CDP-Koordinaten** (Node 24 mit eingebautem `WebSocket`, Edge 139 im `--app`-Modus mit Temp-Profil, Seiten über
`localhost` und `127.0.0.1` = zwei Sites, also echtes OOPIF; verglichen mit den UIA-Rechtecken derselben Buttons über `uix validate`):
- **Same-origin-iFrame:** `DOM.getContentQuads` liefert bereits Koordinaten im Hauptframe (inkl. Rahmen und Padding des `iframe`);
  `DOM.getDocument { pierce: true }` enthält das `contentDocument`.
- **OOPIF:** Mit `Target.setAutoAttach { flatten: true }` auf der Seiten-Session kommt das iFrame als eigenes Target; seine Quads sind
  **lokal** zum eigenen Frame. `DOM.getFrameOwner { frameId: <targetId des OOPIF> }` in der Eltern-Session liefert das `iframe`-Element,
  dessen Content-Box (`DOM.getBoxModel().content`) der Versatz ist – damit exakt.
- **Geschlossenes Shadow-DOM** erscheint mit `pierce: true` wie offenes; die Quads sind normal.
- **Formel bestätigt:** `physisch = UIA-Rechteck des Chromium-Dokuments + (CSS − visualViewport.offset) · devicePixelRatio ·
  visualViewport.scale`, mit `devicePixelRatio` aus `Runtime.evaluate { throwOnSideEffect: true }` (1 / 1,5 / 1,25 / 1,875 bei
  Skalierung 1 / 1,5 und Zoom 100 % / 125 %). Abweichung zu UIA in allen 16 Fällen ≤ 2 px; mit **Rundung nach außen** (links/oben
  `floor`, rechts/unten `ceil`) entspricht es rechnerisch genau dem UIA-Rechteck.
- Chromium setzt die UIA-`AutomationId` auf das HTML-`id` (praktisch für den UIA-Vergleich in Tests). Chromiums UIA-Baum entsteht erst
  nach der ersten UIA-Anfrage (Tests warten darauf). Edges `--app`-Fenster hat UIA-Titelleisten-Buttons (`Minimieren`, …).
- **Folgen für S15:** Formel und Rundung wie oben; OOPIF über Auto-Attach + `getFrameOwner`; kein Spezialfall für same-origin-iFrames
  und geschlossene Shadow-Roots. `IInspectionDriver` braucht dafür keine zusätzlichen Schnittstellen (die Umrechnung bleibt im Treiber).

### 14.4 CDP-Treiber `Uix.Driver.Cdp` (S15)
```
 RoutedElementService ── CdpInspectionDriver (Daemon/Windows) ── CdpDriver : IDriver (Selektoren) + Inspektion (Baum, Props, Hit-Test, Claims)
                                                                   │ CdpDiscovery: config/UIX_CDP_ENDPOINTS/userDataDirs + Loopback-Ports
                                                                   │               der Render-Widget-Prozesse → GET /json/version (300 ms)
                                                                   │ ICdpHost (WindowsCdpHost: ChromiumWindows, TcpListeners, HttpClient, WebSocket)
                                                                   └─ CdpBrowser pro Endpoint ── CdpConnection (eine WebSocket, Flat-Sessions, Allowlist)
                                                                        ├─ Seiten ↔ Fenster (PageWindowMapper, 500 ms Cache)
                                                                        └─ PageSnapshot pro Seite (DomSnapshotBuilder, 300 ms Cache)
```
- **Nur lesend:** `CdpMethods.EnsureAllowed` prüft jede Anfrage vor dem Senden (Allowlist, verbotene Domains `Input`/`Overlay`/`Emulation`,
  `Runtime.evaluate` nur mit `CdpExpressions.ViewportMetrics` und `throwOnSideEffect: true`). `CdpMethodsContractTests` sucht im ganzen
  `src/` nach `"Domain.method"`-Literalen. `Target.setAutoAttach` meldet nur `iframe`-Targets (Filter) und pausiert nie
  (`waitForDebuggerOnStart: false`).
- **Andocken:** Einstiegswurzel = Seite (`#document`, Identität `endpoint/targetId`), `NativeWindow` = äußerstes Fenster des
  Browser-Prozesses über dem Render-Widget (`ChromiumRenderWidget.AttachWindow`), weil Chromium das Render-Widget nicht als UIA-Element
  zeigt (`SPEC.md` §4.2 Fußnote). Claim `supplement` + Stitching für dieses Fenster, nur mit erreichbarem Endpoint des Prozesses.
  `AttachAsync`: `>` = Seiten dieses Fensters, `>>` = Seiten, deren Andockfenster im Fenster-Teilbaum des Hosts liegt.
- **Snapshot** (`DomSnapshotBuilder.CaptureAsync`): pro Session parallel `DOM.getDocument { depth: -1, pierce: true }` (Baum inkl. offener
  und geschlossener Shadow-Roots und Same-Origin-Frames; User-Agent-Shadow-Roots werden verworfen), `DOMSnapshot.captureSnapshot`
  (Rechtecke in Geräte-Pixeln pro Dokument, Scroll der Dokumente, `overflow-x/y` für das Clipping) und der feste Metrik-Ausdruck;
  danach `DOM.getBoxModel` der `iframe`-Owner (Frame-Versatz) und rekursiv die OOPIF-Sessions (Owner = `iframe` mit `frameId` = Target-Id
  des OOPIF), deren Dokument unter den Owner gehängt wird. Ein hängender OOPIF fehlt im Snapshot und steht in `PageSnapshot.Skipped`.
  `DomNode` trägt Rolle, Attribute (Namen klein), eigenen Text, Frame-URL, Rechteck, `isOffscreen` (Pre-Order mit Clip aus Viewport,
  Frames und Scroll-Containern) und bei Bedarf AX-Name/-Rolle.
- **Suchen** (`FindAsync`): gegen den Snapshot (300 ms gecacht, eine Auswertung sieht einen konsistenten DOM), Rolle vorgefiltert, bei
  `>>` mit `Containers` (nächster enthaltender Kandidat). `name`/`axrole` werden nur geladen, wenn ein Filter sie nutzt oder der Generator
  sie anfordert (`Accessibility.getPartialAXTree`, höchstens 16 parallel). Kontext verschwunden → keine Kandidaten; Seite hängt / Endpoint
  weg → `Skipped` (`PartialResult`). Treiber-Wurzel: `>` = alle Einstiegswurzeln, `>>` = deren Nachfahren; konfigurierte, nicht
  erreichbare Endpoints werden als übersprungen gemeldet.
- **Handles** (`CdpHandle`): reine Daten, inkl. der `loaderId` des Dokuments (`Page.getFrameTree` pro Session und Capture): Nach einer
  Cross-Site-Navigation behält das Target seine Id, die `backendNodeId`s beginnen aber wieder bei 1 (Probe); ohne `loaderId` träfe ein
  alter Handle ein fremdes Element. Identität `endpoint/targetId/loaderId/backendNodeId`. Auflösen = Browser verbunden? → Seite in der
  Seitenliste? → Knoten mit gleicher `loaderId` im Snapshot (bei Fehlschlag einmal neu erfasst) – sonst `ElementStaleException`.
  `DescribeAsync`/`ToSelectorNodeAsync` nutzen einen Snapshot von höchstens 100 ms (`FreshLifetime`), Suchen höchstens 300 ms.
- **Geteilte Captures:** Ein Snapshot läuft ohne das Token des ersten Aufrufers (die Kommando-Timeouts begrenzen ihn); jeder Aufrufer
  wartet nur mit seinem eigenen Token. Nach jedem Capture `DOM.disable` pro Session: `DOM.getDocument` schaltet den DOM-Agent ein, der
  sonst jede Mutation der Seite an Uix streamen würde (Probe: 18 Ereignisse in 500 ms auf einer tickenden Seite; Box-Model, Hit-Test, AX
  und Snapshot funktionieren ohne ihn).
- **Fehlerabbildung** an einer Stelle (`CdpDriver.GuardAsync`/`IsBrowserFailure`): geschlossene Verbindung, CDP-Fehler und unerwartete
  Antworten → `ElementStale` (Elemente), `null` (Hit-Test) bzw. `Skipped` (Suchen); Timeouts bleiben `Timeout`. Antworten werden mit
  `MaxDepth = 8192` gelesen (tiefe DOMs); eine unlesbare Antwort lässt nur ihr Kommando sofort scheitern. Sendevorgänge werden nie
  abgebrochen (ein abgebrochenes WebSocket-Send würde die Verbindung aller Seiten beenden).
- **Router:** `IInspectionDriver.CanClaimPrimary` (CDP: `false`) – Hit-Tests ohne Tech fragen Treiber, die nur ergänzen, gar nicht erst
  nach Claims. `CdpInspectionDriver.Status` ist 1 s gecacht (der Router liest ihn auf heißen Pfaden).
- **Verbindungen:** `CdpBrowser` wird beim ersten Bedarf verbunden und beim Schließen der WebSocket sofort aus dem Cache entfernt und
  entsorgt (Snapshots, Sessions frei). Ein toter Loopback-Port verweigert unter Windows erst nach ~2 s: Der eigene Connect-Timeout wird zu
  `TimeoutException` (nicht zum Abbruch des Aufrufers) und der Endpoint gilt als nicht erreichbar.
- **Verfügbarkeit:** `CdpDiscovery.Availability` nutzt den letzten Desktop-Scan (≤ 2 s alt, im Hintergrund erneuert); nur der allererste
  Aufruf wartet höchstens 1,5 s. Der Daemon startet den ersten Scan nach dem Lauschen im Hintergrund.
- **Tests:** `CdpDriverProtocolTests` gegen `FakeCdpBrowser` (beantwortet die Allowlist-Methoden aus einem `FakeDom` mit Geräte-Pixel-Boxen,
  meldet OOPIFs als `attachedToTarget` vor der `setAutoAttach`-Antwort) und `FakeCdpHost`; Desktop-Klassen mit `EdgeFixture`
  (`EdgeSession`: eigenes Temp-Profil, `--remote-debugging-port=0`, Skalierung per `--force-device-scale-factor`, Zoom über die
  Profil-Preferences `partition.default_zoom_level.x = log(z)/log(1.2)`; der Treiber bekommt genau diesen Endpoint, `AutoDiscover = false`).

### 14.5 MSAA/IA2-Treiber `Uix.Driver.Msaa` (S16)
```
 RoutedElementService ── MsaaInspectionDriver (Daemon/Windows) ── MsaaDriver : IDriver (Selektoren) + Inspektion (Baum, Props, Hit-Test, Claims)
                                                                   │ MsaaDriver.cs (sicher, async): Lanes, Probe, Fehlerabbildung, Parallelität
                                                                   │ MsaaDriver.Lane.cs (unsafe, auf der STA-Lane): Lesen, Suchen (Walker), Pfade
                                                                   └─ WorkerPool<MsaaContext> (STA + Pump) ── MsaaContext pro Worker-Thread
                                                                        (CoInitializeEx STA, gebundene IAccessible-Referenzen, Release-Queue)
```
- **COM ohne Laufzeit-Marshalling:** CsWin32 mit `allowMarshaling: false`; `IAccessible` wird über die rohen Vtbl-Funktionszeiger
  gerufen (`Interop/AccessibleCalls.cs`; die von CsWin32 erzeugten Wrapper werfen bei Fehler-HRESULTs und wären für „Element weg“
  zu teuer). IA2 (`IAccessible2`, `IAccessible2_2`, `IServiceProvider`) als `[GeneratedComInterface]` in `Interop/Ia2Interfaces.cs` aus der
  öffentlichen IDL – **Vtable-Reihenfolge exakt wie in der IDL** (`IAccessible2` erbt von `IAccessible`: die vier
  `IDispatch`-Slots als Platzhalter-Interface `IDispatchSlots`, `IAccessible` vollständig in Vtable-Reihenfolge; ändernde Methoden sind
  nur für die Vtable deklariert und werden nie gerufen). `ComVariant` braucht `[assembly: DisableRuntimeMarshalling]`. Weil
  `async`-Methoden keinen `unsafe`-Kontext haben dürfen, ist der Treiber eine `partial class` aus einem sicheren und einem
  `unsafe`-Teil.
- **Handles und Binden:** `MsaaHandle` = Prozess + Strukturpfad (`MsaaPath`: Fenster, `client`/`window`-Wurzel, Kindindizes,
  `ChildId`) + Identität; reine Daten mit Wertgleichheit. Eine `IAccessible`-Referenz wird nur für registrierte Elemente **mit
  Objektidentität** (IA2-`uniqueID`) gebunden (Inspektionsaufrufe `tree.*`/`element.*` über den `MsaaInspectionDriver`), nie in Suchen
  der Selektor-Engine; Pfad- und `ChildId`-Identitäten werden bei jedem Aufruf neu aufgelöst (eine gehaltene Referenz zeigte sonst nach
  einer Umordnung weiter das alte Objekt unter der Identität des neuen Platzes); sie gehört dem
  `MsaaContext` (Apartment) des Worker-Threads, der sie geholt hat. Ein Aufruf aus einem anderen oder beendeten Apartment löst über den
  Pfad neu auf und prüft Rolle und IA2-`uniqueID` (sonst `ElementStale`).
- **Freigabe (Invariante 15):** `MsaaHandle.Release()` (von der Registry bei Verdrängung, Stale, `Clear`; von jedem Thread) reiht die
  Referenz in die Release-Queue ihres Kontexts ein und weckt dessen Lane (`WakeForRelease`, wartet nie); jeder Lane-Aufruf leert die
  Queue zuerst. Beim Ende eines Workers (Shutdown, aufgegebener Worker kehrt zurück) gibt der Kontext alles auf dem eigenen Thread
  frei. `MsaaDiagnostics` zählt lebende Referenzen, Freigaben, Kontexte und Freigaben auf fremdem Thread (Tests verlangen 0).
  Die Registry behält bei einer erneuten Registrierung mit gleichem Handle den gespeicherten Eintrag (sonst ginge eine gebundene
  Referenz ohne Freigabe verloren).
- **Lanes:** eigener `WorkerPool` (STA, Pump über `MsgWaitForMultipleObjectsEx`), Desktop-Lane erst bei Bedarf; `keepAlive` =
  `MsaaContext.KeepAlive` (gebundene Referenzen **und** lebender Zielprozess, per `OpenProcess(SYNCHRONIZE)`) → kein Idle-Cleanup und
  kein Verdrängen einer Lane mit gebundenen Referenzen; die Lane eines beendeten Prozesses schließt und gibt dabei alles frei. Eine
  Freigabe öffnet nie eine Lane (`InvokeAsync(existingLaneOnly: true)`). Das Watchdog-Budget der Lane ist das längste Aufruf-Limit
  (Suchen), damit ein wartender Aufruf eine gesunde lange Suche nicht aufgibt. Vor jedem Aufruf
  `WM_NULL`-Probe des Fensters (250 ms): hängt es, gibt es sofort `Timeout` (Element) bzw. `Skipped` (Suchen, `PartialResult`), ohne die
  Lane zu blockieren. Blockiert ein Server erst *nach* der Probe, greift der Watchdog (5 s; Suchen 15 s; Hit-Test 2 s).
- **Suchen** (`Walker`): Tiefensuche über `AccessibleChildren` (Objekte und einfache Elemente), Budget `MaxNodes`/`MaxDepth`/
  `MaxChildren`, Rollen-Vorfilter (bei möglichen IA2-Rollen wird voll gelesen), `Containers` für `>>`. Einstiegswurzel = `OBJID_CLIENT`
  des Fensters; gibt ein Kind ein Fensterobjekt eines anderen HWND zurück, beginnt der Pfad dort neu (dessen Client wird Pfadwurzel,
  erkannt per Rolle oder Vergleich mit `OBJID_CLIENT`). Der Elementpfad stellt die Fensterkette (`GA_PARENT` bis `GA_ROOT`: Client →
  Fensterobjekt → …) voran, damit `tree.ancestors`, Generator und Hit-Test für Objekte in Kindfenstern übereinstimmen. Desktopweit pro Fenster parallel
  (≤ 8).
- **Identität:** Wurzel → Pfad-Schlüssel; IA2-`uniqueID` → `w{hwnd}/ia2:{uid}`; einfaches Element → Identität des Elternobjekts +
  `#childId`; sonst Pfad-Schlüssel.
- **Koordinaten:** Rechtecke aus `accLocation`; ist das Fenster nicht per-Monitor-DPI-aware (`GetWindowDpiAwarenessContext`), kalibriert
  `MsaaCall` pro Fenster und Wurzel einmal (`accLocation` der Wurzel gegen `GetClientRect`/`GetWindowRect`, Abweichung > 2 px = logisch;
  oleaccs In-Process-Proxys melden physisch) und rechnet nur dann über `LogicalToPhysicalPointForPerMonitorDPI` um (Hit-Tests umgekehrt).
- **Router:** Claim `supplement` ohne Stitching für jedes Fenster eines fremden Prozesses (reine Win32-Fakten), `CanClaimPrimary =
  false`; `NodeSummary`: `fw = msaa`, `class` = Fensterklasse, kein `aid`.
- **Tests:** Unit/Vertrag ohne Desktop (`MsaaVocabularyTests`, `MsaaPathTests`, `MsaaOptionsTests`, `MsaaReadOnlyContractTests`),
  Desktop gegen `Uix.TestApp.Msaa` (`MsaaDriverDesktopTests`: Baum, Attribute, Rechtecke ≤ 2 px zum UIA-MSAA-Proxy, Hit-Test;
  `MsaaLifecycleDesktopTests`: Freigaben, Lanes (auch beendeter Prozesse), Stale, Hänger, Watchdog; Kindfenster und DPI-unaware über die
  TestApp-Optionen `--child-window`/`--dpi-unaware`; `MsaaDaemonDesktopTests`: Router per RPC, AK-M1, Picker mit
  Fake-Plattform), `CliMsaaDesktopTests` (echte `uix.exe`), Pool-Tests in `Uix.Platform.Windows.Tests`. Die TestApp steuert Hänger,
  langsame Getter und das Entfernen eines Knopfs über benannte Events (`--events <prefix>`: `.hang`, `.slow`, `.remove`).

### 14.6 Java-Access-Bridge-Treiber `Uix.Driver.Java` (S17)
```
 RoutedElementService ── JavaInspectionDriver (Daemon/Windows) ── JavaDriver : IDriver (Selektoren) + Inspektion (Baum, Props, Hit-Test, Claims)
                                                                   │ JavaDriver.cs (async): Bridge-Start, Claims/Diagnosen, Handshake, Fehlerabbildung
                                                                   │ JavaDriver.Calls.cs (auf dem Aufruf-Thread): Lesen, Walker, Pfade, Hit-Test
                                                                   ├─ JavaObjectTable: kanonische JavaObjects (isSameObject), Pins, Sweep
                                                                   └─ JabBridge: Pump-Thread (Windows_run) + Aufruf-Thread + Watchdog
                                                                        └─ JabSession pro Job ── IJabApi ── NativeJabApi (WindowsAccessBridge-64.dll)
```
- **Laden:** `NativeJabProvider` sucht `WindowsAccessBridge-64.dll` in System32, `JAVA_HOME\bin` und den `bin`-Ordnern der in
  `HKLM\SOFTWARE\JavaSoft\…` registrierten JDKs/JREs (nur lesend), lädt per `NativeLibrary` und bindet alle Exporte als
  `delegate* unmanaged` mit blittbaren Strukturen (`AccessibleContextInfo` 6188 Bytes, `vmID` = `int`, `JOBJECT64` = `long`); fehlt
  ein Export → `JabLoadException`. Die Bridge startet **lazy** beim ersten `SunAwt*`-Top-Level-Fenster (Claim) bzw. `java::`;
  `drivers.java.enabled: false` schaltet ab. Alle nativen Aufrufe liegen hinter `IJabApi` (später in einen Helper-Prozess auslagerbar,
  z. B. für 32 Bit).
- **Threads (Invariante 3):** `JabBridge` = Pump-Thread (`Windows_run`, danach dauerhafte Message-Loop) + ein Aufruf-Thread mit
  `BlockingCollection` von Jobs. `InvokeAsync(target, Func<JabSession,T>, timeout)` reiht einen Job ein; jeder native Aufruf läuft über
  `JabBridge.Native` (prüft den Thread, startet die Watchdog-Uhr). **Watchdog** (Timer, 1/10 des Budgets): läuft ein nativer Aufruf
  länger als `CallBudget` (1 s), wird die Bridge „busy“ („Java Access Bridge busy: Java window 0x… (java.exe, pid …) does not respond
  (its event dispatch thread is blocked); …“), alle wartenden Jobs werden aufgegeben (`TimeoutException`), neue schlagen sofort fehl;
  kehrt der Aufruf zurück, ist die Bridge wieder frei (Log „responds again“). Ein aufgegebener Job bricht beim nächsten nativen Aufruf
  ab (`JabAbandonedException`). Suchen melden ein belegtes Fenster als `Skipped` (→ `PartialResult`), Element-Aufrufe als `Timeout`.
  UIA/CDP/MSAA laufen auf eigenen Threads und sind nie betroffen (Desktop-Test mit eingefrorenem EDT + WinForms-TestApp).
- **Handshake:** Direkt nach `Windows_run` kennt die Bridge die laufenden JVMs noch nicht (Hello über Fensternachrichten, ~30 ms).
  `ClaimsAsync` und alle Wege zu Einstiegswurzeln (Attach, Baum, Suchen ab der Treiber-Wurzel, Hit-Test) fragen deshalb bis
  `HandshakeTimeout` (1 s) nach dem Start erneut (`WithHandshakeAsync`).
- **Referenzen (Invariante 15):** Jede Referenz eines Jobs ist zunächst *transient* in seiner `JabSession` und wird am Job-Ende
  freigegeben (auch bei Ausnahme oder Abbruch), außer die `JavaObjectTable` übernimmt sie (`Adopt`) als kanonisches `JavaObject`.
  Kanonisierung: Bucket `(vm, Fenster, Pfadschlüssel, Rolle)` + `isSameObject`; sonst **strukturelle Identität**: Swing erzeugt für
  Listen-/Combo-/Tabellenzellen bei jedem Aufruf ein neues Objekt (`isSameObject` greift nie) → ein Objekt des Buckets mit gleichem
  Namen, das noch am selben `indexInParent` unter demselben Elternobjekt hängt, gilt als dasselbe Element (ein an derselben Stelle
  *ersetztes* Control ist abgehängt, `indexInParent` −1, und bekommt ein neues); erst danach ein *gepinntes* Objekt gleicher VM und Rolle,
  das sich bewegt hat (≤ 16 Vergleiche – Zellen zahlen diese Suche so nie).
  Die Registry ruft `IReleasableHandle.Retain()` beim Speichern und `Release()` genau einmal beim Verwerfen (S17: `Retain` neu, Default
  leer); `JavaHandle` pinnt/entpinnt damit sein Objekt (`Fresh → Pinning → Pinned → Dropped`, threadsicher, blockiert nie; ein
  `Release` während des Pinnens macht `Retain` rückgängig; einmalig: ein verworfenes Handle pinnt nie wieder). **Freigegeben wird nur
  auf dem Aufruf-Thread zwischen zwei Jobs** (`Sweep` in der Wartung vor jedem Job und alle 500 ms): ungepinnte Objekte 1 s nach dem
  letzten Entpinnen bzw. nie registrierte nach 30 s ohne Nutzung, die ältesten über `MaxObjects`, beim Dispose alles. Vor dem Sweep
  stempelt `Settle()` alles, was der letzte Job berührt hat, auf das Job-Ende (sonst könnte ein Sweep direkt nach einer langen Suche
  früh berührte Treffer freigeben, bevor der Router sie registriert). Ein Handle, dessen Objekt freigegeben ist, ist veraltet
  (`ElementStale`), ebenso jedes Element eines geschlossenen Fensters (die Komponenten eines `dispose()`ten Frames leben in der JVM
  weiter). Ein Suchkontext, der zwischen zwei Segmenten freigegeben wurde, erscheint als `Skipped` (→ `PartialResult`), nie als stilles
  „kein Treffer“. `JavaDiagnostics` zählt transiente/eigene Referenzen, Freigaben, Aufrufe auf falschem Thread, Busy-Ereignisse.
- **Identität:** `j{vmID}:{n}` (eindeutig für die Lebensdauer des Daemons); Treiber-Wurzel `#java` (Rolle `#root`). Pfadschlüssel aus
  `indexInParent` ab dem Wurzel-Context (`""`, `"0/2/1"`).
- **Einstiegswurzeln und Claims:** Einstiegswurzel = Wurzel-Context (`getAccessibleContextFromHWND`) eines Java-Top-Level-Fensters
  (`SunAwt*` + `isJavaWindow`); `NativeWindow` = HWND. Claim `primary` mit Stitching nur für solche Fenster (der Rest wird aus
  Win32-Fakten beantwortet, ohne Bridge-Start). Der Router fragt beim Hit-Test ohne Tech nur primary-fähige Treiber (`ClaimsAsync(…,
  primaryOnly: true)`; die übrigen gelten bis zur nächsten vollen Anfrage als unbeantwortet), damit kein Fremdtreiber (z. B.
  CDP-Discovery) in den Picker-Hotpath gerät. `AttachAsync`: Host = Java-Fenster → dessen Wurzel (`>` und `>>`); Host = Desktop
  (`#32769`) → alle Java-Fenster (nur `>>`).
- **Diagnosen (AK-J2, Invariante 14):** fehlende DLL / Ladefehler / `enabled: false` → `unavailable`/`disabled` mit Grund; sonst
  `ready` mit Detail (DLL-Pfad, „running“ bzw. „starts with the first Java window“, Busy-Meldung, Hinweis „not enabled for all JVMs
  (jabswitch)“ aus einer rein lesenden Prüfung von `%USERPROFILE%\.accessibility.properties`, Diagnosen pro Prozess). Ein
  `SunAwt*`-Fenster, das die Bridge nach dem Handshake nicht kennt: 32-Bit-Prozess (`IsWow64Process2`) → „32-bit Java is not supported in
  Phase 3“, sonst „the Access Bridge is not enabled in this JVM“ mit System-Property und `jabswitch -enable` als Hinweis. Uix ruft
  `jabswitch` nie auf und schreibt keine Einstellung.
- **Vokabular:** Rolle aus `role_en_US` (klein, Läufe anderer Zeichen → `-`: `push button` → `push-button`); Keys `name`,
  `description`, `vname` (`getVirtualAccessibleName`, nur auf Anfrage: Filter, Generator-Keys, `Describe`), `process`; kein `attr`.
  `!showing` → `isOffscreen` ohne Rechteck. Generator-Profil: Ziel-Keys `name`, `vname`, `description`; Anker-Basis `process`;
  Label-Rolle `label`. `NodeSummary`: `aid`/`class` leer, `fw = java`, Name = `name` sonst `vname`.
- **Koordinaten:** Kalibrierung pro Fenster (`JavaCalibration`): Wurzel-Context gegen `GetWindowRect`; ≤ 2 px Abweichung = Identität
  (JDK 23, auch bei `uiScale` 1.5), sonst Skalierung + Versatz (ältere/system-aware JVMs), neu bei geänderter Fenstergröße; Rundung nach
  außen.
- **Hit-Test:** Fenster am Punkt (`WindowFromPoint` → `GA_ROOT`) → Wurzel-Context → `getAccessibleContextAt` (übernommen, nur wenn das
  Ergebnis den Punkt wirklich enthält: Swing beantwortet es über den AWT-Event-Monitor, der nur Punkte kennt, an denen die Maus war) →
  eigener Abstieg über die Rechtecke sichtbarer Kinder mit einer Ebene Vorausschau (ein `page-tab` ist nur sein Reiter, seine Seite liegt
  darunter) → Pfadschlüssel über die Elternkette → Kanonisierung (dieselbe Identität wie die Suche).
- **Tests:** `Uix.Driver.Java.Tests`: Unit gegen `FakeJab` (strikte Referenzbuchführung: Use-after-Release, Doppelfreigabe, falscher
  Thread als Verstöße; Einfrieren wie ein blockierter EDT; Objekte, die bei jedem Aufruf neu sind) und `FakeJavaHost` – Baum, Identität,
  Pfade, Kalibrierung, Hit-Test, Attach, Stale, Pins, Diagnosen (DLL fehlt, Ladefehler, aus, Bridge aus in der JVM, 32 Bit, Handshake),
  Busy/Erholung, Abbruch, Nebenläufigkeits-Stress mit 0 Lecks; Desktop per RPC gegen die Swing-TestApp (AK-J1: Selektoren, Generator
  100 % eindeutig, Rechtecke ≤ 2 px bei `uiScale` 1.0/1.5 gegen die Geräte-Rechtecke, die die App selbst meldet, Picker ohne Tech,
  Hit-Test-p95, Hänger-Isolation gegen die WinForms-TestApp, JVM ohne Bridge); `CliJavaDesktopTests` (echte `uix.exe`).
  `tests/TestApps/Swing/UixSwingTestApp.java` wird von `tests/Shared/Java/SwingTestApp.cs` zur Testzeit per `javac --release 17` nach
  `artifacts/swing-testapp` gebaut (Mutex, nur bei neuerer Quelle) und mit der Bridge-System-Property gestartet; ohne JDK überspringen
  sich die Tests. Steuerung über stdin (`bounds`, `freeze <ms>`, `remove <name>`, `exit`; EOF beendet die JVM).

### 14.7 Multi-Tech im Inspector, Generator-Alternative, MCP, Python (S18)
- **Inspector:** siehe §10.1 „Multi-Tech“. Keine Protokolländerung: „Inspect with …“ nutzt `element.fromPoint { tech }` auf die
  Elementmitte (das optionale `element.alternatives` aus `SPEC.md` §6.7.2 war nicht nötig).
- **CDP-Alternative im Generator** (`SelectorService.TryWebAlternativeAsync`, nur `selector.generate` über RPC, nicht im Picker):
  - Voraussetzungen: UIA-Element mit `fw = "Chrome"`, sichtbares Rechteck und Treiber `cdp` bereit.
  - Ablauf: strenger Hit-Test `cdp` auf die Mitte. Die Kanten müssen auf ≤ 3 px passen, und der generierte CDP-Selektor muss
    eindeutig sein.
  - Ergebnis: Die Variante kommt an die erste Stelle der höchstens drei Alternativen.
  - Budget: eigenes Budget von 1,5 s. Fehler oder ein Zeitablauf lassen nur die Variante weg; ein Abbruch durch den Aufrufer wird
    weitergereicht.
- **CDP-Hit-Test (NFR):** `CdpBrowser.SnapshotAsync(…, refreshAhead: true)` aus `CdpDriver.HitAsync`.
  - Ist der gecachte Snapshot älter als die halbe Lebensdauer (150 ms), startet genau eine Hintergrundaufnahme pro Seite
    (`_prefetching`). Voraussetzung: Die letzte Aufnahme der Seite dauerte weniger als 150 ms (`_captureCosts`); sonst käme der
    Snapshot halb gealtert an und würde die Arbeit des Renderers nur verdoppeln.
  - Die Hintergrundaufnahme ersetzt nur einen vorhandenen, älteren Eintrag. Damit gewinnt eine erzwungene Aufnahme, und eine
    getrennte Session bleibt entfernt. Fehler werden beobachtet und verworfen.
  - Das Höchstalter von 300 ms ändert sich nicht.
  - Picker-Hover wartet damit praktisch nie auf eine Aufnahme: p95 vorher 44–66 ms, nachher 20–28 ms.
- **MCP:** `McpHost.Instructions` nennt die Fremdtreiber, den Tech-Präfix und `also:` (< 4096 Zeichen, `McpServerTests`).
  `ToolText.Drivers(hello)` ergibt die Zeile „Drivers: …“ in `uix_tree_roots`. Beschreibungen sind treiberneutral.
- **AK-X1-Tests:**
  - `InspectorDesktopTests.Multi_tech_inspect_…`: echte Shell, echter Daemon per Autostart, MSAA-TestApp.
  - `McpMultiTechDesktopTests` in `Uix.Cli.Tests`: echte `uix.exe mcp`, MSAA und Java.
  - `PythonMultiTechDesktopTests` in `Uix.Python.Tests`, mit `python/tests/test_multitech.py`: einziger Desktop-Test dieses Projekts.
    Er startet den Daemon dieses Builds über `UIX_EXE`.
  - `CdpDesktopTests.Generator_offers_the_cdp_selector_…`.

## 15. Aktionen (Phase 4, ab S19)
### 15.1 Ergebnisse der Probes (vor S19)
Wegwerf-Code im Scratchpad (danach gelöscht), 2026-12-03, Windows 11 Pro 26200, **ein** Monitor 2560 × 1440, Edge 139, JDK 23.
Hardware-Teile nur gegen eigene Testfenster, mit Idle-Prüfung und Low-Level-Hook-Wächter (0 physische Eingaben während der Läufe).

- **P1 Vordergrund (aus einem Hintergrundprozess):** `SetForegroundWindow`, UIA `SetFocus` auf das Fenster bzw. auf ein Textfeld und
  `BringWindowToTop` holen ein fremdes Fenster **nicht** in den Vordergrund (Rückgabe `false`, Windows aktiviert das Fenster nur
  „im Hintergrund“). Ausnahme: Nach mehr als `ForegroundLockTimeout` (hier 200 s) ohne Nutzereingabe gelingt es einmal – nicht
  verlässlich. UIA `SetFocus` auf ein Steuerelement setzt aber den **Tastaturfokus innerhalb** des Hintergrundfensters
  (`HasKeyboardFocus` true, `GotFocus` in der App) – reicht für `action.focus` (semantisch), nicht für Hardware-Tastatur.
  → Die in `SPEC.md` §10.2.9 vorgesehenen „sauberen Wege“ scheitern im Normalfall. Verlässlich ist nur ein Hardware-Klick (P3).
- **P2 modale Dialoge:**

  | Weg | Rückkehr | Zielprozess währenddessen per UIA |
  |---|---|---|
  | UIA `Invoke` auf WinForms-Button (WinForms-eigener UIA-Provider) | erst nach Schließen des Dialogs | **gar nicht erreichbar**: Lesen aus demselben Prozess → UIA-Timeout nach 2 s, aus einem anderen Prozess 40 s; auch der Dialog selbst ist per UIA nicht lesbar (per MSAA schon, 1 ms) |
  | UIA `Invoke` auf nativen Win32-`BUTTON` (UIA-Proxy) | 3 ms | erreichbar |
  | UIA `Invoke` auf WPF-Button | 5 ms (WPF führt asynchron aus) | erreichbar (23 ms) |
  | MSAA `accDoDefaultAction` (oleacc, HWND des WinForms-Buttons, STA) | ~1 s, Dialog offen | erreichbar; der Dialog lässt sich per UIA lesen und schließen (`Invoke` auf „OK“, 4 ms) |
  | MSAA `accDoDefaultAction` auf nativem `BUTTON` | 2 ms | erreichbar |
  | JAB `doAccessibleActions` mit `JOptionPane` (P5) | erst nach Schließen | **jeder** weitere JAB-Aufruf blockiert ebenfalls bis dahin (globale Serialisierung der DLL) |

  → Ein eigener Action-Worker mit `dispatched: true` (Plan R2) verhindert nur das Hängen des Requests; die typische Folge „Speichern
  → Bestätigungsdialog bedienen“ ist danach bei WinForms (UIA) und Java nicht möglich, bis jemand den Dialog von Hand schließt.
- **P3 `SendInput`:** Größe `INPUT` = 40 Byte (x64). Absolute Koordinaten (`MOUSEEVENTF_ABSOLUTE | VIRTUALDESK`): Windows rechnet
  `pixel = ⌊n · w / 65536⌋`; `round(x · 65535 / (w − 1))` lag an einer von sieben Stellen 1 px daneben, `⌊…⌋`-Varianten öfter –
  richtig ist `n = ⌈(x − vx) · 65536 / w⌉` (prüfen per `GetCursorPos`). Ein Batch aus Bewegen, Down und Up auf ein **Hintergrundfenster**
  kam nach 52 ms an der exakten Stelle an **und holte das Fenster in den Vordergrund**. Doppelklick (`clicks=2`), Strg+Rechtsklick,
  `KEYEVENTF_UNICODE` (`äöü ß € 😀 Aa1`, als `VK_PACKET`; ein Surrogatpaar erscheint kurz als halbes Zeichen bzw. U+FFFD, danach
  korrekt) in WinForms, WPF (TestApp) und Swing (P5), `Ctrl+A` + `Delete` und `Ctrl+Shift+S` funktionieren; danach keine Taste gedrückt
  (`GetAsyncKeyState`). **`GetLastInputInfo` zählt auch injizierte Eingaben** – nach eigenen Injektionen sieht der User „aktiv“ aus;
  Idle-Prüfungen brauchen den Zeitstempel der letzten *physischen* Eingabe aus dem Hook. Gemischte DPI/mehrere Monitore waren nicht
  prüfbar (manueller Test).
- **P4 CDP-`Input.*`** (privates Edge, `--force-device-scale-factor=1.25`, `--site-per-process`): `Input.dispatchMouseEvent` in
  CSS-Pixeln des Hauptframe-Viewports trifft exakt (`isTrusted: true`), Doppelklick (`clickCount` 1, 2) und Strg+Rechtsklick
  (`modifiers: 2`) inklusive; ein Button in einem **cross-site-OOPIF** wird über die Session der Seite mit Hauptframe-Koordinaten
  (Content-Box des `iframe` aus `DOM.getBoxModel` + lokale Quads der OOPIF-Session) getroffen, ebenso über die eigene Session mit
  lokalen Koordinaten. `DOM.focus` + `Input.insertText` im **geschlossenen** Shadow-DOM (Unicode), `dispatchKeyEvent` mit
  `commands: ["selectAll"]` + `Delete` leert, `DOM.resolveNode` + `Runtime.callFunctionOn` (`selectOption`) löst `input` und `change`
  aus, `DOM.scrollIntoViewIfNeeded` + Klick funktioniert. Alles auch, während Edge **nicht** im Vordergrund ist (kein Fokus nötig).
  Verdeckung im DOM: `DOM.getNodeForLocation` liefert das verdeckende Element (Prüfung `receivesEvents` wie geplant). Bestätigt §6.2.
- **P5 JAB-Aktionen** (`WindowsAccessBridge-64.dll` aus System32): Exporte `doAccessibleActions`, `getAccessibleActions`,
  `setTextContents`, `requestFocus`, `add/clear/selectAllAccessibleSelectionFromContext`, `getAccessibleSelectionCountFromContext`,
  `setCaretPosition`, `selectTextRange` vorhanden. **Aktionsnamen sind lokalisiert** (`Klicken`): Die Default-Aktion ist der erste
  Name aus `getAccessibleActions`, nie ein fester String. `setTextContents` ersetzt den Text (Unicode, auch `JPasswordField`),
  `requestFocus` setzt den Fokus **und holt das Java-Fenster in den Vordergrund** (Nebenwirkung), `addAccessibleSelectionFromContext`
  wählt in `JComboBox` (feuert kurz `-1`, dann den Index) und `JList` (nach `clear` ersetzend, sonst additiv); Default-Aktion einer
  `JCheckBox` schaltet um. Modaler Dialog: siehe P2.

**Entscheidungen (vom User freigegeben, eingearbeitet in SPEC-PHASE4 v0.2 §5.8, §5.9, §6):**
1. *Vordergrund (E15/§5.9):* Hardware-Tastatur (`type` per Hardware, `sendKeys`) holt das Fenster per Hardware-Klick in den
   Vordergrund, wenn es nicht schon vorn ist: bei editierbaren Zielen ein Klick ins Ziel selbst (setzt nur den Caret), sonst ein Klick auf
   die UIA-Titelleiste (`TitleBar`) des Top-Level-Fensters, wenn vorhanden, sichtbar, unverdeckt **und der Punkt nachweislich tote
   Caption-Fläche ist** (`WM_NCHITTEST == HTCAPTION`, UIA-Hit-Test trifft die `TitleBar` selbst, kein Kind); nur mit `hardware` in der
   Policy; sonst `ActionFailed foregroundDenied`.
   `SetForegroundWindow` bleibt erster (meist erfolgloser) Versuch. `action.focus` bleibt rein semantisch.
2. *Moduswahl (E11) und R2:* `auto` vermeidet Wege, die den Zielprozess bzw. die Bridge blockieren können: UIA-Elemente des
   Frameworks `WinForm` mit eigenem HWND → MSAA `accDoDefaultAction` über oleacc (Methode `uia.msaaDefaultAction`), ohne HWND →
   Hardware-Klick; Java-Klicks in `auto` → Hardware-Klick (verdeckt → `occluded`, kein stiller Rückfall). Explizites
   `mode: semantic` nutzt weiterhin UIA `Invoke` bzw. `doAccessibleActions`; kehrt der Aufruf nicht in 1 s zurück, kommt
   `dispatched: true` mit der Warnung `TargetBusy` („UIA/Java für diesen Prozess bzw. alle JVMs bis zum Ende der Aktion nicht
   erreichbar“).
3. *Kleinere Präzisierungen (ohne Designänderung):* Normierung `⌈x · 65536 / w⌉`; Idle-Prüfung über den Hook-Zeitstempel statt
   `GetLastInputInfo`; JAB-Default-Aktion über `getAccessibleActions`; Nebenwirkung von Java-`requestFocus` dokumentieren.

### 15.2 Umsetzung S19 (Sicherheitsmodell, Auto-Wait, Protokoll)
- **Ablauf in `ActionService.RunAsync`:** Guard 1 (freigeschaltet), 2 (Client: `GetNamedPipeClientProcessId` → IL/AppContainer, pro
  Sitzung einmal ermittelt) und 9 (Chords, statisch) → `ActionWaiter.WaitAsync` mit Resolver (Selektor: `SelectorMatcher` mit
  `StopAfter = 2`, für die Meldung `ambiguous` ein zweiter Lauf mit `StopAfter = 1000`; `elementId`: `ResolveNodeAsync`, veraltet →
  sofort `ElementStale`) und Bewertung pro Runde: `IActionableDriver.ReadStateAsync` → Guard 4–8 (`ResolveProcesses`: Top-Level-
  Fenster, UWP über das Element) → `ActionPlanner.Plan` → `ActionabilityRules.EvaluateAsync`. Danach `dryRun`-Ergebnis oder genau ein
  `IActionExecutor.ExecuteAsync`; im `finally` eine Audit-Zeile und eine Log-Zeile (ohne Text).
- **Fehlerabbildung** (`DaemonRpcTarget.RunActionAsync`): `ActionRejectedException` → -32009/-32010/-32004 mit `ActionErrorData`
  (`reason`, `process`), `ActionNotActionableException` → -32011 (`count`, `waitedMs`, `unmet`, `matches` als registrierte
  `NodeSummary`), `ActionFailedException` → -32012, `SelectorSyntaxException` → -32001 mit Position; Parameterfehler vorher als
  `InvalidParams` (Tasten-Syntax mit `start`/`end`/`expected` wie `SelectorSyntax`; Meldungen nennen nie den Text, nur die Länge).
- **Komposition:** `DaemonServer(…, ActionComposition)`; ohne Angabe `ActionComposition.ReadOnly`. Die `ExecutorFactory` ruft der
  `ActionService` nur bei `Policy.Enabled` (Test `Read_only_daemon_refuses_every_real_action_and_has_no_executor`). S19 registriert im
  `DaemonHost` noch keine Ausführer.
- **UIA-Zustand** (`UiaDriver.ReadActionFactsAsync`, Lane des Elements, `UiaContext.ActionCache`): `IsEnabled` (nicht unterstützt =
  aktiviert), `IsOffscreen`, `BoundingRectangle`, `IsKeyboardFocusable`, `HasKeyboardFocus`, `IsPassword`, `FrameworkId`,
  `NativeWindowHandle`, `ProcessId`, `ControlType`, Pattern-Verfügbarkeit (Invoke, Toggle, SelectionItem, ExpandCollapse,
  LegacyIAccessible, Value, Selection, ScrollItem, ItemContainer), `Value.IsReadOnly`, `LegacyIAccessible.DefaultAction`; das
  Top-Level-Fenster über das nächste HWND (Raw-View-Walker) und `GA_ROOT`. `receivesEvents`: Prozess des Wurzelfensters unter dem
  Punkt = Prozess des Top-Level-Fensters, dann UIA-Hit-Test auf der Lane des Fensters unter dem Punkt und Vergleich der RuntimeIds
  aufwärts (Raw View).
- **Review (S19):** `audit.logText` schreibt Text nur bei `executed`/`dispatched`/`dryRun` (vorher konnte ein abgebrochener Aufruf
  auf ein sensibles Ziel ihn loggen); Sensibilität wird in jeder Runde gesammelt. `PartialResult` mit < 2 Treffern →
  `IncompleteResolutionException` (Runde nicht aufgelöst, am Ende `Timeout`). Selektor-Ziele, die beim Prüfen veralten, werden neu
  aufgelöst (`RetryStaleTargets`). Ein Hänger nach früheren Runden ist `Timeout` (`HangThreshold` 1 s). Mehrdeutigkeitszählung mit
  eigenem Budget (500 ms). `dryRun`-`policy` in der Reihenfolge 1, 2, 9, 4–7, Modus, 8 (`CheckSensitive` getrennt). AppContainer
  unbekannt → Client verweigert; Eltern-PID nur für WebView2-Prozesse (Toolhelp-Snapshot). `TypeParams.ToString()` redigiert den Text.
  Allowlist-Pfade werden beim Parsen geprüft und normalisiert. `uix daemon --pipe <Sitzungs-Pipe>` = ohne `--pipe`.
- **Audit:** `ActionAudit` schreibt JSON Lines unter einem Lock, rotiert nach `maxSizeMb` (`.1` … `.keep`), meldet Schreibfehler einmal
  ins Daemon-Log und lässt die Aktion nie scheitern. `text` ist `<redacted N chars>`, außer bei `audit.logText` und nicht sensiblem
  Ziel.

### 15.3 Umsetzung S20 (UIA-Aktionen, Win32-Hardware-Input)
- **Komposition:** `ActionComposition.ExecutorFactory` ist `Func<ActionRuntime, IActionExecutors>` (`ActionRuntime`: Policy,
  Plattform, Zustandsleser, Log, `PickerActive`) und wird nur bei `Policy.Enabled` aufgerufen. Der `DaemonHost` registriert
  `WindowsActionExecutors` (`Uix.Daemon/Windows`): semantisch `UiaActionExecutor` (mit `MsaaWindowDefaultAction.Run` für D2),
  Hardware `HardwareExecutor` über `WindowsHardwarePlatform`. `IActionFlash` = `WindowsActionFlash`: eigene `HighlightOverlay`-
  Instanz (grün, 2 DIP, Label `uix · click` …), 500 ms, fire-and-forget, nie im Weg (`WS_DISABLED`, nicht im Screenshot); erzeugt
  erst beim ersten Flash. `ActionService` prüft vor einem Hardware-Dispatch den Picker (`PickerBusy`, Guard-Schritt 10) und schreibt
  `activation` ins Audit.
- **Action-Threads** (`Uix.Platform.Windows/Threading/ActionWorkers`): pro Aktion ein eigener Thread (UIA: MTA, MSAA: STA), nie die
  Lane. Phase 1 bis zum Dispatch (`DispatchGate.Begin`) mit Frist 5 s und Abbruch – wer aufgibt, verhindert den Dispatch
  (`Begin` wirft); Phase 2 bis zur Rückkehr ≤ 1 s, sonst `dispatched: true` + `TargetBusy` (der Thread bleibt im Ziel hängen, wird
  nicht abgebrochen); Phase 3 Verifikation ≤ 2 s. Höchstens 4 hängende Threads (`ActionWorkersBusyException` → `driverError`).
- **UIA semantisch** (`UiaActionExecutor`): `click`/`invoke` nach der geplanten Methode (`Invoke`, `Toggle`, `SelectionItem.Select`,
  `ExpandCollapse`, `LegacyIAccessible.DoDefaultAction`, vorher `ScrollItem.ScrollIntoView` wenn vorhanden), `type` per
  `Value.SetValue` (anhängen = alter Wert + Text, Verifikation außer bei Passwortfeldern), `focus` per `SetFocus` + `HasKeyboardFocus`,
  `select` auf Einträgen direkt, auf Containern über `ItemContainer.FindItemByProperty` (exakter Name) bzw. den n-ten auswählbaren
  Eintrag, `VirtualizedItem.Realize`, ggf. Aufklappen (danach wieder zu), `Select`/`AddToSelection`, Verifikation über
  `IsSelected`. Fehler: `UIA_E_ELEMENTNOTENABLED` → `notEnabled`, fehlendes Pattern → `unsupported`, Eintrag fehlt → `notFound`.
  Zusätzlich `IActionTargetControl` für den Hardware-Weg (Scrollen, Fokus, Wert lesen, tote Caption-Punkte: UIA-`TitleBar`, Punkte
  bei 50/35/65/20/80 % der Breite, `WM_NCHITTEST == HTCAPTION`, Wurzelfenster unter dem Punkt = Ziel, UIA-Hit-Test = `TitleBar`).
- **D2:** `uia.msaaDefaultAction` (WinForms mit eigenem HWND und Default-Aktion) ruft `accDoDefaultAction(CHILDID_SELF)` über
  `AccessibleObjectFromWindow(OBJID_CLIENT)` auf einem eigenen STA-Thread (`Uix.Driver.Msaa/Actions/MsaaWindowDefaultAction`, einzige
  Ausnahme im Read-only-Vertragstest). Ein **explizites** `mode: semantic` plant für WinForms `uia.invoke` (`MayBlock`), damit der Client
  den UIA-Weg bewusst wählen kann (Probe P2: `dispatched` + `TargetBusy`).
- **Hardware** (`HardwareExecutor`, daemonweit per Semaphor serialisiert): Picker/`desktopLocked` → Zustand lesen → UIPI (Element- und
  Fensterprozess ≤ Daemon-IL, sonst `AccessDenied` vor jedem Senden) → ggf. scrollen → Hook-Wächter (`UserInputWatch` auf dem
  Win32-UI-Thread, nur während der Aktion) → Aktion. Vor **jedem** Batch: Abbruch, Picker, physische Eingabe seit Start
  (`userInput`), beim ersten Batch auch gehaltene Modifier; ein Klick = ein Batch direkt nach erneuter Stabilitäts- (50 ms),
  Sichtbarkeits- und Hit-Test-Prüfung. Teilweise eingefügte Batches und Exceptions aus `SendInput` lassen sofort alles los, was der
  Batch gedrückt haben könnte. Tastatur: D1 (schon vorn → `SetForegroundWindow` → Klick ins editierbare Ziel → tote Caption-Fläche →
  `foregroundDenied`), Fokus per UIA (außer nach Klick ins Ziel), `replace` = `Ctrl+A`, `Delete` (bei lesbarem, nicht sensiblem Ziel
  geprüft, dass es leer ist), sonst `Ctrl+End`; Text in Häppchen ≤ 32, vor jedem Häppchen muss der Zielprozess vorn sein. Cursor-
  Restore als injizierte absolute Bewegung (nicht `SetCursorPos`, damit Hooks sie nicht für physisch halten). Nach einem Klick ohne
  Zielprozess im Vordergrund Warnung `ForegroundChanged`. `SendInput` läuft auf dem Thread `Uix.Input` (`InputThread`).
- **Input-Bausteine** (`Uix.Platform.Windows/Input`, CsWin32): `NativeInput` (Spiegel von `INPUT`, `ToString` ohne Zeichen),
  `InputBatches` (Klick, Chord, Text, Häppchen, `ReleasesAfter`, Normierung), `KeyboardMap` (genau die Tasten der Grammatik,
  Navigationstasten als Extended Keys, keine Win-/Shell-Tasten), `InputInjector`, `ForegroundControl`, `KeyboardState`,
  `UserInputWatch` (ignoriert `LLMHF_INJECTED`/`LLKHF_INJECTED`, auch `LOWER_IL_INJECTED`).
- **Befund (S20, 2026-12-03):** Eine UIA-Pattern-Methode (`Invoke`, `Toggle`, `SelectionItem.Select`, `Value.SetValue`; WPF und WinForms)
  lässt Windows das **Fenster der Ziel-App** in den Vordergrund holen, auch wenn der Aufrufer im Hintergrund läuft und der User nur
  20 s inaktiv war – ebenso mit einem einfachen `System.Windows.Automation`-Client (PowerShell), also kein Uix-Effekt. Die MSAA-Default-
  Aktion tut das nicht. Uix ruft im semantischen Modus nie `SetForegroundWindow`. AK-U1 ist deshalb so abgesichert: Cursor unverändert,
  **keine fremde** App kommt nach vorn; das Ziel selbst darf. (Widerspricht P1 für `SetFocus` aus einem Hintergrundprozess nicht: dort
  ging es um *fremde* Aktivierung durch den Aufrufer.) Vom User so freigegeben; AK-U1 in SPEC-PHASE4 entsprechend präzisiert.
- **Weitere Beobachtung:** Während eine semantische UIA-`Invoke` in WinForms hinter einem Modaldialog hängt, braucht die erste
  desktopweite Suche (`window[process=…] >> …` auf eine andere App) einmal ~3 s (UIA-Timeout beim Lesen der blockierten WinForms-
  Fenster), danach ist sie wieder schnell – vorhandene Hänger-Behandlung der Lanes.
- **Review (S20):** Nach einem Klick bzw. getippten Tasten wird nicht sofort gelesen: `SendInput` kehrt zurück, bevor das Ziel die
  Eingabe verarbeitet hat, und ein UIA-Lesen (gesendete Nachricht) kann die Tasten in der Eingabe-Queue überholen. Vordergrund, Cursor
  und Feldinhalt werden deshalb bis `SettleTimeout` (500 ms) gepollt; Verifikations-Lesungen laufen mit eigener Frist
  (`ReadTimeout` 2 s) statt mit dem Abbruch-Token, ein nicht lesbares Feld heißt „nicht verifiziert“. Jede Exception nach dem ersten
  eingefügten Batch wird zu `ActionFailed` (`cancelled`/`driverError`) mit `partial: true` und `activation`. Der Aktivierungsklick ins
  Ziel durchläuft dieselbe Stabilitäts-/Hit-Test-Prüfung wie jeder Klick; `activation` steht erst nach dem gesendeten Klick fest; nach
  physischer Nutzereingabe kein Cursor-Restore. Semantisch: Das Nachlesen nach einem zurückgekehrten Dispatch (Wert, Fokus,
  `IsSelected`) macht nie einen Fehler, sondern `verified: null`; die MSAA-Default-Aktion prüft Objekt und Default-Aktion **vor**
  `DispatchGate.Begin` (fehlt sie → `NotActionable unsupported`, nichts ausgeführt). Test-Daemons in Desktop-Tests ohne
  `Category=Input` laufen mit `--no-hardware` (Hardware nur für `dryRun`-Fälle per `StartWithHardwareAsync`).
- **Abweichungen von SPEC v0.4 (vom User bestätigt, in SPEC-PHASE4 v0.5 §5.9/§6.1 übernommen):** (1) `SPEC.md` §8.1.1: Meldet UIA beim Dispatch `ElementNotEnabled` bzw.
  `ElementNotAvailable`, kommt sofort `NotActionable notEnabled` bzw. `ElementStale` – kein erneutes Warten/Auflösen im Ausführer (der
  Waiter hat unmittelbar davor „aktiviert“/„vorhanden“ festgestellt; ein Retry nach begonnenem Dispatch widerspräche Invariante 17).
  (2) `SPEC.md` §10.2.9 „Vordergrund vor dem Klick“: Für Zeigeraktionen ersetzt der Hit-Test (Wurzelfenster unter dem Punkt gehört dem
  Zielprozess, UIA-Hit-Test trifft das Element) die Vordergrundprüfung – ein Klick darf ein Hintergrundfenster treffen (er holt es nach
  vorn, P3); nur Tastatur-Batches verlangen den Zielprozess im Vordergrund.
- **TestApps:** WPF und WinForms mit `--actions [--action-log PATH]` (eigenes Fenster, das Hauptfenster bleibt unverändert), WPF
  `--delay-ms N` (Arm-Buttons für verzögertes Aktivieren/Erscheinen, Bewegung, Verdeckung), WinForms `--dialog-autoclose-ms N`
  (Modaldialog „Uix Dialog“). Das Action-Log enthält nie getippten Text, nur Längen.

### 15.4 Umsetzung S21a (CDP-Aktionen)
- **Zwei Stufen im Client** (`CdpMethods`): `Allowed` (Lesen, unverändert) und `ActionAllowed` (`Input.dispatchMouseEvent/
  dispatchKeyEvent/insertText`, `DOM.focus/scrollIntoViewIfNeeded/resolveNode`, `Runtime.callFunctionOn/releaseObject`).
  `EnsureAllowed(method, params, grant, sessionId)` lässt Aktions-Methoden nur mit einer lebenden `CdpActionGrant` für genau diese
  Session durch und prüft die Parameter (Maus nur moved/pressed/released, `pointerType: mouse`; Tasten nur keyDown/keyUp/rawKeyDown/
  char, Editierbefehle nur `selectAll`/`moveToEndOfDocument`; Knoten nur per `backendNodeId`; `callFunctionOn` nur mit einer Funktion
  aus `CdpActionFunctions` – Phase 4: `selectOption` – auf einem `objectId`, Argumente nur Werte). `ForbiddenMethods`/
  `ForbiddenPrefixes`/`ForbiddenDomains` gelten für beide Stufen. `CdpActionGrant` hat einen internen Konstruktor; ausgestellt nur von
  `CdpBrowser.Grant(pageSession)` (Seite + alle OOPIF-Sessions darunter) für den `CdpActionExecutor`, widerrufen per `Dispose` am Ende
  der Aktion. `CdpConnection.SendAsync(…, grant, timeout)` (eigene Frist pro Kommando) und `PostAsync` (nur Aktions-Stufe, wartet
  nicht, auch an eine hängende Session – zum Loslassen).
- **Zustand** (`CdpActionableDriver`, nur Lese-Stufe): frische Aufnahme (≤ 100 ms) + `Accessibility.getPartialAXTree`-Eigenschaften
  (`AxStates`: `disabled`, `readonly`, `editable`, `focusable`, `focused`). `enabled` = AX + `disabled`-Attribut (auch über `fieldset`/
  `optgroup`), `editable` = Textfeld-`input`/`textarea` ohne `readonly` oder `contenteditable`, `sensitive` = `DomNode.IsSecretField`
  (Passwort, `autocomplete` `current-password`/`new-password`/`one-time-code`), `visible` aus Rechteck/`isOffscreen` und sichtbarer
  Seite, `CanScrollIntoView` bei vorhandener Box. `ProcessId` = Browserprozess, `TopLevelWindow` = Wurzel des Andockfensters,
  `PageUrl`/`DocumentUrl` für `allowedOrigins` (Guard Schritt 7 prüft beide). Methoden: `cdp.input` (click, invoke, sendKeys; zielen
  auf einen Punkt → `visible` + `receivesEvents`), `cdp.insertText`, `cdp.selectOption` (`select` mit `itemText`/`itemNth` oder
  `option`), `cdp.focus`. Nie blockierend (`SemanticMayBlock = false`): `auto` nimmt immer die Seiten-Events.
- **`receivesEvents`:** `DOM.getNodeForLocation` mit `ignorePointerEventsNone: false` (der Picker behält `true`), Treffer = Ziel oder
  Nachfahre; im Hardware-Modus zusätzlich: Wurzelfenster unter dem Punkt gehört dem Browserprozess (`ICdpHost.RootProcessAt`).
- **Ausführung** (`CdpActionExecutor`, zugleich `IActionTargetControl` für Hardware auf CDP-Elementen): eigene frische Aufnahme vor dem
  ersten Event (Navigation → `ElementStale`), Freigabe, ggf. Scrollen + neue Aufnahme + Hit-Test direkt vor dem Klick; Maus-Events in
  CSS-Pixeln des Hauptframe-Viewports an die Session der Seite; `type` per `DOM.focus` (Session des Elements) + `selectAll`/`Delete`
  bzw. `moveToEndOfDocument` + `Input.insertText`; `sendKeys` über `CdpKeys` (layoutunabhängig wie `KeyboardMap`); `select` per
  `resolveNode` → `callFunctionOn(selectOption)` → `releaseObject` (gepostet). Jedes Gedrückte steht auf einem Stapel und wird auf
  jedem Weg losgelassen (gepostet, wenn die Seite hängt). Frist 1 s pro Event-Kommando (Text + 1 ms je 20 Zeichen); Timeout nach dem
  ersten Event → `dispatched` + `TargetBusy`; andere Ausnahme danach → `ActionFailed` mit `partial`. Verifikation mit eigener Frist
  (`ReadTimeout` 2 s) über eine neue Aufnahme (`inputValue`, `optionSelected`, AX `focused`); Werte sensibler Felder speichert
  `DomSnapshotBuilder` nie (`DomNode.InputValue` bleibt `null`).
- **Komposition:** `DaemonHost` registriert `CdpActionableDriver(cdp)` als Zustandsleser; `WindowsActionExecutors` bekommt den
  `CdpDriver` und liefert `CdpActionExecutor` für `Semantic("cdp")` und als `IActionTargetControl` des `HardwareExecutor` (tote
  Caption-Punkte delegiert an den UIA-Ausführer). Ohne `--allow-actions` existiert weder Ausführer noch Freigabe.
- **Befund (2026-12-04, Edge 139):** `DOM.getNodeForLocation` erwartet **Dokument**-Koordinaten (Viewport-Punkt + Scroll-Offset) und
  trifft nur den sichtbaren Teil; Viewport-Koordinaten einer gescrollten Seite treffen nichts oder das Falsche. Das betraf auch den
  Picker-Hit-Test aus S15 (nur bei gescrollten Seiten); `HitTestAsync` addiert jetzt `DomNode.DocumentScroll` (CSS-Pixel aus der
  Aufnahme, in OOPIFs das des Frame-Dokuments). Der Fake-Browser rechnet seither ebenso (Regression: drei Tests ohne den Fix rot).
- **Web-TestApp:** `actions.html` (+ `actions-frame.html`, `actions-oopif.html` über `{{OTHER_ORIGIN}}`): Buttons (verzögert
  aktiviert, deaktiviert, blockierender Handler, verdeckt, unter dem Falz), Text-/Passwort-/Code-/Read-only-Felder, `textarea`,
  `contenteditable`, `select` einfach/mehrfach, offener und geschlossener Shadow Root, Same-Origin-Frame und OOPIF; Log `<ol id="log">`
  (Frames per `postMessage`), sensible Felder nur mit Länge. Tests lesen es per `cdp::li[text="…"]`.
- **Review (S21a):** (1) Ein Loslassen verlässt den Stapel erst, wenn es gesendet ist; `CdpConnection` wirft für „nicht gesendet, die
  Session hängt“ `CdpSessionHungException` (eine `TimeoutException`), und Aktions-Kommandos warten nicht abbrechbar auf den Sende-Lock –
  ein Abbruch trifft so nur noch das Warten auf die Antwort (= gesendet). `PressAsync` legt das Loslassen vor dem Drücken auf den
  Stapel und nimmt es nur wieder herunter, wenn das Drücken nie ankam; `_begun` bleibt aus, wenn schon das erste Kommando nicht
  gesendet wurde (dann `Timeout`, nicht `dispatched`). Das genaue Zeitfenster „Antwort auf das Drücken da, Abbruch vor dem Loslassen“
  ist mit dem Fake nicht deterministisch herstellbar; abgesichert sind die Bausteine (`CdpConnectionTests`: nicht gesendet = eigener
  Typ) und die Invariante (genau ein `mouseReleased` bei Abbruch). (2) `allowedOrigins` strukturell (`OriginPrefix`: Schema/Host/Port
  exakt, Pfadpräfix, nie Benutzerinfo) statt `StartsWith` – `http://127.0.0.1:x@evil.example/` und `https://intranet.example.evil.com/`
  kamen vorher durch. (3) Maus-Parameter: `button` nur `none/left/middle/right` (kein `back`/`forward`), `buttons` 0…7, `clickCount`
  0…3. (4) Vertragstest: Freigaben ausstellen/benutzen (`.Grant(`, `SendActionAsync`, `PostActionAsync`, …) nur in `Actions/`.
  (5) Der `ActionService` übergibt dem Ausführer in `request.Sensitive` die Sicht des Guards; ein seither sensibles Feld → `ElementStale`
  ohne Tippen (sonst hätte `audit.logText` den Text protokolliert). Bekannte Grenze: Antwortet `DOM.resolveNode` erst nach seiner Frist,
  bleibt dieses eine Remote-Objekt bis zur nächsten Navigation (`Runtime.releaseObjectGroup` ist nicht freigegeben).
- **Tests:** `CdpMethodsContractTests` (Stufen, Katalog wortgleich, Parameter, Freigabe), `CdpActionTests` (Treiber/Ausführer gegen
  `FakeCdpBrowser` mit Aktions-Emulation: Fokus, `selectAll`, `insertText`, Maus-Routing in OOPIFs, `selectOption`, `HangOn`),
  `CdpActionDaemonTests` (In-Process-Daemon über `RoutedElementService` + `CdpInspectionDriver`: Read-only-Beweis, Origins, sensible
  Felder, Techs/Modi), `CliCdpActionDesktopTests` (privates Edge, `ActionDaemon.StartForTestBrowserAsync` mit Policy-Datei).

### 15.5 Umsetzung S21b (MSAA- und Java-Aktionen)
- **MSAA – Zustand** (`MsaaActionableDriver`, nur Getter, auch im Read-only-Daemon): `MsaaDriver.ReadActionFactsAsync` liest auf der
  Lane Rolle, Zustand, Rechteck, `get_accDefaultAction`, ob der Wert lesbar ist (nie bei `PROTECTED`) und das Top-Level-Fenster.
  `enabled` = nicht `UNAVAILABLE`, `visible` = Rechteck und weder `INVISIBLE` noch `OFFSCREEN`, `editable` = Rolle Text ohne
  `READONLY`, `sensitive` = `STATE_SYSTEM_PROTECTED`. Methoden: `msaa.doDefaultAction` (click/invoke, nur mit Default-Aktion),
  `msaa.putValue` (type; Anhängen nur mit lesbarem, ungeschütztem Wert), `msaa.select` (select: Container-Rollen Liste/Combo/Outline/
  Reiterliste/Tabelle per `itemText`/`itemNth`, Einträge mit `SELECTABLE`; focus mit `FOCUSABLE`). `SemanticMayBlock = false`
  (`accDoDefaultAction` kehrt laut Probe P2 zurück; ein später Rückkehrer ist ohnehin `dispatched`). Ohne Default-Aktion → `auto`
  klickt per Hardware, `semantic` → `noSemanticEquivalent`.
- **MSAA – Ausführung** (`MsaaActionExecutor` → `MsaaDriver.ActAsync` → `WorkerPool.InvokeActionAsync` → `MsaaActionWork`): Vorab eine
  `WM_NULL`-Probe des Fensters (hängt → `Timeout`, weg → `ElementStale`). Auf der STA-Lane des Prozesses (Invariante 3) wird das Ziel
  ohne Bindung neu aufgelöst, dann genau ein mutierender Aufruf aus `MsaaActionCalls` (`accDoDefaultAction`, `accSelect`,
  `put_accValue` über die rohen Vtbl-Slots) zwischen `DispatchGate.Begin/End`. Auswahl im Container: Kinder samt einfachen Kindern
  (ChildIds), eine Ebene tiefer in eine Kind-Liste (Combo-Dropdown); Flags `TAKESELECTION|TAKEFOCUS` bzw. `ADDSELECTION`.
  Verifikation: Zustand `SELECTED`/`FOCUSED` bzw. Wert neu lesen (nie bei geschützten Feldern). `E_NOTIMPL`/`DISP_E_MEMBERNOTFOUND` des
  Aufrufs → `NotActionable unsupported` (nichts geschehen, kein Retry).
- **Späte Rückkehr (1-s-Frist):** `ActionPhases.AwaitAsync` (aus `ActionWorkers` herausgelöst, gemeinsam für UIA-Action-Worker,
  MSAA-Lanes und Java) wertet die drei Phasen aus (Vorbereitung ≤ 5 s, Rückkehr ≤ 1 s, Verifikation ≤ 2 s). Kehrt ein MSAA-Aufruf zu
  spät zurück, gibt `WorkerDispatcher.AbandonWorkerOn(thread)` den Lane-Worker auf; ein frischer STA-Worker bedient die Lane weiter
  (Elemente über den Strukturpfad), der alte entsorgt seinen Kontext nach der Rückkehr auf dem eigenen Thread (Invariante 15). Mehr
  als `MaxAbandonedWorkers` hängende Worker → `Timeout`. `SPEC.md` §8.3.1 („Lane bleibt belegt“) ist entsprechend angepasst.
- **Java – Zustand** (`JavaActionableDriver`): `ReadActionFactsAsync` auf dem Aufruf-Thread (Rolle, englische Zustände, Rechteck, erster
  nicht leerer Aktionsname, Text-/Selection-Interface). `visible` = `showing` + Rechteck, `enabled`, `editable` = Text-Interface +
  `editable`, `sensitive` = `password-text`. D2: `java.doAction` ist `SemanticMayBlock` → `auto` mit erlaubter Hardware klickt per
  `SendInput`, Verdeckung ergibt `occluded` (Hit-Test über `JavaDriver.FromPointAsync`, Treffer = Ziel oder Nachfahre); ohne
  Hardware, mit `semantic` und bei `invoke` die Default-Aktion. `java.setText`, `java.select`, `java.requestFocus`.
- **Java – Ausführung** (`JavaActionExecutor` → `JavaDriver.ActAsync` → `JabBridge.InvokeAsync` → `JavaActionWork`): alles auf dem
  einen Aufruf-Thread über neue `IJabApi`-Methoden (`GetActions`, `IsChildSelected`, `GetText`, `DoAction`, `SetTextContents`,
  `RequestFocus`, `AddSelection`, `ClearSelection`; `NativeJabApi` lädt sie optional – fehlt ein Export, ist die Aktion `unsupported`).
  Default-Aktion = erster lokalisierter Name (`Klicken`); Text per `setTextContents` (Anhängen liest den Text, nie bei Passwortfeldern),
  Verifikation durch kurzes Pollen (Swing wendet Änderungen auf dem EDT an); Auswahl: Listen werden vorher geleert, `JComboBox` ersetzt
  mit „add“ (Probe P5: kurz `-1`), Einträge über ihren Container (Combo-Vorfahre bevorzugt). Alle Referenzen der Aktion sind transient
  und werden mit der Sitzung des Jobs auf dem Aufruf-Thread genau einmal freigegeben, auch nach Abbruch/Zeitüberschreitung
  (`FakeJab`-Buchführung in jedem Test). Blockiert `doAccessibleActions` (modaler `JOptionPane`), meldet der Ausführer nach 1 s
  `dispatched` + `TargetBusy`; der Wächter der Bridge (`CallBudget`) markiert sie als „busy“, weitere Java-Aufrufe scheitern sofort mit
  `Timeout`, Suchen melden das Fenster als übersprungen, bis der Aufruf zurückkehrt.
- **Befund MSAA (2026-12-04):** oleaccs Marshaling lässt `accDoDefaultAction` mit `S_OK` zurückkehren, bevor der Handler der App
  fertig ist: nach ~1 s, wenn die App weiter pumpt (eigene modale Schleife, wie WinForms-Dialoge in Probe P2), nach ~3 s, wenn ihr
  UI-Thread blockiert. Ein modaler Dialog liegt damit genau an der 1-s-Frist (Ergebnis mal `dispatched`, mal nicht, nie blockierend);
  zuverlässig `dispatched` ist nur der nicht pumpende Fall (TestApp-Button „Blockieren“), dessen Fenster bis zur Rückkehr hängt
  (nächste Aktion → `Timeout` über die `WM_NULL`-Probe).
- **Befunde (2026-12-04, JDK 23, Swing):** `JList`-Zellen melden die Rolle des Renderers (`label`) mit Zustand `selectable`, nicht
  `list-item` (Selektor `java::list[…] > java::label[…]`). Während eines offenen `JOptionPane` arbeiten UIA, CDP und MSAA normal weiter;
  nach dem Schließen ist die Bridge ohne Neustart wieder nutzbar. `requestFocus` kann das Java-Fenster nach vorn holen (dokumentierte
  Nebenwirkung; der Desktop-Test erlaubt das nur für das Zielfenster).
- **Komposition:** `DaemonHost` registriert `MsaaActionableDriver`/`JavaActionableDriver`; `WindowsActionExecutors` erzeugt
  `MsaaActionExecutor`/`JavaActionExecutor` (auch als `IActionTargetControl` des `HardwareExecutor`, tote Caption-Punkte vom UIA-Ausführer)
  nur mit `--allow-actions`. Vertragstests: mutierende MSAA-Aufrufe nur in `MsaaActionCalls`, erreichbar nur über `MsaaActionWork` →
  `MsaaActionExecutor`; mutierende JAB-Aufrufe nur in `JavaActionWork`/`JabSession`, der Ausführer nur im `WindowsActionExecutors`.
- **TestApps:** `Uix.TestApp.Msaa --actions [--action-log P] [--dialog-autoclose-ms N] [--delay-ms N]` (Fenster „Uix MSAA Actions“:
  „Ausführen“, „Ohne Aktion“ (`E_NOTIMPL`), „Dialog…“ (eigene modale Schleife), „Blockieren“ (UI-Thread schläft ohne zu pumpen), Kontrollkästchen „Option“, Textfelder „Name“, „Kennwort“
  (`PROTECTED`, Log nur Länge), „Nur lesen“, „Ohne Wert“, Mehrfachliste „Farben“ mit einfachen Kindern, „Aktivieren“/„Verzögert“);
  Swing-TestApp `--actions [--action-log P] [--dialog-autoclose-ms N] [--delay-ms N]` (stdin `log`; „Ausführen“, „Dialog…“
  (`JOptionPane` „Uix Java Dialog“, schließt sich selbst), `JCheckBox` „Option“, `JTextField` „Name“, `JPasswordField` „Kennwort“,
  `JComboBox` „Modus“, `JList` „Farben“, „Aktivieren“/„Verzögert“, „Verdeckt“ unter dem Label „Abdeckung“).
- **Review (S21b):** (1) Zustandslesen, Wertlesen und der Hit-Test von `receivesEvents` banden bei IA2-Elementen COM-Referenzen, die
  niemand freigab (die Handles stehen nicht in der Registry) – jetzt immer ungebunden (`bind: false`, `GetPathAsync(INode)`), Test
  `Action_state_reads_on_an_ia2_element_bind_no_references`. (2) `setTextContents` kopiert in einen Paketpuffer von 1024 Zeichen,
  `getAccessibleTextRange` liefert höchstens 10240 (`AccessBridgePackages.h`): längere Texte (auch nach dem Anhängen) haben keinen
  semantischen Weg bzw. werden vor dem Dispatch mit `unsupported` abgelehnt, Lesen über 10239 Zeichen ergibt `null`. (3) Ein Timeout
  **nach** der Rückkehr des Dispatches (Verifikation, abgebrochener Bridge-Job) gilt als „ausgeführt, nicht verifiziert“ statt
  `Timeout` (sonst lädt das zu einer zweiten Ausführung ein); ist die Arbeit vor `Begin` fertig/gescheitert, wird das Gate zuerst
  geschlossen. (4) Java-Listen ersetzen per `ReplaceSelection` (Leeren + Hinzufügen in einem nativen Schritt), damit ein abgebrochener
  Job die Auswahl nicht leer zurücklässt. (5) Wie bei CDP: Ist ein Feld beim Ausführen geschützt/Passwort, der Guard hat es aber als
  normal gesehen (`request.Sensitive` false) → `ElementStale`, nichts getippt – nachgezogen auch im UIA-Ausführer (dazu nie Anhängen an
  ein Passwortfeld, auch wenn ein Aufrufer den Planer umgeht); dabei behoben: `UiaActionExecutor` reichte `ElementStale`/`AccessDenied`
  aus dem Arbeitsschritt bisher als `ActionFailed driverError` weiter (S20), Test `UiaActionExecutorDesktopTests`.
  (6) Der 128-KB-Puffer von `getAccessibleActions` wird pro Thread wiederverwendet. Bekannte Grenze: Meldet ein MSAA-Aufruf nach
  dem Dispatch `E_INVALIDARG`, ergibt das wie bei UIA `ElementStale`.
- **Tests:** `MsaaActionStateTests`, Vertragstest in `MsaaVocabularyTests`, `WorkerPoolTests.A_late_action_return_…`, `JavaActionTests`
  (`FakeJab` mit Aktionen, Text, Auswahl, Fokus, `ActionGate` für Hänger, Verstoß bei jedem Lesen eines Passwortfelds),
  `MsaaActionDesktopTests` (In-Process: hängendes Fenster → `Timeout`, beendete App → `ElementStale`, späte Rückkehr → frischer
  Worker, alter endet nach der Rückkehr), `CliMsaaActionDesktopTests` (AK-MS2, AK-G1/G3, AK-W1, Modaldialog, „Blockieren“), `CliJavaActionDesktopTests` (AK-J3, D2, AK-G1/G3, AK-W1) auf
  privaten Pipes mit `--exit-with`; Java-Daemons mit Policy-Datei (`techs: ["java"]`, `modes: ["semantic"]` bzw. für den
  D2-Dry-Run zusätzlich `hardware`) und am eindeutigen Fenstertitel verankerten Selektoren. Neue `Category=Input`-Tests gibt es in S21b
  nicht (Hardware für MSAA/Java nur als `dryRun`).

### 15.6 Umsetzung S22 (CLI, Python, MCP)
- **.NET-Client:** `UixClient` hat `ActionClickAsync` … `ActionFocusAsync`. `UixRpcException` trägt `ErrorData` (rohes `error.data`
  als `JsonElement`) und `ActionError` (`ActionErrorData`, sobald `reason` vorhanden ist); dafür liest der Client-`JsonRpc`
  (`ClientRpc.GetErrorDetailsDataType`) Fehlerdaten als `JsonElement` statt als `CommonErrorData`.
- **CLI** (`Uix.Cli/Commands/ActionCommands.cs`): sechs Befehle mit gemeinsamen Optionen (`--timeout`, `--mode`, `--dry-run`,
  `--json`, `--pipe`) und den Aliassen aus `SPEC.md` §7.6.3. Verbindung immer mit `autoStart: false` (E2): ohne Daemon Exit 1 mit dem
  Startbefehl, gegen einen Read-only-Daemon Exit 4 (`ActionsDisabled`). `--text-stdin` liest UTF-8 ohne BOM-Zwang und entfernt genau
  einen abschließenden Zeilenumbruch; lokale Fehler (`CliInputException`) nennen nie den Text. Exit-Codes nach §8, `dryRun` mit
  `policy` → 4. `CliOutput.ErrorName` kennt die Phase-4-Codes über `ProtocolMethods.ErrorCodes`.
- **MCP** (`Uix.Mcp`): `McpHostOptions.ActionProcesses` (`null` = Phase 3). `uix mcp --allow-actions --allow-process …` prüft die
  Einträge selbst (`McpCommand.ActionProcesses`: ohne Prozess, Prozess ohne Flag, leere Einträge oder `* ? ! " < > |` → Exit 2 vor dem
  Start des Servers); der Autostart bleibt read-only. `UixToolset.Actions.cs` definiert die sechs Tools nach den 12 Phase-3-Tools;
  ihre Schemas sind die exportierten Params-Schemas ohne `processScope` (`McpToolSchemaTests`), Annotations destruktiv/nicht
  idempotent/open world, Beschreibungen nennen die Allowlist. `PrepareAction` weist ein vom Agenten gesetztes `processScope` ab, prüft
  „genau eins von elementId/selector“ und `timeoutMs` (0–60000, Default 5000) und setzt `processScope` = MCP-Allowlist. Ergebnis und
  Fehler als eine Zeile aus `ActionText` (Ziel, Prozess, Modus, Methode, Wartezeit, `verified`/`dispatched`, Warnungen bzw. Code,
  Grund, Treffer und Hinweis); die `instructions` ersetzen im Opt-in den Satz „It is read-only …“ und hängen einen Aktionsabschnitt an
  (< 4096 Zeichen, auch mit langer Allowlist). Ohne Flag beweisen die Byte-Snapshots `Snapshots/tools-list.phase3.json` und
  `instructions.phase3.json` (vor S22 aus dem echten `uix.exe mcp` aufgenommen) die Gleichheit zu Phase 3.
- **Python:** `_actions.ActionMethods` (zwischen `GeneratedMethods` und `Client`) mit `click`, `type_text`, `send_keys`, `invoke`,
  `select`, `focus`; `parse_target` (`^e:\d+$`, sonst Selektor, oder `NodeSummary`). `timeout` sind Sekunden, die der Daemon wartet;
  die Client-Frist ist `timeout` + 5 s (`type_text` zusätzlich 5 ms pro Zeichen). Der Generator gibt `ActionDenied`/`NotActionable`/
  `ActionFailed` das Mixin `ActionErrorDetails` (`reason`, `count`, `waited_ms`, `process`, `unmet`, `partial`, `matches`) und
  `TypeParams` ein eigenes `__repr__` (Text nur als Länge). `uix.pytest` hat das Fixture `uix_actions` (startet `uix daemon` mit
  `--pipe uix.pytest.<guid> --exit-with <pytest-PID> --allow-actions --allow-process …`, ohne `--uix-allow-hardware` mit
  `--no-hardware`, Audit in einem Temp-Ordner; überspringt sich ohne `--uix-allow-process`).
- **Tests:** `McpSnapshotTests` (Byte-Gleichheit), `McpActionTests` (In-Process gegen `ActionHarness` und echtes `uix.exe mcp` über
  stdio: AK-MC1 a–d, Secret in Ergebnis, Struktur, Verbose-Log, Audit und `daemon.log` nie enthalten), `McpToolSchemaTests`,
  `ActionRpcTests.The_dotnet_client_exposes_the_action_error_data`, `python/tests/test_actions.py` (über
  `PythonClientTests.Action_methods_against_the_action_pipeline`), AK-P3 `python/tests/pytest_actions` über
  `PythonActionDesktopTests` (WPF + MSAA, prüft auch, dass der Fixture-Daemon endet), `CliActionCommandDesktopTests` (Exit-Codes,
  `--dry-run`, `--json`, `--text-stdin`, Aliasse, kein Autostart, Read-only-Daemon) und `McpActionDesktopTests` (echter Daemon,
  Schnittmenge WPF erlaubt / MSAA abgewiesen). `ActionHarness` ist jetzt ohne `DaemonRpcTests` kompilierbar und wird in
  `Uix.Mcp.Tests` und `Uix.Python.Tests` mitbenutzt.
- **Review (S22):** (1) System.CommandLine ersetzte `@text` durch den Inhalt einer gleichnamigen Datei bzw. meldete „Response file not
  found '<text>'“ – `Program.cs` parst ohne `ResponseFileTokenReplacer`, und Parserfehler von `type`/`send-keys` werden ohne Tokens
  ausgegeben (Hinweis auf Anführungszeichen, `--` und `--text-stdin`); Regressionstest in `CliActionCommandDesktopTests`. (2) Das
  Fixture löst `--uix-actions-policy`/`--uix-exe` vor dem Start auf (der Daemon läuft im Ordner von `uix.exe`) und löscht seinen
  Temp-Ordner. (3) Python-`invoke`/`focus` nehmen `mode`. (4) Die `instructions` kürzen eine lange Allowlist („… and N more“), damit
  sie unter 4096 Zeichen bleiben. (5) Prozess-Prüfungen in den Desktop-Tests erkennen Daemons über Kommandozeile/Elternprozess
  (`tests/Shared/ProcessTable.cs`) statt über `uix status`/alle `uix.exe`. (6) Ziel-Erkennung nur mit ASCII-Ziffern und ohne
  abschließenden Zeilenumbruch (`^e:[0-9]+\z`, `re.fullmatch`). (7) `TypeParams.__repr__` wirft nie. (8) CLI: Zeitüberschreitung beim
  Verbinden → `ConnectionFailed`, Exit 1.

### 15.7 Umsetzung S23 (Inspector-Sandbox „Test action“)
- **Frontend** (`src/inspector-web/src/actions`): `ActionSandbox` baut die Params der sechs `action.*` aus dem Formular (gemeinsam:
  `elementId` **oder** `selector`, `timeoutMs`, `mode`, `dryRun`; kein `processScope` – die Policy des Daemons gilt), schickt sie mit
  eigenem `AbortController` und Client-Frist `timeoutMs` + 5 s (+ 5 ms je Textzeichen, wie Python) und nimmt eine Antwort nur, solange
  ihr Controller noch der aktuelle ist. `dryRunBlocked()`/`executeBlocked()` liefern den Grund als Text (Execute: read-only →
  Pick aktiv → läuft schon → Formular); `run(false)` prüft dasselbe, auch wenn die Ansicht umgangen wird. `cancel()` bricht ab
  (`$/cancelRequest`) und setzt sofort `cancelled`; `reset()` (bei jedem Connect) verwirft Lauf und Ergebnis. `update()` normalisiert
  (`invoke`/`focus` ohne `hardware`, `sensitive` ⇒ maskiert). `actionText.ts`: `describePolicy`, `describeResult`,
  `describeActionError` (liest `ActionErrorData` defensiv aus `error.data`) mit Hinweisen pro Grund/Code wie `Uix.Mcp/ActionText.cs`,
  aber für den Inspector formuliert; `redact` ersetzt den getippten Text (ab 3 Zeichen) in jeder angezeigten Zeichenkette eines
  `type`-Laufs.
- **Ansicht:** `ActionPanel.tsx` mit `<select>`s („Action“, „Action target“, „Action mode“, …) und den Knöpfen „Dry run“, „Execute“,
  „Cancel action“; Texte, die Desktop-Tests per UIA-Namen suchen, als ein Textknoten. Das Textfeld ist `type="password"`, bis „Show
  text“ gesetzt ist (nie bei „Sensitive“). Die Shell bleibt unverändert: `--pipe` (schließt `--no-autostart` ein) genügte für die
  E2E-Tests gegen private Daemons; die Shell loggt keine Nachrichteninhalte.
- **Entscheidungen:** (a) Zwei Knöpfe statt Checkbox „Dry run“ + „Run“ (mit dem User abgestimmt; ein versehentliches Ausführen ist so
  unwahrscheinlicher). (b) Nach einer Ausführung holt sich der Inspector **nicht** selbst nach vorn: Die Wirkung in der Ziel-App soll
  sichtbar bleiben (UIA-Pattern-Aufrufe aktivieren deren Fenster ohnehin, §15.3). (c) Ein Pick blockiert nur Execute, nicht Dry run;
  eine Aktion blockiert den Pick nicht (der Daemon weist Hardware-Aktionen während eines Picks selbst mit `PickerBusy` ab).
- **Tests:** `actionSandbox.test.ts` und `actionViews.test.tsx` (Vitest gegen `fakeDaemon`, der jetzt `action.*` mit
  `actionPolicy`, `executed` und Mehrdeutigkeit über `fakeSelectors` beantwortet); `InspectorDesktopTests.Test_action_*`
  (`InspectorActionDesktopTests.cs`): echte `Uix.Inspector.exe --pipe` gegen echte `uix daemon --pipe … --exit-with <Testhost>`
  (read-only bzw. `--allow-actions --allow-process Uix.TestApp.Wpf.exe --no-hardware`) und die WPF-TestApp mit Action-Log (AK-I1).
  Befund: Nach einer UIA-Aktion ist das Fenster der TestApp aktiv; Chromium übernimmt ein UIA-`SetValue` im Editor bzw. Textfeld erst,
  wenn das Inspector-Fenster wieder den Fokus hat (`window.Focus()` vor dem Edit).

## 16. Phase 5 (Tree-Events, OCR, KI-Vision, Recorder; ab S24)
### 16.1 Ergebnisse der Probes (P-E1/P-O1 vor S24/S25, 2026-12-04; P-R1 vor S27, 2026-12-05; Wegwerf-Code im Scratchpad, danach gelöscht)
**P-E1 – UIA-Events mit FlaUI 5** (eigene WPF- und WinForms-Zielfenster in einem zweiten Prozess, Client mit einer Lane-artigen
MTA-Thread-Queue und eigener `UIA3Automation`):
- **API:** FlaUI 5 hat alles Nötige: `AutomationElement.RegisterStructureChangedEvent/RegisterPropertyChangedEvent(TreeScope, …)`,
  Abmelden über `FrameworkAutomationElement.Unregister…Handler(handler)`, `AutomationBase.CoalesceEvents` und
  `ConnectionRecoveryBehavior` (beide Default `Disabled`; `CoalesceEvents` brachte im Sturm keinen messbaren Unterschied → bleibt aus).
- **Callbacks** kommen auf UIA-eigenen MTA-Threads (nicht auf dem Lane-Thread) → nur in einen Channel schreiben (D2 bestätigt).
- **WPF, `Element | Children` auf einer ListBox:** `ChildAdded`/`ChildRemoved` 2–17 ms nach der Änderung, Umbenennen eines Eintrags als
  `PropertyChanged(Name)`; Änderungen außerhalb des Scopes kommen nicht. Ein hinzugefügter Eintrag erzeugt zusätzlich ~7
  `Name`-Events (Realisierung der Peers) → Property-Events sind laut, der Diff filtert sie. Hinzufügen und Entfernen im selben
  Dispatcher-Durchlauf erzeugt **gar kein** Event (Virtualisierung, kein Peer).
- **`Subtree` am Fenster** liefert jedes `ChildAdded` doppelt und mehr Rauschen → `Element | Children` pro beobachtetem Knoten (D3
  bestätigt). Registrieren kostet 0,3–0,4 ms pro Knoten, Abmelden ~0,05 ms.
- **Sturm:** 10 Änderungen pro Dispatcher-Tick (Einfügen + Entfernen, ~2 s) ergaben ~370 Events/s (`ChildrenInvalidated` + `Name`)
  bzw. ~420/s mit `Subtree` → Schwelle für den Storm-Modus: **> 300 Events in einem gleitenden 1-s-Fenster pro Top-Level-Fenster**.
- **Hängende Ziel-App (UI-Thread 6 s blockiert):** Abmelden kehrte nach 1 ms zurück, **Registrieren blockierte 5,7 s** (bis die App
  wieder antwortete) → Registrieren nur auf der Lane mit Watchdog (D2 bestätigt).
- **Automation-Instanz freigegeben** (Lane geschlossen), während ein Handler registriert war: danach kommen **keine** Events mehr,
  ohne Fehler → Lanes mit Handlern sind `keepAlive` (bestätigt).
- **Befund mit Folge (Nachschärfung von D4, keine Grundsatzänderung):** Win32-Controls über UIAs MSAA-Proxy (WinForms-`ListBox`,
  Hinzufügen/Entfernen/Umbenennen) lösen **weder Struktur- noch `Name`-Events** aus (nur `BoundingRectangle` eines Labels). Beobachtete
  UIA-Knoten mit Framework `Win32` oder `WinForm` werden deshalb wie Fremdtreiber per Polling-Diff (1 Hz) verglichen; für andere
  Frameworks (WPF, XAML/DirectUI, Chromium, …) gelten die Events (`SPEC.md` §12.2).

**P-O1 – `Windows.Media.Ocr` über eigene WinRT-ABI-Interop ohne Windows-SDK-TFM** (`net10.0-windows`, CsWin32 mit
`allowMarshaling: false` für `RoInitialize`, `RoGetActivationFactory`, `WindowsCreateString`/`WindowsGetStringRawBuffer`/
`WindowsDeleteString`; Interfaces als `[GeneratedComInterface]` mit IInspectable-Basis, Ausgaben als `out nint`, Wrapper über
`StrategyBasedComWrappers` mit `UniqueInstance` und `FinalRelease`):
- **Option B funktioniert:** unpackaged, auf einem MTA-Thread (`RoInitialize(MULTITHREADED)`). Auf fünf Testbildern (20 pt, 9 pt bei
  96/144 dpi, grau auf hell, hell auf dunkel; 177 Zeilen/Wörter mit Rechtecken) ist die Ausgabe **byte-gleich** zur offiziellen
  Projektion (`net10.0-windows10.0.19041.0`).
- **IIDs und Vtable-Reihenfolge** stehen in `C:\Windows\System32\WinMetadata\*.winmd` (auf jeder Windows-Installation) und lassen sich mit
  `System.Reflection.Metadata` lesen → Quelle des Contract-Tests (IIDs, Slots, Default-Interfaces). Parametrisierte IIDs
  (`IVectorView<OcrLine/OcrWord/Language>`, `IAsyncOperation<OcrResult>`) = UUID v5 (SHA-1) über die Signatur
  `pinterface({iid};rc(Klasse;{default-iid}))` mit dem WinRT-Namensraum `11f47ad5-7b73-42c0-abae-878b1e16adee`; geprüft am bekannten
  `IVectorView<String>` (`2f13c006-a03a-5f69-b090-75a43e33423e`) und durch erfolgreiche QIs.
- **Kein eigener CCW nötig:** Pixel gehen über `Windows.Storage.Streams.Buffer` (`IBufferFactory.Create`) + `IBufferByteAccess` in
  `ISoftwareBitmapStatics.CreateCopyFromBuffer(…, Bgra8, …, BitmapAlphaMode.Ignore)`; `IAsyncOperation` wird über `IAsyncInfo.Status`
  gepollt (Spin, dann `Sleep(1)`), danach `GetResults` und `Close`; die `SoftwareBitmap` wird per `IClosable.Close` freigegeben.
- **Sprachen:** nur `de-DE`; `IsLanguageSupported(en-US)` = false, `TryCreateFromLanguage(en-US)` = null. Die de-DE-Engine liest
  englische UI-Wörter korrekt.
- **Genauigkeit** (30 UI-Wörter, Segoe UI 9 pt): 100 % Skalierung 27/30 (1×) bzw. 29/30 (2× bilinear hochskaliert); 150 % 29 → 30/30;
  grau auf hell 27 → 29; hell auf dunkel 28 → 27. Fehlerbilder: Wort-Trennungen (`Su mme`, `Lösc hen`) und Verwechslungen (`Fettig`)
  → `~=` auf `line` ist robuster als `=` auf `word`.
- **Laufzeit:** kleine Bereiche 25–50 ms (2× kostet +0–25 ms); synthetisches Full HD mit 980 Wörtern ~340 ms, 4K mit 4410 Wörtern
  ~1,6 s; echter Hauptbildschirm 2560×1440: Aufnahme 49 ms, Erkennung ~190 ms. `MaxImageDimension` = 10000.
- **Lecks:** 1000 Erkennungen (15,4 ms je Lauf): Handles konstant (338 → 338), privater Speicher 92 → 96 MB (GC-Rauschen) → keine Lecks.
- **Folgen für S25:** `drivers.ocr.upscale` Default `auto` = 2× für Hosts bis 1 Megapixel, sonst 1×; Generator-Profil bevorzugt
  `line` mit `~=` bzw. bei `word` `~=`; Fristen 5 s pro Lauf reichen (4K ~1,6 s).

**P-R1 – Recorder: Fokus-Latenz, Hooks und erhöhte Fenster, `ToUnicodeEx`, Koexistenz der Hooks** (2026-12-05, vor S27; eigene
P/Invokes und FlaUI 5 im Scratchpad, gegen das Aktionsfenster der WPF-TestApp; deutsches Layout `00000407`):
- **(a) Latenz:** Hit-Test am `PasswordBox` plus `IsPassword` (der Weg beim Klick): Median 1,9 ms, p95 4,6 ms, max 7,9 ms.
  UIA-`SetFocus` → `FocusChanged`-Callback: Median 3,2 ms, p95 8,2 ms, max 13,2 ms; `IsPassword` und `ProcessId` kommen über den Cache
  des Handlers korrekt mit (true/false), ein Live-Lesen kostet danach 0,5 ms. → Die Einstufung ist beim Klick praktisch sofort da (lange
  vor dem ersten Tastendruck eines Menschen); D14 trägt.
- **(b) Erhöhte Fenster:** Die Sitzung hat kein sichtbares Fenster höherer Integrität, der Probe lief mit Medium-IL (`0x2000`). Ein
  echter Test braucht eine UAC-Bestätigung bzw. physische Eingabe in ein erhöhtes Fenster und ist **nicht automatisierbar** (manuelle
  Prüfung S27). Nach dem bekannten UIPI-Verhalten werden Low-Level-Hooks eines Prozesses mit niedrigerer Integrität für Eingaben an
  ein erhöhtes Vordergrundfenster nicht aufgerufen. Der Recorder hängt davon nicht ab: Ziele mit höherer IL als der Daemon werden pro
  Ziel geprüft und ergeben nur redigierte Platzhalter (Text) bzw. Klicks ohne Wert; UIA-Hit-Tests dort enden mit `AccessDenied`. →
  D13–D15 unverändert.
- **(c) `ToUnicodeEx` und Tottasten:** Der Tottasten-Zustand ist **nicht** pro Thread: Ein `ToUnicodeEx` ohne Flag in einem anderen
  Thread verbrauchte das anstehende `^` des „Ziel“-Threads (`^`, dann `e` ergab dort `e` statt `ê`), ein solcher Zustand überdauerte im
  Probe sogar das Prozessende. Mit Flag `0x4` (Zustand nicht ändern) blieb er im Ziel unberührt (`ê`, `é`). Der übersetzende Thread
  speichert dabei selbst keine Tottaste (`´`, dann `e` → `-1`, `e`), sieht aber eine noch anstehende des Ziels (`e` → `ê`). → Der
  Fallback ruft `ToUnicodeEx` nur mit `0x4` auf und setzt Tottasten selbst zusammen (Kombinationszeichen + NFC); ein schon
  zusammengesetztes Ergebnis wird übernommen.
- **(d) Koexistenz mit `UserInputWatch`:** Zwei `WH_MOUSE_LL`-Hooks auf einem Thread sehen jedes Ereignis (der zuletzt installierte
  zuerst); ein injiziertes Ereignis trägt `LLMHF_INJECTED` und den `dwExtraInfo`-Marker; Aushängen des einen lässt den anderen
  unberührt; `SendInput` → Hook ≈ 2 ms. Eine relative 0-px-Bewegung erzeugt kein Hook-Ereignis (Windows verwirft sie), eine absolute
  auf die aktuelle Position schon (Cursor unverändert). → Recorder-Hooks und `UserInputWatch` stören sich nicht; der
  `dwExtraInfo`-Marker für den `Category=Input`-Test (D17) funktioniert.
- **Folgen für S27:** Klassifizierung beim Mouse-Down über den Hit-Test, beim Tippen ohne Klick über eine Fokus-Abfrage auf der Lane
  des Vordergrundprozesses (statt eines Event-Abos; P-R1 zeigt, dass beides im einstelligen ms-Bereich liegt); `ToUnicodeEx` nur mit
  `0x4` und eigener Tottasten-Komposition; Recorder-Hooks als eigene Klasse neben `PickerInputHooks`/`UserInputWatch`.

### 16.2 Umsetzung S24 (Tree-Events und „Live refresh“)
- **Protokoll:** `TreeWatchParams { add?, remove?, view? }` → `TreeWatchResult { watched, rejected? }` (`stale`/`limit`/`unsupported`),
  `tree.unwatch {}`, Notification `TreeChangedNotification { changes: TreeChange[], resync? }`; Grenzen in `ProtocolLimits`
  (200 pro Verbindung und Aufruf, 1000 pro Daemon, Event-Handler in höchstens 16 Top-Level-Fenstern im ganzen Daemon). `DaemonRpcTarget` prüft Format und
  Anzahl (`InvalidParams`), `ClientSession` ist der `IWatchClient`. Pro Verbindung ist höchstens eine Notification unterwegs (Ausgangspuffer `Outbox`, zusammengeführt; > 1000 Änderungen → `resync`; nach 2 s ohne Lesen wartet die Schleife auf das Schreiben statt weiter zu stapeln).
- **`TreeWatchService` (`Uix.Daemon/Events`, plattformneutral, `TimeProvider`):** Knoten pro elementId mit Sessions, Gruppe
  (Top-Level-Fenster) und optionaler `IWatchSubscription`. Callbacks setzen nur Signale (Channel); eine Schleife (50 ms Takt) zieht sie
  ab, zählt pro Gruppe (gleitendes 1-s-Fenster > 300 → Storm: Handler ab, 2 s Polling, `resync`, danach neu registrieren), wählt fällige
  Knoten (Events: 150 ms still/≤ 500 ms; sonst 1 Hz; nie während eines Picks) und erfasst höchstens 50 gleichzeitig
  (`CaptureWatchStateAsync`: Summary + Fingerprints der Kinder inkl. gestitchter Wurzeln, ohne die Kinder zu registrieren). Unterschiede
  ergeben `children`/`updated`/`removed`, gesammelt pro Verbindung (siehe Ausgangspuffer). `ElementStale` → `removed`, Knoten weg;
  Timeouts → nächster Versuch. Tote Subscriptions (Automation-Instanz der Lane freigegeben) werden neu registriert.
- **Hängende Apps:** Erfassung und Registrierung laufen auf der Lane der App (Watchdog); `tree.unwatch`/Verbindungsende melden best
  effort mit 2-s-Frist ab. Weil UIA Events seriell pro Client-Prozess zustellt, prüft der Service die Fenster mit Handlern einmal pro
  Sekunde (`IWatchSubscription.IsRespondingAsync`, UIA: `WM_NULL` 200 ms) und pollt bei einem Hänger alle event-basierten Knoten.
- **UIA-Treiber (`UiaDriver.Watch.cs`):** `WatchAsync` auf der Lane des Elements: Top-Level-Fenster über den Raw-Walker,
  `RegisterStructureChangedEvent(Element|Children)` + `RegisterPropertyChangedEvent(Name, BoundingRectangle, IsOffscreen, IsEnabled)`;
  keine Registrierung für den Desktop, UIA2 und Frameworks ohne Events (Win32/WinForms, P-E1). `UiaContext.HasWatchHandlers` macht die
  Lane `keepAlive`; `WatchRegistrations` zählt für Tests.
- **Registry:** `Pin`/`Unpin` (gezählt); die LRU-Verdrängung überspringt gepinnte Einträge.
- **Inspector (`src/tree/liveRefresh.ts`, React-frei):** beobachtet die sichtbar aufgeklappten Knoten (`TreeStore.expandedNodeIds`,
  ≤ 200), ein `tree.watch` zur Zeit mit Diff gegen das bekannte Set; Änderungen in Reihenfolge über `TreeStore.updateChildren`
  (Kinder in place, Knoten behalten Aufklapp-Zustand), `updateNode`, `removeNode`; Auswahl in Entferntem → nächster Vorfahr +
  `PropertyLoader.markRemoved` („removed: …“). Während eines Picks gepuffert („N waiting“), nach dem Pick angewandt. Schalter
  „Live refresh“ nur mit `treeWatch`; aus → `tree.unwatch`.
- **Review (S24):** behoben: (1) ein abgebrochener `tree.watch` gab wartende Reservierungen nicht frei (Limit-Leck) → `Abandon`;
  (2) `tree.unwatch` erfasste noch armierende Elemente nicht → Epoche pro Verbindung, der Inspector schickt beim Ausschalten immer
  `tree.unwatch`; (3) eine UIA-Registrierung, die erst nach dem Timeout des Aufrufers fertig wird (Ziel hing), blieb registriert →
  `WatchHandoff<T>` (genau eine Seite meldet ab); (4) ein nicht lesender Client ließ die Sendekette wachsen → Ausgangspuffer pro
  Verbindung; (5) Gruppen eines während eines Sturms geschlossenen Fensters blieben → Freigabe am Sturmende; (6) der Inspector fragte
  abgelehnte Ids bei jeder Baumänderung neu an → gemerkt, bis zugeklappt. Fall (3) ist am Desktop nicht zuverlässig erzwingbar (der
  späte Lane-Job wird meist vor dem Start abgebrochen); abgesichert per `WatchHandoffTests` (auch unter Wettlauf).
- **Tests:** `TreeWatchServiceTests` (26, manuelle Zeit), `TreeWatchRpcTests` (7), `TreeWatchDesktopTests` (5, echter UIA-Treiber,
  Live-TestApps, AK-E1…E3), Python `test_tree_watch_reports_changes_as_tree_changed`, Vitest `liveRefresh.test.ts` (11), `WatchHandoffTests` (4),
  `InspectorDesktopTests.Live_refresh_updates_the_tree_and_keeps_the_selection` (AK-E4).

### 16.3 Umsetzung S25 (OCR-Treiber `ocr::`)
- **Projekt `Uix.Driver.Ocr`** (net10.0-windows, nur Core + Platform.Windows, kein Windows-SDK-TFM, keine NuGet-Abhängigkeit):
  `Interop/` = schmale WinRT-ABI-Interop (`WinRtInterfaces.cs`: `IInspectable`-basierte `[GeneratedComInterface]`s für
  `OcrEngine`/`OcrResult`/`OcrLine`/`OcrWord`, `IVectorView<…>`, `IAsyncInfo`/`IAsyncOperation<OcrResult>`, `Language`, `Buffer` +
  `IBufferByteAccess`, `SoftwareBitmap`, `IClosable`; `WinRtObjects.cs`: `WinRtRef<T>` mit Zähler `WinRtDiagnostics`, `HSTRING`/
  `RoGetActivationFactory`/`RoInitialize` per CsWin32; `WinRtOcrEngine.cs`). Darüber das plattformneutrale `IOcrEngine`
  (`OcrImage` BGRA → `OcrEngineResult` mit Zeilen/Wörtern in Bildpixeln) und `IOcrEngineFactory` (`Probe`/`Create`).
- **Pipeline (`OcrRecognizer`):** Aufnahme des sichtbaren Host-Bereichs per `ScreenCapture` (`IOcrScreen`), Pixel-Hash (ohne
  Alpha), Cache pro Bereich (≤ 32 Einträge, Alter ≤ `cacheMs`, gleicher Hash; `cacheMs: 0` schaltet ihn ab), gleichzeitige Anfragen
  für denselben Bereich teilen sich einen Lauf; Hit-Tests starten ab halbem Alter eine Aufnahme im Hintergrund (Refresh-ahead wie CDP),
  Selektor-Suchen nicht. Vergrößerung `upscale` (auto = 2× bis 1 MP, eigener bilinearer Festkomma-Filter `OcrImaging.Upscale`),
  Kacheln > `MaxImageDimension` mit 256 px Überlappung, Kern-Zuordnung (jedes Wort gehört der Kachel, deren Kern seine Mitte
  enthält) und Zusammenführen auf derselben Zeile (`OcrTiling`). Rechtecke zurück in Bildschirmpixel mit floor/ceil.
- **Worker:** `OcrWorker` = ein Thread `Uix.Ocr` (MTA, `RoInitialize`), startet lazy beim ersten Lauf, höchstens ein Lauf, Frist 5 s
  (→ `TimeoutException`; ist der Worker noch belegt, scheitern neue Läufe sofort). Die Engine entsteht auf dem Worker. Die Status-Probe
  beim Daemon-Start (Sprache installiert?) läuft einmal auf einem kurzlebigen Thread `Uix.Ocr.Probe`, damit der Worker bis zum ersten
  expliziten Gebrauch gar nicht existiert (Invariante 14: ohne Sprache `unavailable` mit Grund, der Daemon startet trotzdem).
- **Treiber (`OcrDriver`, Tech `ocr`):** `CanAttachTo("uia")`; `AttachAsync` liefert genau eine `region` für den Host (UIA-Element
  mit Rechteck, nicht der Desktop), Host-Daten über `IOcrHostAccess` (Daemon: `UiaOcrHosts` – Fenster, Prozess, Rechteck auf der
  Lane). Kinder `line` → `word`; `FindAsync` liefert Zeilen und Wörter samt `Containers`. Sichtbarkeit: Wörter, deren Mittelpunkt außerhalb
  des Host-Bereichs liegt oder laut `TopLevelWindowAt` (`WindowFromPoint` → Root) nicht im Fenster des Hosts, fallen weg; die Zeile
  wird aus den verbliebenen Wörtern neu gebildet. Identität `{rolle}|{hwnd}|{x,y,w,h relativ zum Fenster, auf 4 px}|{FNV-Hash des
  Texts}`; `ResolveAsync` erkennt frisch und sucht gleichen Text mit Rechteck ± 3 px, sonst `ElementStale`. Generator-Profil:
  `TargetKeys [name]`, `FuzzyKeys [name]` (Operator `~=`), Anker auf `word` vor Zwischen-Segmenten (`SpatialBeforeIntermediate`).
- **Core-Erweiterungen:** `INode.AttachHost` (die `region` kennt ihren UIA-Host, `CrossTech` und der Router nutzen ihn für Pfade),
  `GeneratorProfile.FuzzyKeys/SpatialBeforeIntermediate/OperatorFor`, `ActionTargetState.FocusByClick/NoSemanticActions`;
  `ActionPlanner` plant für solche Ziele `click`/`focus` als Hardware-Klick und lehnt `type/select/invoke/sendKeys` mit
  `noSemanticEquivalent` ab, `mode: semantic` ebenso; ohne Hardware in der Policy `modeNotAllowed`.
- **Daemon:** `OcrInspectionDriver` (kein Claim, `CanClaimPrimary = false`, Properties `Role`, `Text`, `Line`, `BoundingRectangle`,
  `HostWindow`, `Language`; `pid`/`process` des Hosts; Watch pollt), `OcrActionableDriver` (Zustand aus frischer Erkennung, Zielprozess
  = Prozess des Top-Level-Fensters des Hosts, `ReceivesEvents` = Hit-Test im Host-Fenster) und `OcrActionTargetControl` in
  `WindowsActionExecutors`. `DaemonHostOptions.OcrOptions` (sonst `config.json` `drivers.ocr`, Warnungen ins Log). Keine neue
  Capability: `ocr` erscheint als Treiber in `driverStatus` (`ready` mit Sprache, `unavailable` mit Grund, `disabled`).
  `ActionPolicy.KnownTechs` += `ocr`, `ProtectedProcesses.Guarded` += `mstsc.exe`, `msrdc.exe`, `vmconnect.exe` (`SPEC.md` §11.5).
- **Inspector:** „Inspect with ocr“ für jeden UIA-Knoten unterhalb des Desktops mit Rechteck, wenn `ocr` bereit ist
  (`Workspace.inspectTechs`); Tooltip in `KNOWN_TECHS`.
- **TestApp:** WinForms `--ocr [--ocr-scale F] [--click-log PFAD] [--title T]` (`OcrForm`): Panel `OcrCanvas` zeichnet bekannte Wörter
  per GDI (keine UIA-Kinder), u. a. zweimal „Wert“ für Anker, `Geheimtext`/`Sichtbar` für die Verdeckung. stdin: `rects` (Tinten-
  Rechteck je Wort in Bildschirmpixeln), `cover on|off` (randloses Fenster „Uix OCR Cover“ über `Geheimtext`), `exit`; erste Zeile
  `ready`, Quittung `ok <befehl>`, Klick-Log `click <wort|-> x,y`. Helfer `tests/Shared/OcrTestApp.cs`.
- **Genauigkeit:** Bei 1× liegen Wort-Rechtecke der echten Engine bis ~7 px daneben; erst die 2×-Vergrößerung bringt sie auf ± 1–2 px
  (AK-O2 ≤ 3 px bei 100 % und 150 %). Die Engine liest bei einem Fenster als Host auch die Titelleiste mit.
- **Review (S25):** behoben: (1) Objekt-Argumente gingen als Identitäts-`IUnknown` an WinRT (`TryGetComInstance`) – das trifft nur,
  solange das erwartete Interface in der Implementierung zuerst steht; jetzt `WinRt.Argument(ref, iid)` per `QueryInterface`
  (`ISoftwareBitmap`, `IBuffer`, `ILanguage`). (2) Nach `Cancel` wurde die `SoftwareBitmap` geschlossen, während die Erkennung noch lief
  → bis 1 s auf das Ende warten, sonst nur die eigene Referenz freigeben. (3) `GetOrAdd`-Wettlauf konnte zwei Läufe starten und den
  Eintrag des Gewinners entfernen → ein Lauf pro Bereich + Hash unter `_gate`, nur der Lauf selbst entfernt ihn. (4) Unerwartete
  Probe-Fehler ließen den Status auf „nicht geprüft“ → jeder Fehler wird zum Grund. (5) Beim Beenden liefen eingereihte Jobs noch →
  `ObjectDisposedException`. (6) Der Host-Bereich enthielt den unsichtbaren Resize-Rand des Fensters (Pixel der Fenster dahinter) →
  `WindowProbe.VisibleWindowRect` (`DWMWA_EXTENDED_FRAME_BOUNDS`). Bewusst offen: Die Identität rundet auf 4 px, „veraltet“ erst ab
  > 3 px (`SPEC.md` §8.5.3) – ein Wort, das über eine 4-px-Grenze zittert, bekommt eine neue `elementId`, die alte bleibt auflösbar.
- **Tests:** `Uix.Driver.Ocr.Tests`: `WinRtInterfaceContractTests` (IIDs, Slots, Enum-Werte und Default-Interfaces gegen
  `WinMetadata`, UUID v5 inkl. `IVectorView<String>`), `WinRtOcrEngineTests` (echte Engine, Rechtecke, 200 Läufe ohne Leck, zu großes
  Bild), `OcrDriverTests` (Fake-Engine, die Wörter als eindeutige Farben im Bild findet – Kacheln/Vergrößerung laufen echt),
  `OcrPipelineTests` (Optionen, Bildfunktionen, Kacheln, Worker, Aktionsplanung), `OcrRoutingTests` (Router: AK-O3 ohne Erkennung,
  Pfad, Properties, Stale, Status), `OcrDesktopTests` (echter UIA + OCR gegen die Canvas: AK-O2 bei 1× und 1,5×, AK-O3 mit Picker,
  AK-O5); `ActionPolicyTests` (Tech `ocr`, `guarded`); `CliOcrDesktopTests` (`status`/`validate`/`at --tech ocr`/`generate`, AK-O4
  als Dry Run); `CliHardwareInputTests.AK_O4_an_ocr_word_is_clicked_by_hardware` (`Category=Input`); Vitest `multiTech.test.ts`.

### 16.4 Umsetzung S26 (LLM-Snapshot und Set-of-Mark)
- **Protokoll:** `page.snapshot` (`PageSnapshotParams` → `PageSnapshotResult { text, nodes: SnapshotNode[], total, truncated,
  durationMs, diagnostics }`) und `page.annotatedScreenshot` (`AnnotatedScreenshotParams` → `AnnotatedScreenshotResult` = Felder von
  `element.screenshot` plus `marks: ScreenshotMark[]`, `truncated`), Capability `snapshot`, Grenzen in `ProtocolLimits`
  (`maxNodes` 300/1–2000, `maxChars` 12000/1000–100000, `maxMarks` 50/1–200, Budget 5 s). Genau eins von `elementId`/`selector`; ein
  Selektor muss genau ein Element treffen, sonst `InvalidParams` „The selector matches N elements …“ (`SnapshotService.ResolveRootAsync`
  über `selector.validate` mit `maxResults` 2).
- **Interaktive Rollen (Invariante 2):** `DriverVocabulary` hat eine offene Menge `interactiveRoles` pro Treiber (UIA: button,
  splitbutton, hyperlink, menuitem, tabitem, listitem, treeitem, checkbox, radiobutton, combobox, edit, document, slider, spinner,
  dataitem, headeritem, list, tree, tab, datagrid, calendar; CDP: Tags a/button/input/select/textarea/option/summary/document plus
  ARIA-Rollen und `tabindex ≥ 0`; MSAA, Java eigene Listen; OCR `line`/`word`). Nur diese Knoten (und die Wurzel) bekommen eine ID.
- **Erfassung (ein Massenlesen pro Treiber):** UIA liest den Teilbaum in **einem** `CacheRequest` (`TreeScope.Subtree`, Control View;
  am Desktop nur `Children`, damit eine hängende App nicht alles blockiert) samt Zuständen aus den gecachten Rohwerten (`ToggleState`
  1 = checked, `ExpandCollapseState`, `IsEnabled`, `HasKeyboardFocus`, `IsPassword`, `Value.IsReadOnly`). Live nachgelesen werden nur
  der Wert editierbarer, interaktiver Nicht-Passwortfelder (`IsPassword` dabei noch einmal geprüft) und das Label unbenannter
  interaktiver Elemente. Offscreen-Elemente filtert UIA bewusst **nicht** im Cache: WPF meldet den Text einer weggescrollten Listenzeile
  als sichtbar, ein `IsOffscreen`-Filter hätte ihn unter die Liste gehoben; die Verdichtung entfernt sie. CDP nimmt den letzten
  `DOMSnapshot` (`ResolveAsync(fresh: false)`), Werte nur für nicht geheime, editierbare Felder (`IsSecretField`), Labels aus
  `label[for]` bzw. umschließendem `label`, der Text einer `textarea` nie als Name oder Label (er ist ihr Wert); Offscreen-Teilbäume ohne
  `includeOffscreen` gar nicht. MSAA, Java und OCR laufen über den Standardweg `IInspectionDriver.GetSubtreeAsync` =
  `InspectionSnapshots.WalkAsync` (`GetChildrenAsync` rekursiv, verschwundene Kinder übersprungen, Zeitüberschreitung → unvollständig)
  – er liest **nie** Werte; `InspectedNode.IsSensitive` (MSAA `STATE_SYSTEM_PROTECTED`, Java `password-text`, `SPEC.md` §11.6) ergibt
  den Zustand `password`. Obergrenzen 20000 Rohknoten (UIA/CDP) bzw. 5000 (Standardweg), dann `PartialResult`.
- **Router:** `RoutedElementService.CaptureSnapshotAsync` liest die Wurzel über ihren Treiber, hängt unter jedem Host-Element mit eigenem
  Fenster die gestitchten Fremdwurzeln an (`StitchedRootsAsync`, wie `tree.children`; Fehler eines Teils → `PartialResult` mit dem
  Fensterhandle, der Rest bleibt) und entfernt dabei die eigene Kopie des Host-Treibers (`DropHostCopy`: Host-Teilbäume, deren
  Rechteck ± 2 px im Rechteck des gestitchten Teils liegt – in Chromium UIAs `RootWebArea`; sonst stünde jedes Web-Element doppelt
  da, bekäme zwei Marken, und UIA, das nur `IsPassword` kennt, zeigte Werte, die CDP geheim hält, z. B. `one-time-code`).
  Fremdteile und OCR haben eine weiche Frist (`SnapshotOptions.ForeignBudget` = Restbudget − 1 s): danach fehlen sie mit
  `PartialResult`, statt den ganzen Snapshot zu einem `Timeout` zu machen; auch ein veraltetes OCR-Element ist nur `PartialResult`. Ein
  flaches Lesen (`SnapshotSubtree.Shallow`, UIA am Desktop) stitcht nichts. Mit `includeOcr` die OCR-Zeilen des Host-Bereichs (`SnapshotCompactor.MergeOcrLines`: nur Zeilen,
  die kein überlappendes Element benennt, nie über Passwortfeldern; ohne bereiten `ocr`-Treiber Warnung `TechUnavailable`). Beim Erfassen
  wird **nichts** registriert; `SnapshotCapture.Register` vergibt IDs erst für gezeigte Zeilen, Marken und Hinweiszeilen.
- **Verdichtung und Format (`Uix.Core/Snapshots`):** unbenannte, nicht interaktive Container sind transparent (Kinder rücken hoch);
  reiner Text, der den Namen des Elternteils oder eines Geschwisters wiederholt, fällt weg (Vergleich normalisiert, ohne
  Zugriffstasten-Marker `_`/`&`); mehr als 50 Kinder → die ersten 20 plus `… N more <häufigste Rolle> in e:X`. Zeile =
  Einrückung, Rolle (mit `tech:`-Präfix bei `tech ≠ uia`, auch unter einer `cdp`/`msaa`-Wurzel), `"Name"`, ID, `labeledby=`, `value=`,
  Zustände, Prozess nur beim Wechsel. Rollen/Techs sind Tokens (`SnapshotRenderer.Token`: Leer-, Steuer-, Format- und Trennzeichen,
  Anführungszeichen und Backslash → `_`, höchstens 40 Zeichen – CDP-Rollen sind Tag-Namen, also App-Inhalt). Namen/Werte auf 80
  Zeichen, escaped (`\"`, `\\`, `\n`, Steuer-, Format- (Bidi, Nullbreite) und Trennzeichen U+2028/2029 als `\uXXXX`), damit
  App-Inhalt keine Zeilen oder IDs vortäuschen kann. Eine ID steht nur in
  **einer** Zeile (UIAs MSAA-Proxy gibt einfachen Listeneinträgen die ID der Liste). `maxNodes` und `maxChars` werden vor der
  ID-Vergabe geprüft (`maxChars` mit der längsten möglichen ID und 120 Zeichen Reserve für `… truncated: N more nodes; call again with
  elementId=e:X for the subtree`; X = Elternteil des ersten fehlenden Knotens, auf Ebene 1 der Knoten selbst).
- **Set-of-Mark:** Kandidaten = interaktive Knoten außer der Wurzel, nicht offscreen, im Aufnahmebereich und am Mittelpunkt sichtbar:
  das Top-Level-Fenster am Punkt (`OwnersAt` → `GA_ROOT`) ist das des nächsten eigenen Fensters des Elements bzw. eines Vorfahren
  (`SnapshotTags.NativeWindowOf`, `RootWindowOf`) – so verdeckt auch ein Dialog derselben App; ohne bekanntes Fenster entscheidet der
  Prozess (PID von Vorfahren geerbt). Sortiert nach Fläche absteigend, dann oben → unten, links → rechts; die ersten `maxMarks`, eine
  Marke pro ID; `truncated` nur, wenn `maxMarks` kürzt. Beschriftung = Zahl aus `e:N`, Rolle/Tech der Legende als Token. Gezeichnet wird **nach** dem
  Verkleinern auf das BGRA-Bild (`SetOfMarkRenderer.Draw`: 2-px-Rahmen in 10 kontrastreichen Palettenfarben, Ziffern 5×7 aus
  `DigitFont`, Skalierung 2 ab 600 px langer Kante, weiße Ziffern mit dunkler Kontur, gierige kollisionsfreie Platzierung über 10
  Kandidatenpositionen), dann PNG. Keine GDI-Schrift, keine Abhängigkeit, pixelgenau testbar.
- **Clients:** CLI `uix snapshot <e:N|selector> [--max-nodes] [--max-chars] [--ocr] [--offscreen] [--json] [--pipe]` und
  `uix screenshot … --annotate [--max-marks] [--ocr]` (Legende auf stdout bzw. stderr, wenn das PNG auf stdout geht; `--json` nur mit
  `--out <datei>`; `--pipe` für private read-only Daemons in Tests). Python: generierte `page_snapshot`/`page_annotated_screenshot` plus `client.snapshot(target, …)` und
  `client.annotated_screenshot(target, …)` (`uix/_pages.py`), `AnnotatedScreenshotResult.png_bytes()/legend()` und
  `ScreenshotMark.legend_line()` (generierte Erweiterungen, gleicher Text wie `Uix.Client.ScreenshotLegend`; Paritätstests in C# und
  Python). MCP: `uix_page_snapshot` (150/500 Knoten, 8000 Zeichen; `structuredContent` ohne `text`, der schon der Text-Content ist) und
  `uix_annotated_screenshot` (1568/4096 px, 40/100 Marken; `ImageContent` plus Legende, `structuredContent` ohne `data`) als 13./14.
  Tool vor den Aktions-Tools; `instructions` nennen beide Tools und die `e:N`-Marken (2020 Zeichen).
- **Messwerte (Debug, 2026-12-05):** WPF-TestApp (≈ 1070 Rohknoten durch die 500-Zeilen-Liste) ≈ 560–800 ms, fast ganz der
  `CacheRequest` des WPF-Providers; WinForms ≈ 20 ms. **Nachmessung und Fix (Test-Härtung vor S31, 2026-12-09):** auf derselben Maschine
  1,2–1,7 s, davon ~1,2 s im einen `Subtree`-Request (Selektor 0 ms, Stitching ≤ 12 ms, Verdichtung + Rendern ≤ 8 ms); der WPF-Provider
  kostet ~0,4 ms pro Knoten für den Gang plus ~25 ms pro zusätzlicher Property über alle Knoten. Ursache im Treiber: Er las alle 1069
  Knoten mit 23 Properties, obwohl die Verdichtung Offscreen-Teilbäume ohnehin verwirft (von 500 Listenzeilen sind ~5 sichtbar).
  Ohne `includeOffscreen` läuft jetzt ein **gestufter Gang** (`UiaDriver.PrunedSnapshot`): Kinder eines Knotens mit nur `IsOffscreen`
  (`UiaContext.SnapshotChildrenProbe`), volle Snapshot-Properties (`SnapshotCache(Element)`) nur für Kinder, die nicht offscreen sind;
  Offscreen-Kinder fallen samt Teilbaum weg (genau die Regel der Verdichtung, deshalb auch kein Rückfall in das `IsOffscreen`-Filter-
  Problem oben), zwischen beiden Aufrufen verschwundene Kinder werden übersprungen. WPF-TestApp: 81 + 81 Aufrufe, 574 statt 1069 Knoten,
  ~330 ms statt ~1250 ms. Mit `includeOffscreen` und am Desktop bleibt es bei einem Aufruf. Absicherung: `UiaSnapshotDesktopTests`
  (verdichteter Text des gestuften Gangs = der des vollständigen Lesens; Offscreen-Zeilen werden nie gelesen) und der NFR-Test
  (`durationMs` des Daemons, erster Aufruf als Warm-up verworfen, Median der übrigen drei – misst weder Prozessstart noch Pipe-Aufbau). Annotierter Screenshot einer ≈ Full-HD-Fläche (WinForms + 500 px Rand) ≈ 85 ms;
  200 Marken auf Full HD zeichnen in wenigen ms.
- **Review (Sub-Agent gegen CLAUDE.md/SPEC-PHASE5):** behoben mit Regressionstests – fälschbare Legende über Rolle/Tech
  (`ScreenshotLegendTests`, Python `test_types`, `AnnotatedMarkTests`), doppelte Marken-IDs, Verdeckung durch Fenster derselben App,
  `truncated` (`AnnotatedMarkTests`), Chromium-Dublette und weitere Geheimnisse (`SnapshotRoutingTests`, AK-V4 mit `one-time-code`-Feld
  und -`textarea`), MSAA/Java-Passwortfelder (`SnapshotRoutingTests`), Frist für Fremdteile, Desktop ohne Stitching, OCR-`ElementStale`
  (`SnapshotRoutingTests`), Token-Länge und Format-Zeichen (`SnapshotTests`), ID-Vergabe vor dem Budget (`SnapshotTests`),
  `--json` mit `--out -` (`CliSnapshotDesktopTests`). Offen: registrierte UIA-Snapshot-Elemente sind gecachte Elemente eines
  `Subtree`-Requests (halten evtl. ihren Cache-Teilbaum im LRU der Registry); bei Speicherdruck mit `TreeScope.Element` neu cachen.
- **Tests:** `SnapshotTests` (Core), `SetOfMarkRendererTests`, `SnapshotRpcTests`, `SnapshotRoutingTests`, `AnnotatedMarkTests`, `McpSnapshotTests` (Präfix
  Phase 3 + Phase-5-Snapshots), `McpServerTests`, `ScreenshotLegendTests`, Python `test_fake_daemon`/`test_types`, Desktop
  `CliSnapshotDesktopTests` (AK-V1, AK-V2, NFR), `CliSnapshotMultiTechDesktopTests` (AK-V4: CDP mit `snapshot.html`, MSAA, Java, OCR),
  `McpDesktopTests`.

### 16.5 Umsetzung S27 (Aktions-Recorder mit Code-Export)
- **Protokoll:** `recorder.start { preferTech? }`, `recorder.pause`, `recorder.resume`, `recorder.stop` (→ `{ steps }`, wartet ≤ 5 s
  auf offene Selektoren), `code.export { steps, language: python|csharp|cli, timeoutMs? }` (zustandslos, auch für bearbeitete
  Schritte), Notifications `recorder.step`/`recorder.stepUpdated`/`recorder.state` nur an die startende Verbindung, Capability
  `recorder`; DTOs in `Uix.Protocol/Dtos/RecorderDtos.cs`, C#-Events `UixClient.RecorderStep/RecorderStepUpdated/RecorderStateChanged`.
  Andere Verbindungen: `PickerBusy` beim Start, `InvalidParams` bei pause/resume/stop. Nie über MCP (Invariante 21).
- **Ausschluss (D13):** `Recorder/InputExclusion` hält Picker, Aufnahme und **ausgeführte** Aktionen gegenseitig aus (`PickerBusy`
  mit Grund; eine Aktion während einer Aufnahme steht im Audit mit `recorderActive`); `dryRun` ist nie betroffen. Die bestehende
  Phase-4-Beziehung Picker ↔ Hardware-Aktion bleibt.
- **Hooks (`Uix.Platform.Windows/Input/RecorderInputHooks`):** eigene Klasse neben `PickerInputFilter`, Maus- und Tastatur-Hook auf dem
  Win32-UI-Thread; Callbacks filtern nur (`Accept`: `LLMHF_INJECTED`/`LLKHF_INJECTED` → verworfen) und schreiben in Channels,
  `CallNextHookEx` immer, nichts wird geschluckt. Pause = Hooks aus. Testmodus `acceptTestMarker` lässt injizierte Eingaben mit
  `dwExtraInfo` = `TestMarker` durch – nur der In-Process-Test-Daemon schaltet ihn ein (`RecorderTestMarkerSourceTests` prüft, dass
  kein Produktcode es tut); `InputInjector.Inject(batch, extraInfo)` ist intern. Overlay `● REC` bzw. `❚❚ REC paused` über
  `HighlightOverlay` (Badge, `WS_DISABLED`, `WDA_EXCLUDEFROMCAPTURE`), `IRecorderPlatform` = Hooks + Badge + `Translate`
  (`KeyTranslator`: `ToUnicodeEx(…, 0x4)` mit Layout des Vordergrund-Threads, Tottasten per eigenem `DeadKeyComposer`).
- **Ablauf (`RecorderService`, `RecorderService.Input.cs`, `RecorderSession`):** eine Ereignisschleife pro Aufnahme, ein sequenzieller
  Notification-Kanal (Reihenfolge Schritt → Update). Hover-Verfolgung (16 ms, Latest-wins); beim Mouse-Down der Hover-Treffer, wenn
  ≤ 150 ms alt und ≤ 4 px entfernt, sonst Hit-Test über den Router (`preferTech`). Danach sofort Vorfahrenkette sichern und Einstufung
  anstoßen; Selektor über die Generator-Queue (3 s, CDP-`data-testid`-Alternative bevorzugt, wenn eindeutig), sonst aus der Kette
  (`RecorderTargets.FromChain`, `unverified`). Doppelklick nach Doppelklickzeit/-abstand (`InputMetrics`), Rechtsklick, Modifikatoren;
  Mitteltaste, Rad, Drag nicht (Drag → Warnung `DragNotRecorded`). Klicks auf `blocked`-Prozesse (Uix, Inspector samt WebView2-Kind)
  werden verworfen. Pause schließt das offene Feld ab und wartet, bis seine Notification zugestellt ist (`DeliveredAsync`); Stop hängt
  zuerst die Hooks aus und lässt dann die Schleifen ≤ 3 s leerlaufen (`DrainBudget`), außer der Besitzer ist weg.
- **Text (D14):** Tastenanschläge in ein Feld werden nur gezählt. Beim Verlassen des Felds (Klick woanders, Tab mit Fokuswechsel,
  Pause, Stop) liest der Recorder den Wert über die Aktionstreiber (`IActionableDriver`-Lesepfad, `FakeActionDriver.ReadValueAsync` in
  Tests) und erzeugt `type { text, replace: true }`. Felder ohne `Value` nutzen die Übersetzung erst nach der Einstufung „nicht
  sensibel“ (`incomplete` bei Cursorbewegung, Entf, Zwischenablage oder offener Tottaste). Benannte Tasten/Chords werden `sendKeys`
  (gleichartige zusammengefasst, z. B. `Down*3`), Tab nur ohne Fokuswechsel, Leertaste auf Buttons zählt nicht als Text; Win-Chords
  werden nie aufgezeichnet. Nach einem Feld gehen Enter/Pfeile an dieses Feld (`LastClickTarget`).
- **Datenschutz (Invariante 19, D14):** `RecorderTargets.ClassifyAsync` nutzt dieselben Regeln wie `ActionGuard` (sensible Felder,
  `blocked`/`guarded`, Ziel-IL > Daemon-IL), aber keine Allowlist – die Aufnahme läuft auf einem read-only-Daemon. Nicht rechtzeitig
  (1 s) einstufbar = redigiert. Redigierte Schritte tragen nie Text (`redactedReason`); `RecordedStep.ToString` und alle Logs nennen
  nur Längen. Der Daemon schreibt keine Aufnahme.
- **Codegen (`Uix.Core/Codegen`, D16):** `CodeExporter` für Python (`uix.connect(autostart=False)`, `client.click/type_text/…`),
  C# (`UixClientOptions.FromEnvironment()` + ergonomische Überladungen `ClickAsync(target, …)`, `TypeTextAsync`, `SendKeysAsync`,
  `InvokeAsync`, `SelectAsync`, `FocusAsync` in `UixClient.Recorder.cs`; Selektoren als Raw-Strings, wo möglich) und PowerShell
  (`Invoke-Uix` um `UIX_EXE`/`uix`, Texte immer per `--text-stdin`, `'` und typografische einfache Anführungszeichen verdoppelt).
  `CodeLiterals` escaped Steuer-, Format- (Bidi, Nullbreite) und Trennzeichen in jeder Sprache (kein „Trojan Source“); Kommentare
  aus App-Inhalt werden entschärft. Redigierte Schritte lesen `UIX_SECRET_n` aus der Umgebung (fehlt sie → Abbruch mit Meldung).
  Jeder Export beginnt mit dem nötigen `uix daemon --allow-actions --allow-process …` (Prozesse aus den Zielen). `CodeExportMapper`
  bildet DTOs auf `CodeStep` ab (Core ohne Protokoll).
- **Inspector:** `src/recorder/recorderStore.ts` (React-frei; Status, bearbeitete Felder bleiben bei `stepUpdated`, gelöschte Schritte
  kommen nicht zurück, Export pro Änderung gebündelt mit Generationszähler, Validate/Highlight über `selector.validate`, „Editor“ über
  `SelectorEditor.setText` + Validate) und `src/ui/RecorderPanel.tsx`; Pick, Anker-Pick und „Execute“ sind während der Aufnahme
  gesperrt (`ActionSandbox.isRecording`). Chromium fasst die Texte eines `<li>` im UIA-Namen des Listeneintrags zusammen (ein
  `aria-label` am `<li>` versteckt sie ganz) – Desktop-Tests suchen Prüfergebnisse per Teilstring.
- **Review (Sub-Agent gegen Invarianten 1–23 und SPEC-PHASE5, alle Befunde mit Regressionstest behoben):** (1) Tasten wurden nicht
  gegen ihr tatsächliches Ziel geprüft – jetzt: Tasten, deren Vordergrundfenster einem `blocked`-Prozess gehört (Inspector), werden
  ganz ignoriert; ein anderes Vordergrundfenster als das der letzten Eingabe (`InputWindow`, beim Klick `RootWindowAt`), Alt+Tab/
  Win-Chords und Klicks auf `blocked`-Prozesse beenden Feld und Klick-Kontext; Pause/Resume vergessen ihn; nach einem Feld, das eine
  benannte Taste beendet hat, entscheidet der Fokus (`ClickTargetConfirmed` = false, `StillFocused` mit Rechteck-Enthaltensein für
  Fremdinhalt), direkt nach einem Klick weiterhin der Klick (`RecorderServiceContextTests`). (2) Verbindungsende während
  `recorder.start` ließ Hooks und Badge stehen – Start hält `Transitions`. (3) Leere Feldwerte: nach Backspace/Entf kein alter Text,
  sonst Sample mit Tastenzahl (`incomplete`, wenn danach getippt wurde). (4) Leertaste auf per Tastatur fokussiertem Button wartet die
  Einstufung ab. (5) Notifications werden unter dem Schritte-Lock eingereiht. (6) Unsichtbare Zeichen außerhalb der BMP
  (Tag-Zeichen, Private Use) werden pro Codepunkt escaped. (7) Export-Kopf nur mit exportierten Zielen, `guarded` mit `!`, Namen mit
  Leerzeichen gequotet. (8) Fehlstart schließt die Queues; der Ausschluss endet erst nach dem letzten Feldwert (`ReleaseExclusion`
  einmal pro Aufnahme). (9) `RecordedStep.ToString()`/`__repr__` zeigen nur die Textlänge. (10) Inspector-Export beim Tippen in
  Schrittfeldern 150 ms entprellt. (11) Fokusabfrage auf der Lane des Prozesses, dem das Fokusfenster gehört
  (`ForegroundControl.FocusProcessId`, `GetGUIThreadInfo`).
- **Tests:** `RecorderServiceTests` (42 inkl. `RecorderServiceContextTests`, Fake-Hooks), `RecorderRpcTests` (AK-R2 über die rohe Pipe, AK-R3), `RecorderKeysTests`,
  `RecorderTestMarkerSourceTests`, `CodegenTests` (Snapshots, feindliche Strings, Python-`compile`), `RecorderInputTests`/
  `RecorderBadgeDesktopTests` (Plattform), `RecorderDesktopTests` (AK-R1: echter UIA-Treiber gegen die WPF-Aktions-TestApp, alle
  Selektoren eindeutig, Passwort redigiert), `RecorderHookInputTests` (AK-R1 mit echten Hooks und markierter Eingabe, `Category=Input`; live grün am 2026-12-05),
  `RecorderExportDesktopTests` (AK-R4: Python, C# per temporärem Projekt, PowerShell gegen einen privaten Aktions-Daemon mit
  `--no-hardware --allow-sensitive-input`; gleiches Action-Log, Textwert = feindlicher String), Python `test_fake_daemon`, Vitest
  `recorderStore.test.ts`/`recorderViews.test.tsx`, `InspectorDesktopTests.Recorder_records_steps_live_and_exports_code` (AK-R5).

## 17. Phase 6 (Browser-Extension `web::`, SAP `sap::`; ab S28)
### 17.1 Ergebnisse der Probes (P-W1…P-W5 vor S28, P-S1 vor S30; Wegwerf-Code im Scratchpad, danach gelöscht)
Durchgeführt am 2026-12-05 mit privaten Temp-Profilen (`--user-data-dir`, `--remote-debugging-port=0`), einer Wegwerf-MV3-Extension
(fester `key`) und einer Probe-Seite mit offenem/geschlossenem Shadow-DOM, same-origin-iFrame, cross-site-OOPIF (`localhost` vs.
`127.0.0.1`) und einem iFrame **im** Shadow-DOM. Keine Kernentscheidung kippt; zwei Mechanismen werden angepasst (Frame-Verknüpfung,
Tab-Zuordnung), AK-W4 präzisiert.
- **P-W1 Extension-Laden:** `--load-extension` + `--disable-extensions-except` lädt die Extension in **Playwright-Chromium 149 und 153**
  und in **Edge 139** (auch ohne `--disable-features=DisableLoadExtensionCommandLineSwitch`); **Chrome 158 lädt sie nicht** (wie
  erwartet). Die ID aus dem `key` ist fest. `chrome.dom.openOrClosedShadowRoot` liefert offene und geschlossene Shadow-Roots;
  `scripting.executeScript({ allFrames: true })` erreicht Hauptframe, same-origin-Frame, OOPIF und den iFrame im Shadow-DOM, jeweils
  mit `frameId` und `documentId` (gleich wie `webNavigation.getAllFrames`). **`chrome.runtime.getFrameId` gibt es in Chromium/Edge
  nicht** (nur Firefox). Ersatz, geprüft in Chromium 153 und Edge 139: Der Eltern-Frame lauscht auf `message`, der Kind-Frame schickt
  `parent.postMessage({ nonce, frameId })`, das Eltern-Content-Script ordnet das `iframe` über `contentWindow === event.source` zu (auch
  cross-site und im Shadow-DOM; die Hauptwelt sieht die Variablen der isolierten Welt nicht). Playwright-Chromium 153 ignoriert die
  Start-URL auf der Kommandozeile (bleibt `about:blank`); Test-Harnesse navigieren per CDP (`Page.navigate`).
- **P-W2 Native Messaging** (ein Eintrag `uix.test.<16 hex>` unter `HKCU\Software\Chromium\NativeMessagingHosts`, im `finally`
  gelöscht, ebenso der leere Elternschlüssel, den `reg add` angelegt hatte): Chromium **und Edge 139** finden Hosts unter
  `HKCU\Software\Chromium\NativeMessagingHosts`. Der Browser startet den Host über **`cmd.exe`** (Kette `host ← cmd.exe ← Browser`),
  Argumente `chrome-extension://<id>/ --parent-window=0` (aus dem Service Worker immer 0). Die Umgebung des Browsers wird vererbt
  (`UIX_PIPE` kam an). Extension → Host: 2 MB und 20 MB in einer Nachricht problemlos (1,7 s bzw. 3,6 s). Host → Extension:
  1 048 535 Byte gehen, ab ~1 048 640 Byte trennt der Browser den Port („Error when communicating with the native messaging host“).
  Port zu → Host sieht stdin-EOF nach ≤ 1 ms.
- **P-W3 Lebensdauer:** Mit offenem Native-Port blieb der Service Worker **6 min ohne jede Aktivität** am Leben (kein EOF, Port offen).
  Ein erzwungener Stopp (`Target.closeTarget`) beendet den Host sofort; der Service Worker startet **nur durch ein Ereignis** neu:
  `tabs.onCreated`/`tabs.onUpdated` (Navigation, mit registriertem Listener) nach ~60 ms, `chrome.alarms` mit der kleinsten Periode
  0,5 min nach ≤ 30 s; Navigation ohne Listener weckt ihn nicht. → Listener für Tab-/Navigations-Ereignisse plus Alarm 0,5 min;
  AK-W4: Reconnect ≤ 5 s nach dem nächsten Tab-Ereignis, ohne Ereignis ≤ 35 s.
- **P-W4 Koordinaten:** Content-Script-Rechtecke (CSS, relativ zum Frame-Viewport) + Frame-Versatz (Rechteck + Rahmen + Padding des
  `iframe`) · `devicePixelRatio` + Ursprung des UIA-Dokuments gegen UIA-Rechtecke: Abweichung **≤ 1,5 px** bei Skalierung 1.0/100 %,
  1.5/125 % und 1.25/90 %, auch gescrollt, im geschlossenen Shadow-DOM und im OOPIF (inkl. Shadow-DOM darin). Das UIA-Dokument
  (`aid=RootWebArea`) trägt `Name` = Titel und `Value` = URL. `chrome.tabs.Tab.width/height` und `chrome.windows` (`left/top/width/
  height`) sind DIP: Fenster 1000×800 DIP = 1500×1200 physisch bei Faktor 1.5, Tab 986×650 DIP = Render-Widget. → Tab-Zuordnung wie
  CDP über Render-Widgets (`PageWindowMapper`): Skalierung pro Chromium-Fenster aus physischer zu DIP-Breite, Viewport =
  `Tab.width/height · Skalierung`; kein UIA-Aufruf im Web-Treiber nötig.
- **P-W5 Aktionen** (Content-Script, isolierte Welt, Browser nicht im Vordergrund): `document.execCommand('insertText')` nach Fokus und
  Auswahl funktioniert in `input` und `contenteditable` und erzeugt ein `input`-Event mit **`isTrusted: true`** und `inputType`
  `insertText` – auch ohne Fensterfokus (`document.hasFocus()` false). Ein React-artiger Wert-Tracker auf der Instanz (Hauptwelt)
  bemerkt die Änderung bei `insertText`, beim nativen Setter **und** beim einfachen `el.value = …` aus der isolierten Welt (die
  Instanz-Property der Hauptwelt ist dort unsichtbar). Synthetische Pointer-/Maus-Events sind `isTrusted: false` ohne User-Aktivierung,
  lösen aber Default-Aktionen aus (Label-Klick schaltet die Checkbox mit einem `change` `isTrusted: true`, Link-Klick navigiert zum
  Anker, Klick im geschlossenen Shadow-DOM kommt an); `focus()` feuert ohne Fensterfokus kein `focus`-Event. `select`: `selected` +
  `input`/`change` (synthetisch). → Plan E6 bestätigt (`insertText` zuerst, Fallback nativer Setter, Warnung `SyntheticEvents`).
- **P-S1 SAP-COM-Modell** (2026-12-08, ohne SAP GUI; Wegwerf-Exe im Scratchpad: Server-Modus mit `[GeneratedComClass]`-Objekt, das
  `IDispatch` selbst implementiert (`GetIDsOfNames`/`Invoke` per Namenstabelle), auf einem STA mit Message-Loop und eigenem Fenster, im
  ROT unter einem Test-Namen registriert, **ohne Registry**; Client mit drei STA-Lanes und rohen Vtbl-Aufrufen, ROT per
  `GetRunningObjectTable` → `EnumRunning` → `IMoniker::GetDisplayName` → `GetObject` → `QueryInterface(IDispatch)`): Die Strategie
  hält, nichts kippt.
  - **ROT ohne Registry:** prozessübergreifend sichtbar (gleicher Benutzer, gleiche IL); Anzeigename einer File-Moniker = Name, einer
    Item-Moniker = `!Name` → der Treiber vergleicht ohne führendes `!`, ohne Groß-/Kleinschreibung. Der Standard-Proxy für
    `IDispatch` (oleaut32) marshalt auch die CCW eines `[GeneratedComClass]`-Objekts. **Ein schwach registrierter Eintrag
    (`Register` ohne `ROTFLAGS_REGISTRATIONKEEPSALIVE`) verschwindet, sobald der letzte Client seinen Proxy freigibt** (danach ist die
    ROT leer) → die Test-COM-App registriert mit `KEEPSALIVE`; SAP GUI selbst ist Sache des manuellen Prüfplans.
  - **Rohes `IDispatch`:** `GetIDsOfNames` + `Invoke` (`DISPATCH_PROPERTYGET`, Ergebnis `VT_BSTR`/`VT_I4`/`VT_BOOL`/`VT_DISPATCH`),
    `DISPATCH_PROPERTYPUT` mit benanntem Argument `DISPID_PROPERTYPUT` (-3), Methoden mit `VT_I4`-Argumenten (umgekehrte Reihenfolge in
    `rgvarg`). Unbekannter Name → `DISP_E_UNKNOWNNAME` (0x80020006). Kosten prozessübergreifend: ~0,14 ms pro Paar
    `GetIDsOfNames`+`Invoke`, ~0,07 ms pro `Invoke` mit gecachter DISPID → DISPID-Cache lohnt sich (halbiert die Roundtrips).
  - **Hänger:** Blockiert das Server-STA (Methode, die 3 s schläft), antwortet sein Fenster nicht auf `WM_NULL`
    (`SendMessageTimeout` `SMTO_ABORTIFHUNG`, 250 ms → „not responding“ nach ~260 ms). **Auch das ROT-`GetObject`/`QueryInterface`
    blockiert** (das Entpacken des Proxys ruft in den Server-Apartment) → die Suche nach dem Eintrag läuft auf der Lane unter dem
    Watchdog, vorher `WM_NULL` auf ein Fenster des Prozesses. Ein Aufruf hinter dem Hänger kehrt erst zurück, wenn der Server wieder
    frei ist (kein COM-Timeout ohne `IMessageFilter`); der Watchdog gibt den Worker auf (1 s), andere STA-Lanes antworten sofort.
  - **Freigabe und Ende:** `Release` auf dem besitzenden STA kehrt sofort zurück, auch für den Proxy eines beendeten Servers. Nach dem
    Server-Ende liefert jeder Aufruf `RPC_S_SERVER_UNAVAILABLE` (0x800706BA) → `ElementStale`; der ROT-Eintrag ist weg.
  - **Folgen für S30:** `WorkerPool<SapContext>` mit STA-Lanes wie MSAA; ROT-Suche pro Lane (Proxys gehören dem STA, das sie
    entpackt hat), gefiltert auf die Fenster-PID der Lane; DISPID-Cache pro `(Type, Member)`; Fehlerabbildung wie
    `MsaaErrors` plus `DISP_E_*`.

### 17.2 Umsetzung S28 (Browser-Extension lesend, Treiber `web::`)
- **Projekte:** `Uix.Protocol/Bridge` (`BridgeDtos`, `BridgeInfo`: `bridgeVersion` 1, Methoden, Fehlercodes -32100…-32105, Pipe-Name
  `<clientPipe>.web`, feste IDs `ProductionExtensionId`/`TestExtensionId`, `BrowserImages`); `SchemaExport` schreibt
  `protocol/schema/bridge.schema.json` und `src/browser-extension/src/generated/bridge.ts` (`BridgeTypeScriptGenerator`), `--check`
  prüft beide. `Uix.NativeHost` (nur `Protocol` + `Platform.Windows`-Prozessinfo): `NativeMessaging` (4-Byte-LE-Framing, Grenzen),
  `NativeHostRelay` (Host-Hello zuerst, kompakte NDJSON-Zeilen, `MaxDepth` 256, Stücke `chunk { id, seq, last, data }` ≤ 32 MB,
  Daemon-Nachrichten > 1 MiB → Bridge-Fehler `TooLarge` an den Daemon, Discovery alle 2 s, nach Reconnect `host.hello` + gespeichertes
  `ext.hello` erneut), `HostLog` (nur Methoden, Größen, Codes); Alias `uix native-host`. `uix ext install/uninstall/status` in
  `Uix.Cli/Extension/ExtInstaller.cs` gegen ein übergebenes Registry-Wurzelhandle; die versteckten Optionen `--registry-hive DATEI`
  (privater Hive per `RegLoadAppKey`, `Uix.Platform.Windows/AppHive.cs`) und `--root ORDNER` gibt es nur für Tests.
  `Uix.Driver.Web` hängt an `Core`, `Protocol`, `Platform.Windows` und `Driver.Cdp` (Geometrie `CdpGeometry`, Render-Widgets,
  `PageWindowMapper.BoundsScore`; Vokabular und Generator-Profil von `cdp`).
- **Bridge im Treiber, nicht im Daemon:** `WebBridgeServer` (in `Uix.Driver.Web/WebBridge.cs`) lauscht auf `<pipe>.web`
  (`CurrentUserOnly`), prüft den Client (Image in `WebOptions.HostImages`, `host.hello.origin` = `chrome-extension://[a-p]{32}/`,
  `browserPid` > 0 und – `RequireBrowserAncestor`, im Daemon immer an – Vorfahr des Clients mit Chromium-Image) und baut daraus
  `JsonRpcBridgeChannel` + `WebSession`. `ext.hello` wird in beliebiger Reihenfolge zu `host.hello` angenommen (StreamJsonRpc stellt
  die beiden Notifications parallel zu). Der Kanal besitzt die Pipe und schließt sie beim Dispose (`UixWire.CreateHandler` lässt
  Streams offen) – sonst merkt ein Host den Neustart des Daemons nicht (Regressionstest `Stopping_the_driver_closes_the_pipe…`).
  Verbindungsende → `WebSession.DisposeAsync`, Elemente der Sitzung `ElementStale`. Sitzungsschlüssel `browserPid-profileId`; eine neue
  Verbindung mit gleichem Schlüssel ersetzt die alte. Der Daemon startet die Bridge nach `server.Listening` (`DaemonHost`, Log-Zeile mit
  Pipe), `drivers.web.enabled` aus `config.json` (`WebOptions.Load`; unbekannte Schlüssel → Warnung im Log); `ActionsEnabled` ist in
  S28 immer `false` (`daemon.hello { actions: false }`).
- **Treiber:** `WebSession` cacht `tabs.list` 500 ms (invalidiert durch `tabs.changed`) und DOM-Aufnahmen pro Tab (300 ms, frisch
  100 ms, gemeinsame Aufnahme, Refresh-ahead für Hit-Tests). `WebSnapshotBuilder` baut aus `dom.snapshot` die Frames, hängt verknüpfte
  Frames unter ihr `iframe` (Frame-Versatz = Content-Box, verkettet; Clip = Viewport ∩ Dokument ∩ clippende Elemente), lässt `head`,
  `script`, `style`, `template` in `control`/`content` weg und meldet unverknüpfte Frames als übersprungen. `WebPlacement` ordnet Tabs
  über `PageWindowMapper` mit synthetischen Metriken Render-Widgets zu (Skalierung = physische / DIP-Fensterbreite). Physische
  Rechtecke über `CdpGeometry.ToPhysical`. Hit-Test: Render-Widget unter dem Punkt → `ToCss` → `dom.hitTest` → nächstes Control.
  Properties ohne Werte (nur `IsSensitive`, Frame/Dokument/Index, Tab, Browser, Extension-Version, `attr.*`). Fehler: Sitzung zu →
  `ElementStale`; Bridge-`Timeout` → `TimeoutException` (nur dieser Tab); andere Bridge-Fehler → stale.
- **Router:** `WebInspectionDriver` (Daemon) = `supplement` + Stitching, `CanClaimPrimary` false; `s_stitchOrder = java, cdp, web`
  und `s_stitchedUnless { web → cdp }`: hat `cdp` ein Fenster gestitcht, bleibt `web` nur in `alternateTechs` (Unit-Test
  `Web_is_only_stitched_where_cdp_stitched_nothing…`). Die Generator-Alternative versucht `cdp`, dann `web`.
- **Abweichungen von SPEC-PHASE6 (vom User bestätigt und in `SPEC.md` §8.6.3.3/§6.7.4 nachgezogen, 2026-12-08):** (1) SPEC-PHASE6 §12 (jetzt `SPEC.md` §6.7.4) nannte `web` in `ActionPolicy.techs` für S28; umgesetzt ist
  es noch nicht (`ActionPolicy.KnownTechs` ohne `web`, Ziele im `web`-Inhalt → `techNotAllowed`), weil es ohne die Pflicht für
  `allowedOrigins` und ohne `act.*` (beides S29a) nur eine Lücke im Default wäre. (2) Tabs ohne Site-Freigabe bzw. nicht skriptbare
  Seiten erscheinen als Einstiegswurzel ohne Kinder; den Grund nennt der Hinweis `PartialResult` („no site access granted …“), nicht
  `NoForeignContent` (§5.3), weil der Core-Matcher `NoForeignContent` nur ohne Einstiegswurzel meldet.
- **Bekannt:** Die Test-Schalter des Hosts (`UIX_NATIVE_HOST_TRUSTED_SERVER`, `UIX_NATIVE_HOST_BROWSER_PID`) wirken auch im
  ausgelieferten Host; wer die Umgebung des Browsers setzen kann, ist ohnehin derselbe Benutzer (Bedrohungsmodell §8.1). Das Popup zeigt
  nach dem Ende des Daemons weiter „verbunden“, bis der Port neu aufgebaut wird (der Host hält den Port offen und meldet den Verlust
  nicht); behoben in S29b (`host.daemonClosed`, §17.4).
- **Review-Fixes:** Hängende Tabs schlagen nach einer abgelaufenen Anfrage sofort fehl (`WebPageHungException`), eine Probe alle
  500 ms beendet den Zustand; Suchen über mehrere Tabs laufen parallel. Die Extension injiziert und fragt pro Frame mit Frist (500 ms,
  Snapshot 1,2 s), adressiert jede Nachricht an die `documentId` des Frames und häuft keine Aufrufe an einen hängenden Renderer an
  (Hauptframe → Bridge-Fehler `Timeout`). Bridge-Fehler außer `TabGone` → `AccessDenied` bzw. übersprungener Teil mit Grund statt
  stilles „veraltet“. Accept-Schleife ohne Absturz/Log-Flut, Versionsprüfung `bridgeVersion`, Relay ohne HTML-Escaping (Grenze auf
  den gesendeten Text), `uix ext status --pipe`, `--root` nur mit `--registry-hive`, `uninstall` löscht nur den eigenen Schlüssel,
  Opt-in-Test `RegistryOptInTests` (`UIX_TEST_REGISTRY=1`, Name `uix.test.<guid>`; einmal ausgeführt am 2026-12-08 nach S29b, grün,
  HKCU danach unverändert – siehe Übergabe nach S29b).
- **Extension** (`src/browser-extension`, Vite + TS, `npm run build:all` → `artifacts/browser-extension/prod|test`, von
  `Uix.NativeHost.csproj` mitgebaut, `-p:SkipBrowserExtension=true` überspringt): Service Worker `background/` (`rpc.ts` feste
  Befehlsliste, Parameterprüfung vor dem Handler, Stücke surrogat-sicher; `connection.ts` Backoff 0,5 … 30 s, Reset nach langer
  Verbindung, Alarm 0,5 min, Tab-/Navigations-Listener; `commands.ts` `tabs.list`, `dom.snapshot` (Injektion per
  `executeScript({ files: ['content.js'], allFrames: true })`, Frame-Handshake, Eltern vor Kindern, Knotenbudget), `dom.hitTest`
  (Abstieg durch Frames); `nativeTransport.ts` bzw. im Test-Build `testTransport.ts` (WebSocket zur Loopback-Test-Bridge, Port aus
  `test-bridge.json`)); Content-Script `content/` (`dom.ts` Baum mit offenem/geschlossenem Shadow-DOM, `accname.ts` Näherung,
  `sensitive.ts`; liest keine Werte); Popup (Verbindung, Freigabe „diese Site“/„alle Sites“). `scripts/manifest.mjs` erzeugt beide
  Manifeste (ID aus `key`).
- **Tests:** `Uix.Protocol.Tests/BridgeContractTests` (DTO-Regeln, Methodenlisten, Client-Pipe kennt keine Bridge-Methode);
  `Uix.NativeHost.Tests` (Framing inkl. Fuzzing, Relay mit Fake-Browser und Fake-Daemon, Prozess-Tests mit falschem Origin → Exit 2,
  stdout nur Frames, `uix ext` im App-Hive idempotent); Vitest der Extension (RPC, Verbindung mit Fake-Timern, Befehle mit Fake-API,
  Quelltext-/Manifest-Vertrag) und `ExtensionBundleContractTests` über die gebauten Bundles (AK-W5); `Uix.Driver.Web.Tests` mit
  `FakeBridge`/`FakeBrowser` (Treiber, Router, Caches, Hänger, Stale) und echter Pipe (`WebBridgeServerTests`); Desktop-E2E
  (`Desktop/`): `ExtensionFixture` installiert den Host per `uix ext install --registry-hive … --root …` in einen Temp-Ordner, startet
  Playwright-Chromium (Temp-Profil, `--load-extension` mit einer Kopie des Test-Builds) und eine `TestBridge` (Loopback-WebSocket ↔
  echter `Uix.NativeHost.exe` mit Umgebung `UIX_PIPE`, `UIX_NATIVE_HOST_TRUSTED_SERVER`, `UIX_NATIVE_HOST_BROWSER_PID`,
  `UIX_NATIVE_HOST_LOG`), einen In-Process-`WebDriver` mit `RequireBrowserAncestor = false` (der Host hängt in Tests nicht unter dem
  Browser) und einen In-Process-Daemon mit dem Produktions-Router. Abgedeckt: AK-W1 (Generator eindeutig für alle `id`/`data-testid`),
  AK-W2 (≤ 2 px gegen UIA und CDP bei 1.0, Skalierung 1.5 und Zoom 125 %, `devicePixelRatio` geprüft), AK-W3 (CDP-Korpus mit `web::`,
  Namen ≥ 95 %, gemessen 23/23 gleich), AK-W4 (Navigation → stale, hängender Tab → `Timeout` nur dort, Service-Worker-Stopp → Reconnect ≈ 0,2 s nach
  Navigation, Daemon-Neustart → Host verbindet neu, Browser-Ende → `unavailable` + stale).
- **Offen/bekannt:** Der strikte Hit-Test über den Daemon (`element.fromPoint { tech: "web" }`) überspringt sich, wenn ein fremdes
  Fenster das Test-Chromium verdeckt (wie bei CDP); den Hit-Test der Extension selbst prüft ein eigener Test ohne Sichtbarkeit.
  Ohne Playwright-Chromium überspringen sich die E2E-Klassen. Echte Profile, Popup-Freigaben, Edge-Sidebar/Split Screen nur manuell
  (`docs/manual-tests.md` S28-xx).

### 17.3 Umsetzung S29a (Aktionen über `web::`, strenger `ActionGuard`)
- **Bridge:** `BridgeTarget { tabId, frameId, documentId, index, topDocumentId, frameUrl, topUrl }` adressiert ein Element und trägt die
  Erwartung des Daemons. Neu `dom.state` (lesend: `found/enabled/editable/focusable/focused/sensitive`, nie Werte) und `act.click`
  (Taste, Klickzahl, Modifier, Versatz in CSS-Pixeln), `act.type` (Text, `replace`, `sensitive`), `act.select` (`additive`; die Option
  löst der Daemon auf wie bei CDP), `act.focus`, `act.scroll` → `ActResult { outcome, verified?, fallback, scrolled }`
  (`ActOutcome` `done/gone/notVisible/occluded/notEnabled/notEditable/notFound/unsupported/sensitive`). `BridgeMethods.DaemonRequests`
  (lesend) und `ActionRequests` sind getrennt (Contract-Test: Vereinigung = `Requests`, keine DTO-Eigenschaft mit „value“/„text“ in
  `DomStateResult`/`ActResult`). Neue Fehler -32106 `NotDelivered` (nicht gesendet) und -32107 `DocumentChanged`.
- **Extension:** `rpc.ts` lehnt jedes `act.*` vor der Parameterprüfung mit `Refused` ab, solange `daemon.hello.actions !== true`.
  `background/actions.ts`: `approvedFrames` prüft vor jedem `act.*` per `webNavigation.getAllFrames`, dass Frame- und Top-Dokument
  noch dieselbe `documentId` und URL haben (sonst `DocumentChanged`), und dass die Site-Freigabe für beide URLs besteht
  (`NoSiteAccess`); das rein lesende `dom.state` prüft nur die `documentId` des Frames (`framesOf`). Hängender Frame oder „Receiving end
  does not exist“ → `NotDelivered` (nichts lief); ein Kanal, der sich nach der Zustellung schließt (z. B. Klick navigiert), und keine
  Bestätigung binnen 10 s → `Timeout` („may have been carried out“); eine unlesbare Antwort → `Refused` (Daemon: „teilweise“; beim Gate
  bedeutet `Refused` „nichts lief“, das erreicht den Ausführer aber nie, weil ein read-only-Daemon kein `act.*` schickt). Antworten
  werden auf bekannte Felder reduziert. Content-Script `content/actions.ts`: Zustand, `scrollIntoView` (`block: center`,
  sofort), Treffer-Prüfung per `elementFromPoint` mit Abstieg in Shadow-Roots (`composedContains`), Klick als Pointer-/Maus-Sequenz
  (`clickSequence`, `composed: true`, `pointerdown` abgebrochen → keine Maus-Events, Fokus auf den fokussierbaren Vorfahren, `detail`
  1 dann 2 und `dblclick` bei Doppelklick), `type` mit TOCTOU-Prüfung (`isSensitive` jetzt, aber nicht erlaubt → `sensitive`, nichts getippt), Fokus, Auswahl
  bzw. Caret ans Ende, `execCommand('insertText'/'delete')` (eslint-Ausnahme mit Begründung) und Fallback über den nativen Setter
  (`Reflect.set` am Prototyp) + `input`/`change`; `select` = TS-Gegenstück zu `CdpActionFunctions.SelectOption`. Nur
  `content/fieldValue.ts` liest Werte, und dort nur `readText`, das zuerst `isSensitive` prüft (Quelltext-Vertrag: kein `.value`/
  `textContent`-Lesen außerhalb, keine String-Rückgaben; der Caret geht per `setSelectionRange(MAX, MAX)` ohne Lesen ans Ende,
  Anhängen per Setter an ein sensibles Feld → `unsupported`); der Vertrag verbietet
  zusätzlich `location.assign/replace/reload`, `.submit()`, `requestSubmit`, `window.open`, `history.*`.
- **Frame-Handshake gehärtet:** Statt der Frame-ID aus dem Kind-Frame (fälschbar) schickt das Eltern-Content-Script pro `iframe` einen
  128-Bit-Einmal-Token (`crypto.getRandomValues`) per `postMessage` an `contentWindow`; der Kind-Frame nimmt ihn nur an, wenn
  `event.source === window.parent` (`tokenFromParent`), und meldet ihn per `runtime.sendMessage` an den Service Worker. Dort stempelt
  der Browser `sender.tab.id/frameId/documentId` (`FrameTokenInbox`); `resolve` bindet einen Token nur bei genau einer Meldung, wenn der
  Melder ein Kind des ausstellenden Frames laut `webNavigation` ist, seine `documentId` stimmt und er genau einen Token gemeldet hat;
  danach schickt `bind` die bestätigten Paare an die Eltern. Tokens gelten einmal, höchstens 4 offene Handshakes pro Frame, höchstens
  1024 gemeldete Tokens gleichzeitig (`MaxTokens`, Flut → Frames bleiben unverknüpft), Warten 300 ms (`LinkWaitMs`). Grenze laut §5.3:
  Eine Seite mit eigenen same-origin-Frames kann einen Token zwischen ihnen weiterreichen und so die Geometrie ihrer eigenen Frames
  vertauschen; fremde Frames nie, Aktionen bleiben an Frame-ID und URLs des Browsers gebunden. Vitest prüft gefälschte Melder (fremder Tab, Nicht-Kind, falsches Dokument, doppelte Meldung).
- **Policy/Guard:** `ActionPolicy.KnownTechs` enthält `web`; `TechsExplicit` merkt, ob `techs` gesetzt war. Explizit `web` ohne
  `allowedOrigins` → Startfehler (Exit 2); Default „alle Techs“ startet, schreibt eine Warnzeile (`StartWarnings`, im Daemon-Log nach
  „actions ENABLED“) und der Guard verweigert `web` ohne Origins mit `originNotAllowed` samt Hinweis. Für `web` und `cdp` prüft der Guard
  Seiten- **und** Dokument-URL (Frame/OOPIF). `DaemonHost.WebActionsEnabled(policy)` = freigeschaltet ∧ `web` erlaubt ∧ Origins ≠ ∅.
- **Daemon/Treiber:** `WebActionableDriver` (Methoden `web.click/insertText/selectOption/focus`; Zustand aus Aufnahme + `dom.state`,
  `IsSensitive` = Aufnahme ∨ `dom.state`; `PageUrl` = Top-Level-URL, `DocumentUrl` = Frame-URL; `receivesEvents` über `dom.hitTest`
  zweimal; `sendKeys` ohne semantische Methode; `ReadValueAsync` nur `Unsupported`/`Secret`). `WebActionExecutor`: nur semantisch, eigene
  Aufnahme (`maxAge` 0) mit erneuter `allowedOrigins`-Prüfung (sonst stale), sensibles Feld ohne Freigabe → stale, Versatz physisch →
  CSS (÷ DPR · Skalierung), Frist 1 s (beim Tippen + Textlänge/20 ms) → `dispatched` + `TargetBusy`; `NotDelivered`/hängender Tab →
  `TimeoutException` (nicht gesendet), `DocumentChanged`/`TabGone`/`gone`/`sensitive` → `ElementStale`, `NoSiteAccess` → `AccessDenied`,
  `Refused` → Fehler „teilweise“; jedes Ergebnis trägt `SyntheticEvents`, `verified: false` zusätzlich `VerifyMismatch`; kein Retry.
  Hardware (`sendKeys`, `mode: hardware`) läuft über den gemeinsamen `HardwareExecutor` (`WindowsActionExecutors.Control("web")` für
  Scrollen/Fokus).
- **Unvollständige Fenster:** Ein Tab ohne Freigabe oder ein nicht verknüpfter Frame im Zielfenster macht die Eindeutigkeit unbeweisbar
  (`PartialResult` → `IncompleteResolutionException`, Invariante 18): Aktionen warten dann bis zur Frist und enden mit `Timeout`
  (Test `Unreadable_parts_of_the_window_block_actions…`).
- **Tests:** `WebActionTests` (Sitzung wirft ohne Freigabe, Zustand/URLs, Abbildung aller `ActOutcome`s und Bridge-Fehler, Hänger,
  Origins im Ausführer, Versatz), `WebActionDaemonTests` über eine echte Daemon-Pipe gegen `FakeWebActionPage` (read-only-Daemon schickt
  auch bei `dryRun` kein `act.*` und meldet `actions: false`; Policy ohne `web`/ohne Origins; alle Aktionen; `sendKeys`; verdeckt/
  deaktiviert/schreibgeschützt; Passwort/OTP; TOCTOU in der Seite und bei der URL; Frame-Origin; `TargetBusy`; Volltextsuche nach dem
  getippten Text in Antworten, Audit und Log), `ActionPolicyTests`, `BridgeContractTests`, Vitest (Gate, Handshake, `dom.state`/`act.*`,
  `clickSequence`), Quelltext-Vertrag. Desktop: `WebActionChromiumDesktopTests`/`WebActionEdgeDesktopTests` (je 7 bzw. 8 Tests gegen
  `actions.html`: click/Doppelklick mit Modifier, invoke, focus, type ersetzen/anhängen/contenteditable, select einfach/mehrfach/
  deaktivierte Option, offenes und geschlossenes Shadow-DOM, same-origin-Frame, OOPIF, Passwort/OTP gesperrt, Auto-Wait auf den
  verzögerten Button, verdeckt/deaktiviert/schreibgeschützt, `sendKeys` semantisch, Scrollen). In-Process-Daemon mit echter
  `WindowsActionPlatform`, Allowlist = voller Pfad des Test-Browsers, `techs: ["web"]`, ohne Hardware, `allowedOrigins` = die beiden
  Origins des `WebTestServer`. `EdgeLaunch.DevTools = false` startet ohne Debug-Port (Browser-Prozess über die Kommandozeile),
  `TestBridge` wartet mit dem Host-Start, bis die Browser-PID bekannt ist.
- **Review (S29a):** behoben mit Regressionstests: Anhängen an ein erlaubtes sensibles Feld las Länge/Wert (Vertrag), `NotDelivered`
  nach Zustellung (Vitest), `ActTypeParams.ToString()` ohne Text (`BridgeContractTests`), Token-Flut (Vitest), `detail` beim
  Doppelklick (E2E), lange Seiten-URLs (bis 256 Ki Zeichen, Vitest), `input` bei `select` ohne `composed` wie CDP.
- **Bekannt/offen:** Die TOCTOU-Verzweigung im Content-Script (`outcome: 'sensitive'`) ist nur per Quelltext und über die Fake-Bridge
  geprüft: Ein Feld, das genau zwischen der frischen Aufnahme des Ausführers und `act.type` sensibel wird, lässt sich in der E2E nicht
  deterministisch erzeugen (kein jsdom für DOM-Unit-Tests). Hardware-`sendKeys`/-Klick über `web::` (AK-W6 `Category=Input`) ist angebunden und per Unit-Test geplant, aber
  ohne E2E (kein `UIX_TEST_INPUT` in diesem Slice). Synthetische Events haben keine User-Aktivierung (Popups, Zwischenablage, Datei-
  Dialog scheitern) – dafür `mode: hardware`. Playwright-Chromium benennt `--app=`-Fenster nach der URL (`localhost_/actions.html`) und
  lädt sie nicht; Edge nimmt den Seitentitel.

### 17.4 Umsetzung S29b (`web::` in Snapshot, Set-of-Mark, Recorder, Inspector, CLI, Python, MCP)
- **Snapshot:** `WebDriver.GetSnapshotAsync` (`WebDriver.Snapshot.cs`, über `WebInspectionDriver.GetSubtreeAsync`) baut den Teilbaum aus
  **einer** Aufnahme der Extension nach den Regeln des CDP-Snapshots: Interaktivität über das gemeinsame
  `CdpVocabulary.IsInteractiveElement` (aus `CdpDriver.Snapshot` herausgezogen), Namen wie CDP plus Text der Nachfahren (≤ 120 Zeichen,
  im selben Dokument), Zustände (disabled, checked, selected, expanded, read-only, `password` für sensible Felder), Labels aus
  `label[for]` pro Dokument bzw. umschließendem `label`. **Nie ein Wert** – die Extension schickt keinen; ein Textarea wird nie über
  seinen Text benannt. Ein Tab ohne Freigabe liefert die Einstiegswurzel mit `Incomplete` (→ `PartialResult`), ein Hintergrund-Tab
  ohne Render-Widget ohne Aufnahme (ein Bridge-Roundtrip gespart). Der Router stitcht `web` wie `cdp` (`DropHostCopy` entfernt UIAs
  RootWebArea-Kopie), Marken und `e:N` funktionieren unverändert. Schatten-Wurzeln haben kein eigenes Rechteck: sie übernehmen für
  den Snapshot den Offscreen-Zustand ihres Hosts – derselbe Fehler steckte im CDP-Snapshot (Shadow-Inhalt fehlte ganz) und ist dort
  mit behoben (`snapshot.html` hat jetzt offenen und geschlossenen Shadow-Inhalt).
- **Bridge (intern, `bridgeVersion` bleibt 1):** `BridgeNode.checked`/`selected` (vom Content-Script über `:checked` ermittelt, der
  Quelltext-Vertrag verbietet weiter das Lesen von `.checked` außerhalb `fieldValue.ts`); Notification `host.daemonClosed` (nur der
  Native Host sendet sie, wenn die Daemon-Pipe endet). **Leck behoben:** Das Content-Script schickte seit S28 den eigenen Text eines
  `textarea` und die `nodeValue`s seiner Textknoten (= Vorgabewert, z. B. ein Einmalcode) – beides entfällt.
- **Popup:** Der Host hält den Port zur Extension offen und meldete den Verlust des Daemons nicht; jetzt `host.daemonClosed` →
  `RpcState.daemonHello` wird verworfen (Popup „wartet auf Daemon“, `act.*` wieder gesperrt bis zum nächsten Hello); das Popup fragt
  jede Sekunde nach. Antworten auf Anfragen, die vor `host.daemonClosed` kamen, verwirft die Extension (`daemonEpoch`: der nächste
  Daemon beginnt wieder bei Anfrage-Id 1); `host.*` vom Daemon verwirft der Host.
- **Recorder:** Bevorzugt wird die eindeutige Web-Alternative des Generators – `cdp::`, sonst `web::` (`RecorderService.IsWebSelector`);
  `RecorderTargets.IsSecretInWebAsync` fragt `cdp`, dann `web` nach dem DOM-Element in der Mitte des UIA-Elements (je 500 ms,
  „sensibel“ von einem genügt). Ohne Debug-Port wird ein One-Time-Code-Feld, das UIA nicht als Passwort kennt, damit redigiert, sein
  Wert nie gelesen. Antwortet ein bereiter Web-Treiber nicht rechtzeitig oder scheitert er, gilt das Ziel als nicht einstufbar
  (`unclassified`, kein Text; Review S29b – ohne Debug-Port ist der Hit-Test der Extension der einzige Weg, ein OTP-Feld zu erkennen).
  `IsWebSelector` prüft das geparste Ziel-Segment (`cdp`/`web`), nicht den Text. Dafür lässt `WebDriver.FromPointAsync` Timeouts des
  Hit-Tests bzw. hängender Tabs durch (wie der CDP-Treiber); `null` heißt nur noch „Bridge zu / Tab weg“. Hover und Recorder-Klicks
  gehen nicht strikt über den Router (Fehler einmal gemeldet, UIA als Rückfall), `element.fromPoint { tech: "web" }` meldet `Timeout`.
- **Inspector:** `web` in `KNOWN_TECHS` (Titel, Badge-Farbe hell/dunkel), `driverHint` (nicht verbunden → `uix ext install`, bereit →
  Site-Freigabe im Popup) in der Treiberliste, Warnungstext `SyntheticEvents`; „Inspect with web“ und die Treiberwahl im Picker kamen
  schon generisch aus `alternateTechs`/`driverStatus`.
- **CLI:** `uix status` nennt in der Aktionszeile die Techs; `uix validate`/`generate` kennen `--pipe` (wie `snapshot`/`screenshot`/
  Aktionen), damit sie gegen private Daemons laufen.
- **MCP:** unverändert (`tools/list`/`instructions` byte-gleich zu `*.phase5.json`); die `Drivers:`-Zeile von `uix_tree_roots` zeigt
  `web` aus `driverStatus`.
- **Tests:** `WebSnapshotDaemonTests` (4) und `WebRecorderDaemonTests` (6, per Mutation geprüft: ohne `web` scheitern die
  Selektor- und Redaktionsfälle, ohne Fail-closed der Hänger-Fall), `RecorderWebSelectorTests`, `CdpDriverProtocolTests.Snapshots_
  contain_open_and_closed_shadow_content` (Mutation geprüft), `RelayTests` (`host.daemonClosed`, `host.*` vom Daemon verworfen),
  `BridgeContractTests`, Vitest (Extension: Gate nach `host.daemonClosed`, keine Antwort an einen gegangenen Daemon, Verbindung;
  Inspector: Badge, Hinweise, „Inspect with web“, `SyntheticEvents`); Desktop `WebSnapshotDesktopTests` (8, u. a. Textarea-Text weder in
  Properties noch in der Raw-Ansicht – per Mutation am Content-Script geprüft) im privaten
  Edge **ohne** Debug-Port mit echter `uix.exe` (`--pipe`), Python-Client (`UIX_PIPE`) und `uix mcp --pipe`. Die Marken-Prüfung
  überspringt sich, wenn ein anderes Fenster den Test-Browser verdeckt (Marken gibt es nur für sichtbare Elemente).

### 17.5 Umsetzung S30a (SAP GUI Scripting `sap::` lesend)
- **Projekt `Uix.Driver.Sap`** (nur `Uix.Core`, `Uix.Platform.Windows`, CsWin32; keine SAP-Binaries, keine Typelib, kein Interop-Assembly):
  `Com/ISapGuiApi` (ROT-Suche, `Get`/`Invoke`/`Put`/`Release` auf undurchsichtigen `SapRef`s, `SapValue`), `Com/NativeSapGuiApi`
  (rohe Vtbl-Aufrufe `IDispatch::GetIDsOfNames`/`Invoke`, DISPID-Cache pro `(Type, Member)`, `ComVariant`, ROT per
  `EnumRunning` + Anzeigename ohne führendes `!`, ohne Groß-/Kleinschreibung), `Com/SapMembers` (Lese-Allowlist `Read`, Aktions-Katalog
  `Action` für S30b, Verbotsliste `Forbidden` nach `SPEC.md` §8.7.1 plus `UnlockSessionUI` und `Record*`). `SapCall` ist der einzige
  Weg zu `ISapGuiApi`: lesend nur Member aus `Read`, `Act`/`Put` nur mit einem gültigen `SapActionGrant` (interner Konstruktor, in S30a
  ungenutzt) und Membern aus `Action`; jede COM-Referenz eines Aufrufs wird am Ende auf der Lane freigegeben (außer `Keep`).
- **Threading:** `WorkerPool<SapContext>` mit einer STA-Lane pro SAP-Prozess (max. 8, ≤ 2 hängende Worker, Idle-Cleanup 60 s), der
  `SapContext` initialisiert COM auf dem Worker, cacht die Scripting-Engine der Lane und gibt sie im `Dispose` auf demselben Thread frei
  (`SapDiagnostics.WrongThread` zählt Verstöße, Tests verlangen 0). Vor jedem Lane-Aufruf `WM_NULL` an die Fenster (250 ms; „does not
  respond“ → `Timeout`/übersprungen **ohne** COM-Aufruf), in der Lane `session.Busy` (busy → `SapBusyException`, eine
  `TimeoutException`, bzw. in Suchen übersprungen mit „SAP session N of connection X busy (server round trip)“). Watchdog 5 s (Suchen 15 s,
  Hit-Test 1 s). **Fix im `WorkerDispatcher`:** Eine `TimeoutException`, die die Arbeit selbst wirft, kam bisher als generischer
  „UI Automation call timed out“ an – jetzt nur noch, wenn wirklich die Wartezeit ablief (Regressionstest in `WorkerDispatcherTests`).
- **Einstieg:** ROT-Eintrag (`SAPGUI`; Testprofil: eigener Name) → `GetScriptingEngine` → Verbindungen → Sitzungen → Fenster. Die
  Sitzung wird der Lane über das `Handle` ihrer Fenster zugeordnet (PID des HWND); eine einzige Engine mit unbekanntem Besitzer wird
  akzeptiert. Verbindungen mit `DisabledByServer` werden übersprungen (`PartialResult` mit Hinweis auf `sapgui/user_scripting`: vorhandener,
  aber nicht lesbarer Inhalt zählt wie bei `web` als Einstiegswurzel, `NoForeignContent` nur ohne jeden SAP-Inhalt). **Grenze:** Die erste ROT-Suche einer Lane entpackt jeden SAP-Eintrag der ROT und kann
  dabei an einem anderen, hängenden SAP-Prozess bis zum Watchdog warten; danach ist die Engine pro Lane gecacht (Desktop-Test wärmt beide
  Lanes vor dem Hänger an). Mit genau einem SAP-Prozess (Normalfall) tritt das nicht auf.
- **Vokabular/Identität (`SapVocabulary`, `SapNode`, `SapHandle`):** Rollen nach §11.4 (Shells über `SubType`, unbekannt `type-N`,
  virtuell `row`/`cell`), Keys `id`, `name`, `text`, `tooltip`, `type`, `subtype`, `iconname`, `process` plus `row`/`column`;
  Generator-Profil `name` → `id` → `text` → `tooltip` (→ `row`/`column`). `SapHandle` ist reine Daten (nichts freizugeben):
  `p{pid}{Sitzungspfad}/{id}@{Program}/{Screen}[#r…]`, das HWND gehört nicht zur Identität. Jeder Zugriff prüft `Program`/`ScreenNumber`
  der Sitzung: anderer Bildschirm → `ElementStale`. Fenster-Objekte (`wnd[n]`) sind Einstiegswurzeln und in Selektoren transparent
  (`pane[…] > sap::user-area`, `window >> sap::text-field[name="…"]`; `sap::main-window` selbst trifft nicht).
- **Koordinaten:** `ScreenLeft/Top/Width/Height` pro Fenster gegen `GetWindowRect` kalibriert (Skalierung physisch/SAP, innerhalb 2 %
  auf 1 gerundet); gilt in Hit-Test, Rechtecken und Snapshot.
- **Tabellen/Grids:** `grid-view` über `FirstVisibleRow`/`VisibleRowCount`/`ColumnOrder`/`GetCellValue`, `table-control` über
  `VerticalScrollbar.Position`, `Columns`, `GetCell`; nur sichtbare bzw. geladene Zeilen (≤ 1000), nie Scrollen. Zielt ein Selektor auf
  `row`/`cell`/`*`, nennt ein Hinweis die nicht geladenen Zeilen.
- **Sensible Felder:** `GuiPasswordField` – `Text` wird nie gelesen (weder `Describe` noch Properties – dort „(hidden: password
  field)“ – noch Snapshot); die Test-COM-App und `FakeSapGuiApi` melden jeden Lesezugriff als Verstoß.
- **Diagnosen (`SapEnvironment`, ohne COM, 2 s gecacht):** ProgIDs/App Paths, Prozessliste `saplogon.exe`/`saplgpad.exe`, nur lesend
  `HKCU`/`HKLM` `Software\SAP\SAPGUI Front\SAP Frontend Server\Security` (`UserScripting`, `WarnOnAttach`, `WarnOnConnection`); Texte
  wie §11.7. `drivers.sap.enabled` in `config.json` (andere Keys → Warnung).
- **Testprofil `UIX_SAP_TEST_ROT`** (nur für Tests): ROT-Name = Wert, Fensterklasse `UixSapTestSession`, Prozess `Uix.TestApp.Sap.exe`,
  keine Registry-Prüfung; der Daemon loggt das als Warnung. Es ändert nur, **welches** Programm als SAP gilt, nichts an der
  Explizit-Regel oder der Allowlist.
- **Daemon:** `SapInspectionDriver` (Claim `supplement` **ohne** Stitching über Klasse + Image, `CanClaimPrimary = false`,
  `aid` = `name`, `class` = Scripting-Typ, `fw` = `sap`; Snapshot aus einem Lane-Aufruf, Werte nur für Feldrollen/Zellen, nie für
  Passwörter), `DaemonHostOptions.SapOptions`, Startzeile `sap driver: …`. Die Lane entsteht erst beim ersten expliziten Gebrauch
  (`SapDriver.PoolCreated`).
- **Inspector:** `sap` in `KNOWN_TECHS` (Badge hell/dunkel), `driverHint` (nicht bereit → Scripting in SAP GUI und Server; bereit →
  „nur auf Anfrage, SAP GUI kann nachfragen“); „Inspect with sap“ und die Treiberwahl kommen generisch aus `alternateTechs`/`driverStatus`.
  CLI/Python/MCP brauchten keine Änderung (Treiberliste generisch; MCP byte-gleich zu `*.phase5.json`).
- **Test-COM-App `tests/TestApps/Uix.TestApp.Sap`:** randloses Fenster (UIA: `pane`) der Klasse `UixSapTestSession`, das das gemeinsame
  Modell `tests/Shared/Sap/SapFakeModel.cs` über ein eigenes `IDispatch` (`[GeneratedComClass]`) anbietet und unter einem Test-Namen mit
  `ROTFLAGS_REGISTRATIONKEEPSALIVE` in die ROT stellt (keine Registry). stdin: `hang <ms>` (kernel32-`Sleep`: das CLR-`Thread.Sleep`
  pumpt COM auf einem STA und hängt nicht), `busy on|off`, `screen 100|200`, `modal open|close`, `server-disable on|off`, `rect <id>`,
  `calls`, `violations`, `exit`; `--coords-scale` für die Kalibrierung, `--slow-ms`/`--action-log` für S30b. Helfer `SapTestApp`.
- **Tests:** `SapDriverTests` (29, `FakeSapGuiApi`: Vokabular, Identität/Stale, Grids, Passwort, Busy, Hänger ohne COM, Watchdog,
  modale Fenster, Hit-Test, Generator eindeutig für alle benannten Komponenten, Freigaben), `SapContractTests` (13: 0 COM-Aufrufe ohne
  `sap::`, Statustabelle, Allowlists ∩ Verbotsliste = ∅, Quelltext-Scan auf verbotene Member-Literale), `SapRoutingTests` (3, echter
  Router: Hover/Baum/UIA-Selektor/UIA-Snapshot ohne COM, `alternateTechs`, Pfad, Snapshot ohne Passwort), `SapAppDesktopTests` (8,
  prozessübergreifend: ROT + STA-Lane, Kalibrierung 1,5, Hit-Test p95 ≤ 100 ms, Hänger isoliert, Busy, modales Fenster, Bildschirmwechsel,
  beendete App, keine Registry-Änderung), `CliSapDesktopTests` (3, echte `uix.exe daemon --pipe` mit Testprofil: `status`, `validate`,
  `generate`, `snapshot`, strikter Hit-Test, Passwort in keiner Ausgabe), `WorkerDispatcherTests` (Fix oben), Vitest (Badge/Hinweise).

### 17.6 Umsetzung S30b (SAP-Aktionen hinter dem Guard, Phase-6-Abschluss)
- **Policy/Guard (`Uix.Daemon/Actions`):** `sap` in `ActionPolicy.KnownTechs` (Default „alle Treiber“ enthält es), `saplogon.exe`/
  `saplgpad.exe`/`sapgui.exe` in `ProtectedProcesses.Guarded` (`SPEC.md` §11.5 nachgezogen, Contract-Test vergleicht beide), Policy-Objekt
  `actions.sap { allowOkCode }` (`ActionPolicy.AllowSapOkCode`, unbekannte Keys → Startfehler, `DescribeScope` nennt das Flag). Guard
  Schritt 7: `ActionTargetState.IsCommandField` (neu in `Uix.Core`, treiberneutral) + `type`/`sendKeys` ohne Flag →
  `ActionDenied okCodeNotAllowed` (auch im `dryRun`, Meldung ohne Text); für `sap` ohne Flag außerdem nur eine Taste pro `sendKeys`
  und kein Text mit Tab/Zeilenumbruch (Review: eine Tastenfolge könnte per Ctrl+/ ins OK-Code-Feld springen). Grundtexte in Inspector (`actionText.ts`) und MCP
  (`ActionText.cs`); `TargetBusy` nennt den SAP-Server-Roundtrip. Kein DTO geändert (`reason` ist ein String): `SchemaExport` und
  Contract-Snapshots unverändert, MCP `tools/list`/`instructions` byte-gleich zu `*.phase5.json`.
- **Treiber (`Uix.Driver.Sap`):** `SapDriver.Actions.cs` – `ReadActionFactsAsync` (nur Getter: Rolle, Typ, `Changeable`, Rechteck,
  Grid oder Table-Control, Combobox-`Entries`), `ReadValueAsync` (nie Passwort) und `ActAsync`: `WM_NULL` → `WorkerPool.InvokeActionAsync`
  auf der STA-Lane des SAP-Prozesses → `RunOnLane(…, grant)`; bis `DispatchGate.Begin` wird nur gelesen (Sitzung `Busy`, Bildschirm,
  Element), dann genau ein Aufruf aus `SapMembers.Action`, danach die Prüfung (`Text`/`Selected`/`Key` neu lesen, nie bei Passwort).
  `SapMembers.Read` um `Entries`/`Pos` (Combobox) und `SelectedRows` (additive Grid-Auswahl) ergänzt. Fehler nach
  `DispatchGate.Begin` → `ActionFailed driverError` mit `partial: true`; scheitert nur das Prüf-Lesen (Bildschirmwechsel), bleibt das
  Ergebnis unverifiziert; `SapCall.EnsureCanAct` prüft Abbruch und Grant **vor** `Begin`. Grid-Zeilen/-Zellen (ohne eigenes Rechteck im
  Scripting-API) nehmen für „sichtbar“ das Rechteck des Grids, `OwnBounds = false` schließt Hardware aus. `SapHandle.WindowObject` liefert `wnd[n]` eines Elements.
- **`Actions/SapActionableDriver`:** `StateFor(SapActionFacts, ActionRequest)` (rein, unit-getestet) wählt die Methode nach Rolle
  (Tabelle `SPEC.md` §8.7.8: `sap.press/select/setSelected/setFocus/setText/setKey/setCurrentCell/selectRows/sendVKey`),
  `SemanticMayBlock = false` (ein Roundtrip verzögert nur die Rückkehr), `CanScrollIntoView = false`, Hardware nur für click/type/sendKeys
  (wenn die Policy sie erlaubt). `SapVirtualKeys`: Enter = 0, F1–F12 = 1–12, Shift = +12, Ctrl = +24, Ctrl+Shift = +36; sonst kein
  semantischer Weg. **Entscheidung:** Da `wnd[n]` in Selektoren transparent ist, geht `sendKeys` auf jedem SAP-Element an dessen Fenster
  (`SendVKey` auf `wnd[n]`, SAPs Fokus bleibt). Table-Control-Zellen sind echte Komponenten (`GetCell` einer geladenen Zeile):
  click/focus → `SetFocus`, type → `Text`, Checkbox-Zelle → `Selected`; Table-Control-**Zeilen** haben keine semantische Auswahl (kein
  `Rows`-Zugriff in der Allowlist).
- **`Actions/SapActionExecutor`:** `IActionExecutor` + `IActionTargetControl`; pro Aktion eine eigene `SapActionGrant`, im `finally`
  widerrufen; `returnDeadline` 1 s → `dispatched` + `TargetBusy`, Prüfung → `verified`/`VerifyMismatch`; Fehler wie bei MSAA übersetzt
  (`driverError`), Timeouts/Stale/Abbruch unverändert. `FocusAsync` (vor Hardware-Eingaben) schickt immer `SetFocus`; die Lane macht
  daraus bei Grid-Zellen `SetCurrentCell` und bei Table-Control-Zellen `SetFocus` der Zellkomponente. Ein Feld, das nach dem Guard zum Passwortfeld wurde, → `ElementStale` ohne Aufruf.
  Im Daemon: `SapActionableDriver` in der `ActionComposition`, `SapActionExecutor` in `WindowsActionExecutors.Control("sap")`.
- **Recorder:** zeichnet SAP weiter nur über UIA-Treffer auf (nie COM, Invariante 26); weil SAP Logon jetzt `guarded` ist, ergibt Text
  in SAP-Fenstern einen redigierten Platzhalter (Invariante 19).
- **Fake/Test-COM-App:** `SapFakeModel` liefert `Entries` (`GuiComboBoxEntry` mit `Key`/`Value`/`Pos`), `SetFocus` läuft über `Act`
  (Action-Log), und `btnUIX-SLOW` setzt während des Roundtrips `session.Busy`.
- **Tests:** `SapActionTests` (rein und gegen `FakeSapGuiApi`: Methode pro Rolle, virtuelle Tasten, Lesen ohne Aktions-Member, je ein
  Aufruf, Verifikation, Passwort nie zurückgelesen, Combobox/Grid/Table-Control/Fenster-Tasten, 1-s-Frist mit `Busy`, widerrufene
  Grant), `SapActionDaemonTests` (echte Pipe, Router und Guard: Read-only-Beweis, `guarded`, `techs`, OK-Code-Flag, `sensitiveInput`,
  Roundtrip, keine Texte in Antwort/Audit/Log), `ActionPolicyTests` (Flag, Tech, `guarded`), `McpActionTests` (Grundtext),
  Vitest (Grundtext), `CliSapActionDesktopTests` (echte `uix.exe daemon --allow-actions --allow-process Uix.TestApp.Sap.exe
  --no-hardware --policy` mit `--exit-with` und Testprofil gegen die Test-COM-App mit Action-Log: click/type/select/focus/send-keys,
  OK-Code verweigert bzw. mit Flag, `dispatched` + `TargetBusy`, Python-Client, Read-only-`dryRun`), `CliSapDesktopTests` um
  Set-of-Mark (`uix screenshot --annotate`) ergänzt.
- **Review (Sub-Agent gegen CLAUDE.md/DoD) – behoben mit Regressionstests:** additive Grid-Auswahl las `SelectedRows` ohne Lese-Freigabe;
  Fehler nach dem Dispatch wurden zu `ElementStale` (Retry-Gefahr, Invariante 17); `FocusAsync` auf Table-Control-Zellen; Grid-Zellen
  galten mangels Rechteck als unsichtbar; Spaltennamen im Aktionspfad case-sensitiv; Abbruch direkt nach `Begin`; `sapgui.exe` nicht
  `guarded`; OK-Code über Tastenfolgen erreichbar; Combobox-`itemText` Text vor Schlüssel; schreibgeschützte Felder nicht fokussierbar;
  `SapActionGrant` jetzt `volatile`; `ComboEntries` nicht mehr in jeder Warterunde gelesen. Das Fake meldet Zugriffe auf abgehängte
  Teilbäume jetzt über die ganze Elternkette als `NotConnected`. Ein Test-Harness-Rennen (`ExtensionFixture.NavigateAsync` ohne
  `page`-Target direkt nach dem Start) wartet jetzt bis 10 s.
