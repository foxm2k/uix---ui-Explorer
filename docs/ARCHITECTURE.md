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

**Stand S2:** Angelegt sind `Protocol`, `Platform.Windows`, `Driver.Uia`, `Daemon`, `Client`, `Cli`, die TestApps `Uix.TestApp.Wpf` und
`Uix.TestApp.WinForms` und die Testprojekte `Uix.Protocol.Tests`, `Uix.Platform.Windows.Tests`, `Uix.Driver.Uia.Tests`, `Uix.Daemon.Tests`
und `Uix.Cli.Tests` (echte `uix.exe` gegen den echten Daemon; gemeinsame Helfer in `tests/Shared`).
`Uix.Core` folgt mit S3, `Inspector`/`inspector-web`/`tools/SchemaExport` mit S5, `Uix.Mcp` mit S9.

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
// Skizze – kein finaler Code
sealed record SelectorAst(IReadOnlyList<Step> Steps, bool LeadingDescendant);
sealed record Step(Combinator Combinator, Segment Segment);          // Combinator: Child | Descendant
sealed record Segment(string? Tech, string Role, IReadOnlyList<Filter> Filters, int? Nth, TextSpan Span);
sealed record Filter(string Key, FilterOp Op, string Value, bool CaseInsensitive, TextSpan Span);
```
- `Tech`, `Role` und `Key` sind Strings. `Tech == null` heißt „erben“ (beim ersten Segment `uia`). `Role == "*"` steht für jede Rolle.
- `FilterOp` und `Combinator` sind Teil der *Sprache* und deshalb als Enum erlaubt; Rollen und Keys sind *Treiber-Vokabular*.
- Jeder Knoten trägt `TextSpan` für Diagnosen und Editor-Highlighting.

### 4.2 Treiber-Abstraktion
```csharp
interface IDriver
{
    string Tech { get; }                                   // "uia"
    DriverVocabulary Vocabulary { get; }                   // bekannte Rollen/Keys, Key-Prioritäten für den Generator
    IEnumerable<Diagnostic> Check(Segment segment);        // semantische Prüfung
    ValueTask<IReadOnlyList<INode>> FindAsync(INode context, Segment segment, Combinator c, CancellationToken ct);
}
interface INode
{
    string Tech { get; }
    string? GetAttribute(string key);                      // offene Keys
    string Role { get; }
    ValueTask<IReadOnlyList<INode>> GetChildrenAsync(TreeView view, CancellationToken ct);
    ...
}
```
- `Uix.Core` sieht `INode` nur über diese Schnittstelle. Der Matcher ruft pro Segment den Treiber auf, dessen `tech` aktiv ist.
- `FindAsync` darf exakte Filter als native Bedingungen ausführen (UIA: `PropertyCondition`). Der Matcher prüft Regex, Teilstring und Präfix/Suffix danach selbst.
- **Phase-3-Haken:** Wechselt `tech` zwischen zwei Segmenten, fragt der Matcher den neuen Treiber nach einem Host-Adapter (`IDriver.TryAttach(INode host)`). In v1 existiert nur `uia`, die Schnittstelle wird aber jetzt schon so geschnitten, dass das ohne AST-Änderung nachrüstbar ist.

### 4.3 SelectorModel
- Wird aus der Vorfahren-Kette eines Elements gebaut. Pro Vorfahre liefert der Treiber alle Kandidaten-Attribute (`Vocabulary`).
- `Build(model) → SelectorAst → Format() → Text`. Der Formatter in `Uix.Core` ist der einzige Ort, an dem Selektor-Text entsteht.
- Der Generator (SPEC §5.5) ist eine Funktion `Element → SelectorModel` (Auswahl der `included`-Flags); der Text folgt per `Build`.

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
| ⬜ | **S3 Selektoren** | Parser (inkl. `tech::`, offene Bezeichner), Formatter, Matcher gegen FakeTree (test-first), UIA-Bindung, `selector.parse/validate`, `highlight.show/clear` mit Overlay-Pool. CLI `uix validate`, `uix highlight`, `tools/smoke.py` | AK6, Highlight mehrerer Treffer |
| ⬜ | **S4 Generator & Modell** | `SelectorModel`, `selector.generate/model/build`, Selektor im `picker.picked`. Audit-Test über alle TestApp-Elemente | AK3 (Messung), `uix pick` zeigt Selektor |
| ⬜ | **S5 Inspector-Gerüst** | `tools/SchemaExport`, generierte TS-Typen, WPF-Shell mit WebView2-Bridge, React-App mit TS-Client und Verbindungsstatus, `--dev-ws` | Inspector startet, verbindet sich, zeigt `hello` |
| ⬜ | **S6 Tree + Properties + Pick in der GUI** | Virtualisierter Baum (lazy, Control/Raw, Filter), Property-Panel, Pick-Button, Pfad wird aufgeklappt | AK1, AK2 |
| ⬜ | **S7 Editor + Attribut-Panel** | CodeMirror-Sprache mit Diagnosen und Segment-Ergebnissen, Validate/Highlight/Kopieren, Attribut-Panel (Panel → Text live, „Neu verknüpfen“) | AK4, AK7 |
| ⬜ | **S8 Härtung (DoD Phase 1)** | Testmatrix komplett, UIA2-Option, F2-Freeze, NFR-Messungen, Doku-Abgleich | DoD Phase 1 |
| ⬜ | **S9 MCP (Phase 1.5)** | `Uix.Mcp`, `uix mcp`, Tool-Schemas aus dem Export, `.mcp.json` | AK-M1, AK-M2 |

### Übergabe (Stand nach S2 · 2026-11-28)
- **Stand:** S1 und S2 sind fertig und committet (`5f51e6c`). 139 automatisierte Tests: 138 grün, 1 übersprungen (UWP-Rechner liefert ohne
  Vordergrund keinen Inhalt). Testbefehle stehen in `CLAUDE.md`. Als Nächstes kommt **S3 Selektoren**: `Uix.Core` mit Parser, Formatter und
  Matcher, test-first gegen `FakeTree`.
- **Entscheidungen:** Kinder kommen per CacheRequest in einem UIA-Aufruf. Das 200-ms-Ziel ist ein Richtwert, der vom Provider abhängt (SPEC §8,
  Variante a). `tree.ancestors` schließt das Element selbst ein. Clients fangen nur `UixRpcException.Code`. Die Registry hält höchstens 4096
  Einträge, LRU.
- **Offen:** (1) Der UIA-Worker serialisiert. Hängt eine App, warten gleichzeitige Requests an andere Apps bis zum UIA-Timeout (5 s).
  Vorschlag für S8: ein Worker pro Zielprozess; das ändert Invariante 3 und braucht deshalb die Zustimmung des Users. (2) UWP-Pfad
  Frame-Host → App live verifizieren (manual-tests S2-14/15). (3) `elementId` wird für S3 auf `INode` aus `Uix.Core` umgestellt;
  `IElementService` bleibt als Grenze.
