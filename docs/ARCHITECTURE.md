# Architektur – Uix
Status: v0.3 · 2026-11-28 · ergänzt `SPEC.md` (das *Was*) um das *Wie*

## 1. Überblick

```
 Inspector (WPF-Shell + WebView2/TS)    uix CLI    uix mcp (Phase 1.5)    Python-Skripte
            │ postMessage-Bridge          │              │ stdio ↔ KI-Agent      │
            └──────────── JSON-RPC 2.0 als NDJSON über Named Pipe ────────────────┘
                                          │
                  ┌───────────────────────▼────────────────────────┐
                  │  uix daemon  (1 Instanz pro Benutzer-Sitzung)  │
                  │  RPC-Host (StreamJsonRpc, NDJSON)              │
                  │  Handle-Registry (elementId → Knoten)          │
                  │  Selector-Engine: Parser · Matcher · Generator │ ← Uix.Core (treiberneutral)
                  │  Driver-Registry: "uia" → FlaUI UIA3/UIA2      │ ← UIA-Worker-Thread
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
  Uix.Driver.Uia/        net10.0-windows  FlaUI-Adapter (UIA3; UIA2 über denselben Adapter), UIA-Vokabular, UiaDispatcher
  Uix.Platform.Windows/  net10.0-windows  Overlay-Fenster, Low-Level-Hooks, DPI, P/Invoke via CsWin32
  Uix.Protocol/          net10.0          DTOs, Methodennamen, Fehlercodes, UixJson.Options = Single Source of Truth
  Uix.Daemon/            net10.0-windows  Pipe-Server, Dispatch, Thread-Modell, Handle-Registry, Discovery
  Uix.Client/            net10.0          .NET-Client: Discovery, Autostart, NDJSON-Verbindung (für CLI, Inspector-Shell, MCP)
  Uix.Mcp/               net10.0          MCP-Server-Logik (Phase 1.5), nutzt nur Uix.Client + Uix.Protocol
  Uix.Cli/               net10.0-windows  uix.exe: `daemon`, `pick`, `tree`, `validate`, `highlight`, `mcp`
  Uix.Inspector/         net10.0-windows  WPF-Shell mit WebView2, dumme Bridge Pipe ↔ postMessage
  inspector-web/         Vite + React + TypeScript, CodeMirror 6, TanStack Virtual
tools/
  SchemaExport/          DTOs → JSON Schema (System.Text.Json JsonSchemaExporter) → TS-Typen (json-schema-to-typescript)
  smoke.py               ~20 Zeilen Python ohne Abhängigkeiten
tests/
  Uix.Core.Tests/        xUnit gegen FakeTree, deterministisch, läuft überall
  Uix.Protocol.Tests/    Snapshot-Tests der JSON-Shapes und des Schemas (Verträge)
  Uix.Driver.Uia.Tests/  [Category=Desktop] Integrationstests gegen die TestApps
  TestApps/              Uix.TestApp.Wpf, Uix.TestApp.WinForms (bekannte AutomationIds, dynamische Fälle)
```

**Stand S3:** Angelegt sind `Core`, `Protocol`, `Platform.Windows`, `Driver.Uia`, `Daemon`, `Client`, `Cli`, `tools/smoke.py`, die
TestApps `Uix.TestApp.Wpf` und `Uix.TestApp.WinForms` und die Testprojekte `Uix.Core.Tests`, `Uix.Protocol.Tests`,
`Uix.Platform.Windows.Tests`, `Uix.Driver.Uia.Tests`, `Uix.Daemon.Tests` und `Uix.Cli.Tests` (echte `uix.exe` und `smoke.py` gegen den
echten Daemon). Gemeinsame Helfer liegen in `tests/Shared`; `tests/Shared/Core/FakeTree.cs` ist plattformneutral und wird auch von
`Uix.Core.Tests` genutzt. `Inspector`/`inspector-web`/`tools/SchemaExport` folgen mit S5, `Uix.Mcp` mit S9.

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
| Bridge zu WebView | Die Shell reicht NDJSON-Zeilen **roh** durch | Das JS spricht selbst JSON-RPC, die Shell enthält keine Logik. Für die Entwicklung gibt es optional `--dev-ws` (WebSocket auf localhost mit Token) für Vite-HMR im Browser. |
| Selektoren | Eigene CSS-artige Sprache, offene Bezeichner, reserviertes `tech::` (SPEC §5) | LLMs kennen CSS. Clean-Room. Vorwärtskompatibel zu Multi-Tech |
| Element-Referenzen | Opake `elementId` (`"e:42"`), serverseitige Registry (LRU, RuntimeId) | COM-Objekte überqueren nie eine Grenze. Veraltete Elemente liefern einen sauberen Fehler |
| Overlay | Eigene Win32-Layered-Windows: Rahmen per Color-Key (Innenfläche transparent), Label mit Alpha; `WS_POPUP \| WS_DISABLED` + `WS_EX_LAYERED \| TRANSPARENT \| NOACTIVATE \| TOPMOST \| TOOLWINDOW`; Pool für Mehrfach-Highlight ab S3 | Kein WPF im Daemon, pixelgenau, klickdurchlässig. `WS_DISABLED` ist nötig, weil UIA-Hit-Testing `WS_EX_TRANSPARENT` bei undurchsichtigen Layered Windows ignoriert |
| P/Invoke | CsWin32-Generator | Typsicher, kein handgeschriebenes `DllImport` |
| Protokoll-Typen | C#-DTOs → JSON Schema → TS; flache DTOs | Schema dient zugleich als MCP-`inputSchema` |
| MCP | Offizielles C#-SDK (`ModelContextProtocol`), Proxy-Prozess zum Daemon | Ein einziger Engine-Besitzer; der Picker funktioniert auch aus dem Agenten heraus |

## 4. Selector-Engine (`Uix.Core`)

### 4.1 AST mit offenen Bezeichnern
```csharp
sealed record SelectorAst(IReadOnlyList<Step> Steps);               // LeadingDescendant = Steps[0].Combinator == Descendant
sealed record Step(Combinator Combinator, Segment Segment);          // Combinator: Child | Descendant
sealed record Segment(string? Tech, string Role, IReadOnlyList<Filter> Filters, int? Nth, TextSpan Span, TextSpan RoleSpan, TextSpan? TechSpan);
sealed record Filter(string Key, FilterOp Op, string Value, bool CaseInsensitive, TextSpan Span, TextSpan KeySpan, TextSpan ValueSpan);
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
}
```
- `Uix.Core` sieht Elemente nur über diese Schnittstellen. Der Matcher ruft pro Kontext-Element und Segment einmal `FindAsync` des
  aktiven Treibers auf.
- `FindAsync` liefert Kandidaten in Dokumentreihenfolge und darf eine **Obermenge** liefern (natives Vorfiltern). Der Matcher prüft danach
  Rolle, *alle* Filter und `:nth` selbst, die Semantik liegt also an einer Stelle und ist gegen `FakeTree` getestet (`FakeDriver` filtert
  gar nicht vor).
- **Regex:** `Regex` mit `CultureInvariant` und Match-Timeout (`MatchOptions.RegexTimeout`, 200 ms). Nach dem ersten Timeout gilt der
  Filter für den Rest der Auswertung als „kein Treffer“, so sind die Kosten pro Regex-Filter begrenzt.
- **UIA-Treiber (`UiaSelectorDriver`, `UiaNode`):** `>` nutzt die gecachten Control-View-Kinder (wie `tree.children`, ohne
  Integritätsprüfung). `>>` macht einen `FindAll(Descendants)` mit `IsControlElement` + ControlType der Rolle + case-sensitiven
  `=`-Filtern auf `aid/name/class/fw` und cacht die Summary-Properties aller Treffer (ein Roundtrip). Ein Desktop-Test sichert ab,
  dass das exakt der Walker-Reihenfolge der Control View entspricht. `process` wird nie delegiert (Name aus der ProcessId).
  Veraltete oder UIPI-geschützte Kontexte liefern keine Kandidaten.
- **Worker frei halten:** `>>` ab dem Desktop wird in eine Suche pro Top-Level-Fenster zerlegt; das Token wird dazwischen geprüft.
  So deckt kein einzelner UIA-Aufruf den ganzen Desktop ab, und ein abgelaufenes Budget blockiert den Worker höchstens für ein Fenster.
  Ein Kontext mit `TimeoutException` (hängende App) wird übersprungen und in `FindResult.Skipped` gemeldet. Der Matcher macht daraus
  eine Warnung `PartialResult` statt eines `Timeout` für den ganzen Selektor. Gemessen: UIA lässt ein hängendes WPF-Fenster meist
  stillschweigend leer (~5 s Wartezeit, keine Warnung möglich).
- **Phase-3-Haken:** Wechselt `tech` zwischen zwei Segmenten, fragt der Matcher den neuen Treiber nach einem Host-Adapter (`IDriver.TryAttach(INode host)`).
  In v1 meldet der Checker einen Tech-Wechsel als `UnsupportedTech`, und der Matcher lehnt ihn ab. Die Schnittstelle ist so geschnitten,
  dass das ohne AST-Änderung nachrüstbar ist.

### 4.3 SelectorModel und Generator
- `SelectorModelMapper.Create(chain, driver)` baut das Modell aus der Kette (`IDriver.GetPathAsync`, Wurzel ausgenommen). Pro Segment
  stehen alle Vokabular-Keys mit Wert in kanonischer Reihenfolge, mit `=`, nicht ausgewählt; `Volatile` kommt aus dem Profil.
- `SelectorModelBuilder.Build(model) → SelectorAst → Format() → Text`. Der Formatter bleibt der einzige Text-Erzeuger; der Text wird
  danach erneut analysiert, damit Diagnosen Positionen im Text tragen. `>` zwischen benachbarten verwendeten Segmenten, sonst `>>`;
  ein erstes verwendetes Segment ≠ 0 bekommt ein führendes `>>`.
- `SelectorModelMapper.Map(ast, chain, model, driver)` ordnet Text dem Modell zu (strikt mit Backtracking, sonst über die Rolle; SPEC §5.6).
- `SelectorGenerator` (SPEC §5.5) setzt nur `included`/`nth` im Modell. Der Text folgt per `Build`.
  - Treiber-Wissen steckt im `GeneratorProfile` des Treibers (`IDriver.Generation`): Key-Prioritäten, Anker-Keys, Rahmen-Keys,
    `FindAnchor`, `IsVolatile`. UIA: `UiaVocabulary.Generation` mit der UWP-Regel `FindUwpAnchor` (ApplicationFrameHost → Content-Fenster).
  - `ValueStability` (Core) enthält die sprachneutrale Heuristik für flüchtige Werte.
  - Effizienz: Der Anker-Präfix wird einmal ausgewertet; Kandidaten der Zielrolle kommen pro Kontext mit **einem** `FindAsync` und dem
    finalen Combinator (Cache); alle Attributmengen werden lokal mit `SelectorMatcher.CompiledStep` bewertet. Die Endvalidierung läuft
    mit `MatchOptions.StopAfter = 2`. Typisch sind 3–5 Treiberaufrufe; gemessen auf den TestApps: Median ~250 ms, Maximum < 900 ms.

## 5. Protokoll & DTOs (`Uix.Protocol`)
- **Wire:** `new JsonRpc(new NewLineDelimitedMessageHandler(pipe, pipe, new SystemTextJsonFormatter { JsonSerializerOptions = UixJson.Options }))`.
- **`UixJson.Options`:** camelCase, `JsonStringEnumConverter` (camelCase), `DefaultIgnoreCondition = WhenWritingNull`, `WriteIndented = false` (Pflicht für NDJSON).
- **DTO-Regeln (siehe auch SPEC §6.2):**
  - nur `sealed record`/`class` mit primitiven Feldern, String-Enums, Arrays/Listen und anderen DTOs
  - keine abstrakten Basistypen, kein `[JsonPolymorphic]`, kein `object`/`JsonElement`/`Dictionary<string, object>`
  - Alternativen als optionale Felder (`HighlightTarget { string? ElementId; Rect? Rect; }`), Prüfung im Handler → `InvalidParams`
  - `Rect` als Objekt `{ x, y, width, height }`, nicht als Array
- **Export-Pipeline:** `tools/SchemaExport` iteriert über die registrierten Methoden (`ProtocolMethods`), exportiert pro Params/Result-Typ ein JSON Schema mit `JsonSchemaExporter.GetJsonSchemaAsNode(UixJson.Options, type)` nach `protocol/schema/*.json` und ruft `json-schema-to-typescript` für `src/inspector-web/src/generated/protocol.ts` auf. Beide Ausgaben werden eingecheckt. Ein Contract-Test prüft, dass der Export aktuell ist.

## 6. Thread-Modell im Daemon (kritisch)

1. **RPC-I/O** läuft asynchron auf dem Threadpool, eine `JsonRpc`-Instanz pro Pipe-Verbindung, und rührt UIA nie direkt an.
2. **UIA-Worker (`UiaDispatcher`)** ist ein dedizierter MTA-Thread mit `Channel<Work>`. *Alle* FlaUI-Aufrufe laufen hier, serialisiert.
   - `ConnectionTimeout` und `TransactionTimeout` der Automation sind gesetzt (Start: 2 s und 5 s).
   - Ein Watchdog (`WorkerDispatcher`) greift ein, wenn ein Aufruf hängt (z. B. weil die Ziel-App eingefroren ist): Der Worker wird aufgegeben, ein neuer gestartet, und noch wartende Aufträge ziehen dorthin um. Sind 3 Worker gleichzeitig blockiert, schlagen neue Aufrufe sofort mit `Timeout` fehl. Der Request liefert `Timeout`, der Daemon lebt weiter. UIA-Elemente sind MTA-Objekte und bleiben auch nach einem Worker-Wechsel gültig.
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

## 7. Picker-Ablauf

1. Der Client ruft `picker.start` auf. Läuft schon ein Picker (anderer Client), antwortet der Daemon mit `PickerBusy`. Sonst installiert er die Hooks.
2. Bei Mausbewegungen werden die Koordinaten zusammengefasst und der Worker ruft gedrosselt auf ca. 60 Hz `ElementFromPoint` auf. Bei einem neuen Element (RuntimeId verglichen) wird das Overlay mit dem Label „role · name“ verschoben, und es geht `picker.hover` an den startenden Client.
3. Bei einem Linksklick wird das Down-*und*-Up-Ereignis geschluckt. Erst nach dem Abbau von Hooks und Overlay wird der Pfad (`ancestors`, Control View)
   ermittelt; danach folgt die Notification `picker.picked` mit Element und Pfad (ab S4 auch Selektor und Modell). Schlägt die Pfadermittlung
   fehl, ist `ancestors` leer – der Pick selbst gilt trotzdem.
4. `Esc` löst `picker.cancelled` aus. Mit `F2` friert der Picker 3 s ein (Should, S8).
5. **Sicherheitsregel:** Endet die Pipe-Verbindung des startenden Clients (Strg+C, Crash, Kill) oder schlägt eine Notification an ihn fehl, beendet der Daemon den Picker sofort: erst Hooks aushängen und Overlay verstecken, dann ggf. benachrichtigen. Gleiches gilt für den Daemon-Shutdown (`reason: "shutdown"`).
6. Der Picker darf sich nicht selbst treffen: Overlays sind für Hit-Tests unsichtbar (`WS_DISABLED`, Color-Key). Zusätzlich verwirft der Treiber Treffer aus dem eigenen Prozess (`UiaDriverOptions.ExcludedProcessIds`).

## 8. Risiken und Gegenmaßnahmen

| Risiko | Maßnahme |
|---|---|
| Gemischte DPI-Werte, falsche Rechtecke | PerMonitorV2 per Manifest, intern nur physische Pixel, Testmatrix mit 100 %/150 % auf zwei Monitoren |
| UWP-Apps: Das Top-Level-Fenster gehört `ApplicationFrameHost.exe` | `process` wird pro Element aus der eigenen ProcessId aufgelöst. Der Generator verankert am Content-Fenster der App |
| Elevated Ziel-Apps (UIPI) | Integritätsstufe des Element-Prozesses prüfen (`ProcessIntegrity`) und bei `tree.children` den Fehler `AccessDenied` mit Hinweis zurückgeben, statt leere Bäume zu zeigen |
| Langsame `>>`-Suchen in großen Bäumen | Exakte Filter werden als UIA-Bedingungen delegiert. Dazu Timeout, Abbruch und `maxResults` |
| Hängende Ziel-App blockiert den Worker | Timeouts und Watchdog (§6). Gemessen: Eine hängende WPF-App liefert nach ~5 s `Timeout`. Danach ist der Desktop-Baum sofort abfragbar (UIA überspringt hängende Top-Level-Fenster). Weil der Worker serialisiert, warten **gleichzeitige** Requests an andere Apps bis zu diesem Timeout |
| Große Container (`tree.children`) | Ein gecachter UIA-Aufruf pro Liste (§6). Die Dauer bestimmt dann fast nur der Provider (WPF-ListBox mit 500 Einträgen: ~220 ms, Uix-Anteil < 5 %) |
| Low-Level-Hook wird von Windows entfernt | Callbacks minimal halten; Health-Check, der einen verlorenen Hook erkennt und den Picker sauber beendet |
| Schema-Drift zwischen C# und TS | Generierte Dateien eingecheckt plus Contract-Test „Export ist aktuell“ |

## 9. Umsetzung in vertikalen Slices
Jeder Slice ist lauffähig und automatisiert getestet (Unit, Contract, Desktop, CLI). Rein visuelle Prüfungen werden in `docs/manual-tests.md`
gesammelt und erst am Ende von Phase 1 vom User durchlaufen.

| Status | Slice | Inhalt | Prüfbar durch |
|---|---|---|---|
| ✅ | **S1 Skelett + Picker** | Solution, `Directory.*.props`, alle Projekte leer, aber baubar. `UixJson`, NDJSON-Pipe-Server, Discovery und Autostart, `system.hello`, `picker.start/cancel`, Notifications `hover/picked/cancelled` (ohne Selektor). UIA-Worker mit Timeouts, Win32-Thread mit LL-Hooks und Overlay, PerMonitorV2-Manifest. Minimale `Uix.TestApp.Wpf`. CLI `uix daemon`, `uix pick` | `uix pick` auf dem Desktop: Overlay folgt, Klick wird geschluckt, Ausgabe des gepickten Elements; DPI-Check |
| ✅ | **S2 Baum & Properties** | Handle-Registry (LRU, Stale-Erkennung), `tree.roots/children/ancestors`, `element.properties/fromPoint`, Watchdog, `AccessDenied`. `Uix.TestApp.WinForms`, erste Desktop-Tests. CLI `uix tree` | `uix tree`, Desktop-Tests, AK5 |
| ✅ | **S3 Selektoren** | Parser (inkl. `tech::`, offene Bezeichner), Formatter, Matcher gegen FakeTree (test-first), UIA-Bindung, `selector.parse/validate`, `highlight.show/clear` mit Overlay-Pool. CLI `uix validate`, `uix highlight`, `tools/smoke.py` | AK6, Highlight mehrerer Treffer |
| ✅ | **S4 Generator & Modell** | `SelectorModel`, `selector.generate/model/build`, Selektor im `picker.picked`. Audit-Test über alle TestApp-Elemente | AK3 (Messung), `uix pick` zeigt Selektor |
| ⬜ | **S5 Inspector-Gerüst** | `tools/SchemaExport`, generierte TS-Typen, WPF-Shell mit WebView2-Bridge, React-App mit TS-Client und Verbindungsstatus, `--dev-ws` | Inspector startet, verbindet sich, zeigt `hello` |
| ⬜ | **S6 Tree + Properties + Pick in der GUI** | Virtualisierter Baum (lazy, Control/Raw, Filter), Property-Panel, Pick-Button, Pfad wird aufgeklappt | AK1, AK2 |
| ⬜ | **S7 Editor + Attribut-Panel** | CodeMirror-Sprache mit Diagnosen und Segment-Ergebnissen, Validate/Highlight/Kopieren, Attribut-Panel (Panel → Text live, „Neu verknüpfen“) | AK4, AK7 |
| ⬜ | **S8 Härtung (DoD Phase 1)** | Testmatrix komplett, UIA2-Option, F2-Freeze, NFR-Messungen, Doku-Abgleich | DoD Phase 1 |
| ⬜ | **S9 MCP (Phase 1.5)** | `Uix.Mcp`, `uix mcp`, Tool-Schemas aus dem Export, `.mcp.json` | AK-M1, AK-M2 |

### Übergabe (Stand nach S4 · 2026-11-28)
- **Stand:** S1–S4 sind fertig und committet. Automatisierte Tests: Unit/Contract (Core 200, Protocol 22, Daemon ~130 ohne Desktop)
  plus Desktop/CLI; alle grün, Build warnungsfrei. **AK3 ist gemessen:** WPF 21/21 und WinForms 15/15 Elemente mit aid eindeutig;
  interaktive Elemente ohne aid 100 % (`SelectorGeneratorDesktopTests`, über die CLI `CliGeneratorDesktopTests`). Generierung:
  Median ~250 ms, Maximum < 900 ms. Als Nächstes kommt **S5 Inspector-Gerüst**: `tools/SchemaExport` (alle DTOs inkl.
  `SelectorModel`, `FilterOp`), generierte TS-Typen, WPF-Shell mit WebView2-Bridge, React-App mit TS-Client.
- **Entscheidungen S4:** Treiber-Wissen für den Generator steckt im `GeneratorProfile` (`IDriver.Generation`); die UWP-Regel
  (ApplicationFrameHost → Content-Fenster) liegt nur im UIA-Treiber und ist gegen `FakeTree` getestet. Flüchtige Werte erkennt
  `ValueStability` (Core) plus die UIA-Regel für Index-aids. Der Generator holt Kandidaten einmal pro Kontext und Rolle, bewertet
  lokal und validiert mit `StopAfter = 2`. `SelectorModel` listet alle Attribute mit Wert (`included`, `op`, `volatile`). Text entsteht
  nur über `selector.build` (Formatter); Text → Modell ist strikt mit Backtracking (memoisiert), sonst über die Rolle, mit Warnungen.
  Protokoll additiv: `selector.generate/model/build`, `picker.picked { selector?, unique?, model? }`, Capability `generator`. Neu in der
  WPF-TestApp: Gruppe „Generator“ (GUID-aid pro Start, numerische aid, doppelte Namen, identische Geschwister).
- **Offen:** (1) wie nach S3 (Worker pro Prozess in S8, verschachtelte `>>`-Kontexte, `maxResults` im Editor S7). (2) Picker-Pfad: Das
  3-s-Budget deckt Auflösen und Generieren ab, nicht aber das vorherige `TryGetPathAsync` (bei hängender App bis ~5 s). Die
  Generierung läuft nach einem Owner-Disconnect noch zu Ende (nur Rechenzeit, keine Hooks). (3) AK3 für die übrige Testmatrix ist nur
  manuell (manual-tests S4-06); Notepad vorab 20/20. Tests starten nie Notepad (Windows 11 öffnet einen Tab im Fenster des Users).
  (4) UWP live prüfen (S2-14/15, S4-05). (5) `ElementStale` bei der Pfadermittlung im Generator entfernt die Id erst beim nächsten
  Zugriff aus der Registry.
