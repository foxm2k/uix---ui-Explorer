# SPEC – Uix Phase 1 (MVP) & Phase 1.5 (MCP)
Status: v0.8 · 2026-12-02 · Basis für die Umsetzung (Phase 1 umgesetzt bis S8, Phase 1.5 in S9; Phase 2 in S10–S13 umgesetzt, spezifiziert in `docs/SPEC-PHASE2.md`; Phase 3 ab S14, spezifiziert in `docs/SPEC-PHASE3.md`)

## 1. Vision & Abgrenzung
Uix ist ein moderner UI-Explorer und Selector-Daemon. Er macht UI-Elemente beliebiger Desktop-Technologien
inspizierbar und über robuste, textuelle Selektoren adressierbar – für Menschen (Inspector-GUI),
Skripte (JSON-RPC) und KI-Agenten (MCP).

**Dauerhaft out of scope:** Test-Runner, RPA-Orchestrator, Workflow-Designer, Recorder als Ablaufformat (eigenes Ablauf-/Makroformat,
Persistenz von Aufnahmen, Replay im Daemon). Ab Phase 5 gibt es einen Aktions-Recorder nur als **Aufnahme + Code-Export** (Python,
C#, CLI; `docs/SPEC-PHASE5.md` §6): Ausgeführt wird der exportierte Code vom Nutzer selbst.

## 2. Zielgruppen
- Automatisierungs- und Testentwickler, die stabile Selektoren brauchen
- Skript-Clients (Python u. a.) über das offene Protokoll
- KI-Agenten über MCP (ab Phase 1.5) – inklusive Claude Code bei der Weiterentwicklung von Uix selbst

## 3. Umfang Phase 1
### Must
| ID | Feature |
|----|---------|
| F1 | Live-Picker: Hover-Tracking mit Overlay, Klick wählt (Klick wird geschluckt), `Esc` bricht ab. Gewählt wird das Element der Control View; reine Inhaltselemente (text/image ohne AutomationId) in klickbaren Controls (button, listitem, menuitem, …) werden zum Control hochgezogen. Bricht die Verbindung des startenden Clients ab, endet der Picker sofort (Hooks und Overlay weg). |
| F2 | Highlight-Overlay: einzelnes Element, Rechteck oder alle Treffer eines Selektors (max. 50), mit Label und Farbe; endet nach `durationMs` oder per `clear` |
| F3 | Visual Tree: lazy geladen, virtualisiert, Ansicht Control/Raw umschaltbar, gewähltes Element wird aufgeklappt und markiert, Textfilter |
| F4 | Property-Panel: alle UIA-Properties und unterstützten Patterns des Elements. Element-Properties heißen wie in UIA (`AutomationId`), Pattern-Properties tragen das Pattern als Präfix (`Toggle.ToggleState`); nicht unterstützte Properties fehlen. |
| F5 | Selektor-Generierung für das gewählte Element (§5.5) |
| F6 | Selektor-Editor: Syntax-Highlighting, Live-Diagnosen, Validate (Trefferzahl, Treffer pro Segment, Dauer), Highlight der Treffer, Kopieren |
| F7 | Daemon mit JSON-RPC über Named Pipe, `uix`-CLI (`daemon`, `pick`, `tree`, `validate`, `highlight`) |
| F8 | **Attribut-Panel:** zeigt die komplette Vorfahren-Kette des Ziel-Elements als Segmente. Pro Segment: Checkbox „Segment verwenden“, pro verfügbarem Attribut Checkbox, Operator-Auswahl und editierbarer Wert. Jede Änderung schreibt den Selektor-Text live um und stößt eine (entprellte) Validierung an (§5.6). |

### Should (beide in S8 umgesetzt)
- UIA2 als Alternative zu UIA3 (Daemon-Option `uix daemon --automation uia2`; derselbe Treiber über FlaUI.UIA2, `system.hello`
  meldet dann zusätzlich die Capability `uia2`)
- `F2`-Pause im Picker (3 s) für Hover-, Kontext- und Klickmenüs: Der Picker folgt der Maus 3 s lang nicht, das Overlay bleibt mit
  Countdown auf dem letzten Element, und Klicks erreichen die Ziel-App (z. B. um ein Menü zu öffnen). Danach geht das Picken an der
  aktuellen Mausposition weiter. `F2` und sein Key-Up werden geschluckt; erneutes `F2` startet die 3 s neu, `Esc` bricht auch während
  der Pause ab. Der startende Client bekommt `picker.paused`.

### Out of Scope Phase 1
Python-Paket, Aktionen (click/type/invoke), Treiber außer UIA, Remote-Zugriff,
UIA-Events/Auto-Refresh, Screenshots, elevated Ziele (nur Erkennung und Fehlermeldung), Persistenz von Selektor-Bibliotheken.
MCP folgt unmittelbar als Phase 1.5 (§7).

## 4. Akzeptanzkriterien Phase 1
- **AK1 Picker:** In allen Apps der Testmatrix (§10) folgt das Overlay dem Cursor, und zwar korrekt auf zwei Monitoren mit 100 % und 150 % DPI. Ein Klick wählt das Element aus, ohne dass die Ziel-App den Klick erhält. `Esc` hinterlässt keine Hooks und kein Overlay.
- **AK2 Tree:** Nach dem Pick ist der Pfad bis zum Element aufgeklappt und das Element selektiert. Das Umschalten Control/Raw lädt den Baum korrekt neu.
- **AK3 Generator:** Jeder generierte Selektor validiert mit `count == 1` für 100 % der Elemente mit AutomationId in den TestApps und für ≥ 90 % der sichtbaren interaktiven Elemente in der übrigen Testmatrix.
- **AK4 Editor:** Syntaxfehler werden mit Position innerhalb von ≤ 300 ms nach der Eingabe angezeigt. Validate zeigt die Trefferzahl und die Treffer pro Segment, Highlight markiert alle Treffer.
- **AK5 Robustheit:** Schließt sich die Ziel-App oder hängt sie, liefert der Daemon `ElementStale` bzw. `Timeout` und bleibt benutzbar.
- **AK6 Offenheit:** `tools/smoke.py` (nur Standardbibliothek) verbindet sich, ruft `system.hello` und `selector.validate` auf und gibt das Ergebnis aus.
- **AK7 Attribut-Panel:** Nach einem Pick entspricht der Panel-Zustand exakt dem generierten Selektor. Das Umschalten eines Attributs oder Segments aktualisiert den Text in ≤ 100 ms; die Validierung folgt automatisch. Wird ein Zwischensegment abgewählt, wird der Kombinator korrekt von `>` zu `>>`.

## 5. Selektor-Sprache v1
### 5.1 Grammatik
```
selector   := ['>>'] segment (combinator segment)*
combinator := '>'                      ; direktes Kind
            | '>>'                     ; beliebiger Nachfahre
segment    := [tech '::'] (role | '*') filters? nth?
tech       := ident                    ; reserviert für Phase 3, in v1 nur "uia"
role       := ident
filters    := '[' filter (',' filter)* ']'
filter     := key op string [' i']     ; ' i' = case-insensitive
key        := ident ('.' ident)*       ; Punkt-Namensräume reserviert (z. B. später "attr.data-testid")
op         := '=' | '!=' | '=~' (Regex, .NET) | '*=' (enthält) | '^=' (beginnt) | '$=' (endet)
                                       ; ab S11 zusätzlich '~=' (unscharf) mit optionalem Schwellwert: docs/SPEC-PHASE2.md §4.1/§4.2
                                       ; ab S12a räumliche Anker vor :nth, z. B. edit:right-of(text[name="Name:"]): docs/SPEC-PHASE2.md §4.3
nth        := ':nth(' int ')'          ; 1-basiert, in Dokumentreihenfolge innerhalb des Kontexts
ident      := [A-Za-z_][A-Za-z0-9_-]*
string     := '"' … '"'                ; Escapes: \" \\ (jeder andere Backslash bleibt wörtlich, z. B. "\d+")
```
- Ausgewertet wird ab dem Desktop. Ohne führendes `>>` matcht das erste Segment Top-Level-Fenster.
- Leerraum ist erlaubt um Kombinatoren, am Anfang/Ende und überall innerhalb von `[…]` und `:nth(…)` (vor dem Flag ` i` optional:
  `"x"i` ist gültig, kanonisch `"x" i`), sonst nicht:
  `window button` (Kombinator fehlt) und `window [aid="x"]` (Leerraum vor `[`) sind Syntaxfehler.
- Strings dürfen rohe Zeilenumbrüche enthalten. Nur `\"` und `\\` sind Escapes; andere Backslash-Folgen bleiben unverändert, damit
  Regex wie `"^Rechnung \d+$"` (§5.4) ohne Verdopplung geschrieben werden können. Der Formatter escaped einen Backslash nur vor
  `"`/`\` oder am Stringende.
- Der Parser bricht beim ersten Syntaxfehler ab (Diagnose `SyntaxError` mit Position und erwarteten Tokens).

### 5.2 Offene Bezeichner (Treiber-Neutralität)
- Der Parser in `Uix.Core` ist rein syntaktisch. `tech`, `role` und `key` landen als **Strings** im AST; es gibt dort keine UIA-Enums.
- Die Bedeutung liefert der zuständige Treiber: Er bildet `role` auf seine Rollen ab (UIA: ControlType) und kennt seine Keys.
- Semantische Prüfung (unbekannte Rolle → Warnung, unbekannter Key → Fehler, unbekannter `tech` → Fehler `UnsupportedTech`) erfolgt im Treiber und erscheint als Diagnose in `selector.parse`/`selector.validate`, nicht als Syntaxfehler.
- **UIA-Vokabular v1:**
  - Rollen = ControlType in Kleinbuchstaben: `window, pane, button, edit, document, text, list, listitem, tree, treeitem, menu, menuitem, tab, tabitem, checkbox, radiobutton, combobox, …`
  - Keys: `aid` (AutomationId), `name`, `class` (ClassName), `fw` (FrameworkId), `process` (Prozessname des Elements);
    ab S12a `labeledby` (Name des UIA-`LabeledBy`-Labels, nur bei Bedarf gelesen; Reihenfolge `aid, name, labeledby, class, fw, process`)
  - Rollen und Keys vergleicht der UIA-Treiber case-insensitiv; die kanonische Form ist kleingeschrieben.

### 5.3 Technologie-Präfix (reserviert für Phase 3)
- `tech::segment` wählt den Treiber für dieses Segment **und alle folgenden**, bis zum nächsten Präfix.
- Fehlt das Präfix, erbt das Segment den `tech` des vorherigen Segments; das erste Segment hat implizit `uia`.
- v1 akzeptiert ausschließlich `uia::` (gleichbedeutend mit „kein Präfix“). Der kanonische Formatter lässt redundante Präfixe weg.
- Damit bleiben alle v1-Selektoren in späteren Versionen gültig. Ausblick Phase 3: `window[process="chrome.exe"] >> cdp::button[name="OK"]` – die Treffer des letzten `uia`-Segments dienen dem `cdp`-Treiber als Host-Kontext. Diese Übergabe-Semantik wird erst in Phase 3 spezifiziert.

### 5.4 Beispiele
```
window[process="Uix.TestApp.Wpf.exe"] >> button[aid="SaveButton"]
window[process="notepad.exe", name$=" - Editor"] >> document
window[aid="MainForm"] > pane >> listitem[name=~"^Rechnung \d+$"]:nth(1)
uia::window[class="CabinetWClass"] >> treeitem[name="Dieser PC" i]
```

### 5.5 Semantik & Generierung
**Auswertung**
- Die Segmente werden von links nach rechts ausgewertet. Jedes Segment erzeugt eine Kandidatenmenge, die per RuntimeId dedupliziert
  wird; die Dokumentreihenfolge bleibt erhalten.
- Gesucht wird in der **Control View** (wie Baum und Picker): `>` = Control-View-Kinder, `>>` = alle Control-View-Nachfahren.
- Die Rolle und exakte, case-sensitive Filter (`=`) auf `aid/name/class/fw` werden als UIA-Conditions delegiert. Die Engine
  (`Uix.Core`) prüft danach Rolle und **alle** Filter selbst, die Semantik liegt damit an einer Stelle.
- Fehlende Attribute gelten als leerer String: `[aid=""]` trifft Elemente ohne AutomationId, `!=` trifft sie ebenfalls.
- Vergleiche sind ordinal; ` i` macht sie (auch Regex) case-insensitiv. Regex: .NET, `CultureInvariant`, **Match-Timeout 200 ms**.
  Überschreitet ein Regex den Timeout, gilt er für den Rest der Auswertung als „kein Treffer“ (eine Warnung `RegexTimeout`), damit
  ein teures Muster den Daemon nicht blockiert. Ein ungültiges Muster ist ein Fehler `InvalidRegex`; es wird dann nichts ausgewertet.
- `:nth(n)` wählt den n-ten Treffer **pro Kontext** (Treffer des vorigen Segments), in Dokumentreihenfolge.
- **Verschachtelte Kontexte (ab S8):** Liegen Kontexte ineinander (z. B. `>> pane >> button` mit Panes in Panes), durchsucht `>>` ohne
  `:nth` nur die äußeren; die Nachfahren der inneren sind darin schon enthalten (keine doppelte Suche). Die Kinder (`>`) innerer Kontexte
  werden an ihrer Dokumentposition im äußeren einsortiert. Die Treffer eines Segments sind damit streng dokumentgeordnet. Mit `:nth`
  gilt die Position weiter pro Kontext, auch für innere Kontexte. Ohne Verschachtelungsangabe des Treibers stehen die Treffer pro Kontext
  nacheinander.
- Verschwindet ein Kontext-Element während der Auswertung, liefert es keine Kandidaten (kein Fehler). Antwortet ein Teil des Baums nicht
  (hängende App: Fenster beantwortet `WM_NULL` nicht innerhalb von 250 ms, Worker des Prozesses hängt, UIA-Timeout), wird er übersprungen.
  Das ergibt eine Warnung `PartialResult`, aber keinen `Timeout` für den ganzen Selektor.
- Kanonische Form: Der Daemon formatiert Selektoren normalisiert (Reihenfolge der Keys `aid, name, class, fw, process`, danach weitere alphabetisch). `Uix.Core` ist der **einzige** Formatter – auch die GUI lässt Text nur über `selector.build` erzeugen.

**Generierung**
1. Kette der Vorfahren vom Element bis zum Top-Level-Fenster bilden (Control View).
2. Anker ist das Top-Level-Segment mit `process` plus dem ersten stabilen Wert aus `aid`, `class` (sonst `name`). Bei UWP gehört das
   Top-Level-Fenster `ApplicationFrameHost.exe`: Dann ist der Anker das App-Content-Fenster darunter (erstes Fenster eines anderen
   Prozesses), und das Rahmenfenster behält nur `class` (`window[class="ApplicationFrameWindow"] > window[class=…, process="CalculatorApp.exe"]`).
   Trifft der Anker mehrere Fenster (zwei Instanzen), kommt `name` (Titel) hinzu, wenn das die Treffer verringert.
3. Für das Zielsegment werden Attributmengen in dieser Reihenfolge geprüft: je ein Key (`aid` → `name` → `class`), nur `role`, dann
   Paare, dann alle drei. Die erste Menge, die das Element unter dem Anker eindeutig macht, gewinnt; weitere eindeutige Mengen werden
   Alternativen. Es werden nur **stabile** Werte verwendet, also nicht leer und nicht flüchtig. Als flüchtig gelten GUIDs, rein
   numerische Werte, Hex-Hashes mit Ziffern (`Button_3f9a2c7d`, WinForms-Klassen `…app.0.141b42a_r6_ad1`), lange Ziffernfolgen und
   Zufallstoken mit vielen Ziffer-/Buchstabenwechseln. Das Modell markiert solche Attribute mit `volatile`.
4. Zwischen-Segmente fallen weg. Ist das Ziel nur deshalb nicht eindeutig, weil der Anker mehrere Fenster trifft, das Ziel im
   eigenen Fenster aber eindeutig ist, bekommt nur der Anker (bei UWP auch der Rahmen) ein `:nth`. Sonst wird der nächstgelegene
   Vorfahre mit einem stabilen Key als Zwischenanker eingefügt. Keys, die mehr als 10 Kontexte treffen, werden dabei übersprungen.
5. Letzter Ausweg ist `:nth(n)` mit der selektivsten Menge (Position pro Kontext wie im Matcher); ist der Anker mehrdeutig, bekommt
   auch er (und bei UWP der Rahmen) ein `:nth`. Taucht das Ziel unter den Kandidaten gar nicht auf (kein Control-Element, Teilbaum
   antwortet nicht), wird keine Position erfunden; das Ergebnis ist dann `unique: false`.
6. Das Ergebnis wird immer validiert, mit einer vollen Auswertung, die beim zweiten Treffer abbricht. Die Antwort enthält `unique`,
   bis zu drei Alternativen und das zugehörige `SelectorModel` (§5.6).
- **Effizienz:** Gesucht wird nur unter dem Anker. Kandidaten einer Rolle werden pro Kontext **einmal** geholt (UIA: ein
  `FindAll`), und alle Attributmengen werden lokal bewertet. Es gibt keinen Desktop-Scan. Budget: `selector.generate` 5 s, beim Pick 3 s.
- Die Combinatoren folgen aus dem Modell: `>` zwischen direkt verwandten, verwendeten Segmenten, sonst `>>`. Gezählt und positioniert
  (`:nth`) wird mit genau dem Combinator, den der fertige Selektor nutzt.

### 5.6 Selector-Model (Grundlage des Attribut-Panels)
- Das `SelectorModel` beschreibt die **vollständige** Vorfahren-Kette eines Ziel-Elements: ein `ModelSegment` pro Vorfahre (Top-Level-Fenster → Ziel).
- Jedes Segment trägt `included`, `role`, optional `nth` und **alle** verfügbaren Kandidaten-Attribute des Elements mit `included`, `op`, `value` und `caseInsensitive`.
- `selector.build(model)` erzeugt daraus den kanonischen Text. Zwischen zwei aufeinanderfolgenden verwendeten Segmenten steht `>`, wenn sie direkt verwandt sind, sonst `>>`.
- **Panel → Text** ist immer live.
- **Text → Panel:** Editiert der User den Text frei, gilt das Panel als „entkoppelt“ (sichtbar markiert). „Neu verknüpfen“ ruft `selector.model { elementId, text }` auf: Das Modell wird für das (eindeutig) gematchte Element neu aufgebaut, und die Auswahl aus dem Text wird übernommen, soweit sich Segmente den Vorfahren zuordnen lassen (best effort). Nicht zuordenbare Teile werden als Diagnose gemeldet.
- **Zuordnung (ab S4):** Gesucht wird zuerst eine strikte Zuordnung von rechts nach links mit Backtracking:
  - Das letzte Segment ist das Element selbst.
  - Jedes Segment muss zu seinem Kettenelement passen (Rolle und alle Filter).
  - Vor `>` steht genau der Elternteil, vor `>>` ein beliebiger Vorfahre, wobei der nächstgelegene bevorzugt wird.
  - Ohne führendes `>>` ist das erste Segment das Top-Level-Element.

  Gibt es keine strikte Zuordnung, wird von rechts nach links nur über die Rolle zugeordnet. Das meldet die Warnung `LooseMapping`;
  passt schon das letzte Segment nicht zum Element, kommt stattdessen `TargetNotMapped`, weil das Panel dann ein anderes Element
  beschriebe. Werte, Operatoren, ` i` und `:nth` kommen aus dem Text, auch wenn sie nicht zum Element passen. Nicht zuordenbare
  Segmente ergeben `UnmappedSegment`, ein zweiter Filter auf denselben Key ergibt `UnmappedFilter` (beides Warnungen, ein Attribut
  pro Key im Panel). Filter auf Keys, die dem Element fehlen (z. B. `[aid=""]`), werden als zusätzliches Attribut übernommen.
  Syntax- oder semantische Fehler im Text (z. B. `InvalidRegex`) werden als Diagnosen gemeldet; das Modell kommt dann ohne Auswahl.
  „Das gematchte Element“ ist das per `elementId` übergebene: Der Text wird strukturell auf dessen Kette abgebildet, nicht neu
  ausgewertet. Die Zuordnung ist polynomiell (Memoisierung), auch bei feindlich langen `>> *`-Ketten.
- `selector.build` liefert für ein Modell ohne verwendetes Segment `text: ""` und die Diagnose `EmptyModel`. Diagnosen (z. B.
  `UnknownKey`, ein ungültiger Regex oder eine Rolle, die kein Bezeichner ist) beziehen sich auf Positionen im gelieferten Text.
  Ist der Text länger als 8192 Zeichen, kommt der Fehler `SelectorTooLong` (`selector.validate` würde ihn ablehnen).

## 6. Protokoll v1
### 6.1 Transport
- JSON-RPC 2.0 als **NDJSON** (eine Nachricht pro Zeile, UTF-8, keine eingebetteten Zeilenumbrüche) über `\\.\pipe\uix.v1.<sessionId>`, ACL nur für den aktuellen Benutzer.
- Serverseitig StreamJsonRpc mit `NewLineDelimitedMessageHandler` + `SystemTextJsonFormatter`.
- Discovery über `%LOCALAPPDATA%\Uix\daemon.json` (`pipe`, `pid`, `protocolVersion`, `serverVersion`, `startedAt`). Clients starten den Daemon bei Bedarf selbst (`uix daemon --background`, immer UIA3; `--automation uia2` nur beim manuellen Start). Pro Sitzung läuft genau eine Instanz (benanntes Kernel-Objekt `Local\Uix.Daemon.v1`; ein zweiter Start endet mit Exit-Code 3).
- Lange Requests lassen sich mit `$/cancelRequest` abbrechen. Endet die Verbindung eines Clients, bricht der Daemon dessen laufende
  Requests ab (ab S9; vorher liefen sie bis zu ihrem eigenen Timeout weiter).

### 6.2 DTO-Regeln
- Flache Objekte. Keine Unions/`oneOf`, keine Polymorphie, kein freies `object`, keine Tupel-Arrays.
- Alternativen sind optionale Felder; „genau eins gesetzt“ prüft der Server und antwortet sonst mit `InvalidParams` (-32602).
- Enums sind String-Enums. Feldnamen sind camelCase.
- Grund: `JsonSchemaExporter` → `json-schema-to-typescript` und MCP-`inputSchema` bleiben sauber und identisch zum Wire-Format.

### 6.3 Typen
```
Rect            { x: int, y: int, width: int, height: int }                     // physische Pixel
NodeSummary     { elementId, tech, role, name?, aid?, class?, fw?, pid, process?, rect?: Rect,
                  isOffscreen: bool, hasChildren?: bool,                        // hasChildren fehlt = unbekannt
                  alternateTechs?: string[] }                                   // ab S14: weitere Treiber am Andockpunkt (SPEC-PHASE3 §3.4)
Property        { name, value?: string, valueType: PropertyValueType }          // value = Anzeige-String (fehlt bei leerem Wert;
                                                                                // rect als "x,y,width,height", Enums als Name)
PropertyValueType = "string" | "bool" | "int" | "double" | "rect" | "enum" | "other"
HighlightTarget { elementId?: string, rect?: Rect }                             // genau eins
SegmentResult   { index: int, text: string, candidates: int, anchors?: AnchorResult[] }   // anchors ab S12a, nur bei Ankern
AnchorResult    { index: int, text: string, candidates: int }                   // pro Anker-Pseudo: gefundene Anker (Summe über die Kontexte)
Diagnostic      { severity: "error" | "warning", code: string, message: string, start: int, end: int }   // UTF-16-Offsets, end exklusiv
                // code: SyntaxError | UnknownRole (warning) | UnknownKey | UnsupportedTech | InvalidRegex
                //       | RegexTimeout (warning) | PartialResult (warning) | FuzzyLooksLikeRegex (warning, ab S11)
                //       | AmbiguousAnchor | AnchorNotFound | MissingBounds (je warning, ab S12a)
                //       | TechUnavailable (error) | NoForeignContent (warning) (ab S14, SPEC-PHASE3 §4.2)
FilterOp        = "eq" | "ne" | "regex" | "contains" | "prefix" | "suffix" | "fuzzy" (ab S11, `~=`) | "exists" (ab S14, `[key]`, value "")
DriverStatus    { tech, state: "ready" | "unavailable" | "disabled", detail? }  // ab S14
ModelAttribute  { key, op: FilterOp, value, included: bool, caseInsensitive: bool, volatile?: bool,    // volatile: Generator meidet den Wert
                  threshold?: double }                                          // ab S11, nur bei "fuzzy": 0 < t ≤ 1, fehlt = 0.8
ModelSegment    { elementId, included: bool, tech, role, nth?: int, attributes: ModelAttribute[], anchors?: ModelAnchor[] }   // anchors ab S12a
ModelAnchor     { relation: SpatialRelation, selector: string, maxDistance?: int, included: bool, elementId? }   // selector = relativer Anker-Text
SpatialRelation = "rightOf" | "leftOf" | "above" | "below" | "near"            // ab S12a
SelectorModel   { segments: ModelSegment[] }                                    // Top-Level → Ziel
TreeView        = "control" | "raw" | "content"                                 // Default "control"
```

### 6.4 Methoden
| Methode | Params | Result |
|---|---|---|
| `system.hello` | `{ client, protocolVersion: int }` | `{ serverVersion, protocolVersion: int, drivers: string[], capabilities: string[], driverStatus?: DriverStatus[], actionPolicy?: ActionPolicyInfo }` (ab S14: `drivers` = bereite Treiber, `driverStatus` = alle mit Zustand; ab S19: `actionPolicy { enabled, processes, modes, techs, sensitiveInput }`) |
| `system.shutdown` | `{}` | `{}` (Daemon beendet sich kurz nach der Antwort; ein aktiver Picker meldet `cancelled` mit `reason: "shutdown"`) |
| `tree.roots` | `{ view? }` | `{ nodes: NodeSummary[] }` (eine Wurzel pro Treiber; UIA: der Desktop) |
| `tree.children` | `{ elementId, view?, offset? = 0, limit? = 1000 }` (`limit` 1–5000) | `{ nodes: NodeSummary[], total: int }` (`total` = alle Kinder der View) |
| `tree.ancestors` | `{ elementId, view? }` | `{ nodes: NodeSummary[] }` (Pfad Desktop → … → Element, **einschließlich** des Elements) |
| `element.properties` | `{ elementId }` | `{ properties: Property[], patterns: string[] }` |
| `element.fromPoint` | `{ x, y, tech? }` (physische Pixel; `tech` ab S14: nur Elemente dieses Treibers, unbekannt/nicht bereit → `UnsupportedTech`) | `{ node: NodeSummary }` (Control View wie beim Picker; kein Element → `NotFound`; ohne `tech` gewinnt ein `primary`-Claim, sonst UIA, SPEC-PHASE3 §3.5) |
| `element.screenshot` (ab S10) | `{ elementId?, rect?, padding? = 0 (0–500), maxDimension? (16–8192) }` (genau eins von `elementId`/`rect`) | `{ mimeType: "image/png", data (base64), width, height, rect (aufgenommen), scale, occluded? }` (Details: `docs/SPEC-PHASE2.md` §3) |
| `picker.start` | `{ tech? }` (ab S14: bevorzugter Treiber mit UIA-Fallback; unbekannt/nicht bereit → `UnsupportedTech`) | `{}` |
| `picker.cancel` | `{}` | `{}` |
| `highlight.show` | `{ targets: HighlightTarget[] (1–50), color? = "#0091FF", label?, durationMs? = 3000 (1–60000) }` | `{ highlightId }` (`"h:<n>"`) |
| `highlight.clear` | `{ highlightId? }` | `{}` (ohne Id: alles; mit veralteter Id: nichts) |
| `selector.parse` | `{ text }` (≤ 8192 Zeichen) | `{ ok: bool, canonical?, diagnostics: Diagnostic[] }` (Syntaxfehler als Diagnose, kein RPC-Fehler) |
| `selector.validate` | `{ text, timeoutMs? = 5000 (1–60000), maxResults? = 100 (1–1000), highlight? = false }` | `{ count, truncated, durationMs, segments: SegmentResult[], matches: NodeSummary[], diagnostics: Diagnostic[], highlightId? }` |
| `selector.generate` | `{ elementId }` | `{ text, unique: bool, alternatives: string[] (≤ 3), model: SelectorModel }` (Desktop-Wurzel → `InvalidParams`, > 5 s → `Timeout`) |
| `selector.model` | `{ elementId, text? }` | `{ model: SelectorModel, diagnostics: Diagnostic[] }` (ohne `text`: die generierte Auswahl) |
| `selector.build` | `{ model: SelectorModel }` (≤ 256 Segmente, `nth` ≥ 1, bei `fuzzy` `threshold` 0 < t ≤ 1 mit ≤ 3 Nachkommastellen, sonst ignoriert; Anker mit `selector` und `maxDistance` ≥ 1) | `{ text, diagnostics: Diagnostic[] }` (`elementId` der Segmente wird hier nicht geprüft; ein nicht parsebarer Anker-Text ergibt eine Diagnose mit Position im Gesamttext) |
| `selector.anchor` (ab S12a) | `{ elementId, anchorElementId, contextElementId? }` | `{ anchor: ModelAnchor, unique: bool, diagnostics }` (Relation in der Reihenfolge right-of, below, left-of, above, near; ohne Rechteck/offscreen, Container oder Anker außerhalb des Kontexts → `InvalidParams`; Details: `docs/SPEC-PHASE2.md` §6) |
| `action.click` (ab S19) | `ClickParams` = gemeinsam `{ elementId? \| selector?, timeoutMs? (0–60000), mode?: "auto"\|"semantic"\|"hardware", dryRun?, processScope?: string[] }` + `{ button?: "left"\|"right"\|"middle", clickCount? (1–2), modifiers?: string[], offset?: Point }` | `ActionResult { executed, dryRun, target: NodeSummary, mode, method, waitedMs, checks: ActionCheck[], verified?, dispatched?, policy?, warnings: string[] }` |
| `action.type` (ab S19) | gemeinsam + `{ text (1–65536), replace? = true, sensitive? = false }` | `ActionResult` (der Text erscheint nie in Ergebnis, Fehlern oder Logs) |
| `action.sendKeys` (ab S19) | gemeinsam + `{ keys (≤ 256, Grammatik SPEC-PHASE4 §5.4) }` | `ActionResult` |
| `action.invoke` (ab S19) | gemeinsam (`mode: hardware` → `InvalidParams`) | `ActionResult` |
| `action.select` (ab S19) | gemeinsam + `{ itemText? \| itemNth? (≥ 1), additive? = false }` | `ActionResult` |
| `action.focus` (ab S19) | gemeinsam (`mode: hardware` → `InvalidParams`) | `ActionResult` (Details aller Aktionen, Sicherheitsmodell und `dryRun`: `docs/SPEC-PHASE4.md` §3–§7) |
| `tree.watch` (ab S24) | `{ add?: string[], remove?: string[], view? }` (je ≤ 200 Einträge; ≤ 200 beobachtete Elemente pro Verbindung, 1000 pro Daemon) | `{ watched: int, rejected?: { elementId, reason: "stale" \| "limit" \| "unsupported" }[] }` (kehrt zurück, wenn die neuen Knoten erfasst sind; Details: `docs/SPEC-PHASE5.md` §3) |
| `tree.unwatch` (ab S24) | `{}` | `{}` (leert das Watch-Set der Verbindung) |
| `page.snapshot` (ab S26) | `{ elementId?, selector?, maxNodes? = 300 (1–2000), maxChars? = 12000 (1000–100000), includeOffscreen?, includeOcr? }` (genau eins von `elementId`/`selector`; ein Selektor muss genau ein Element treffen, sonst `InvalidParams` mit der Trefferzahl) | `{ text, nodes: SnapshotNode[], total, truncated, durationMs, diagnostics }` – `SnapshotNode { elementId?, depth, tech, role, name?, value?, states?, rect? }`; `elementId` nur für interaktive Knoten und die Wurzel, sofort in `action.*`/`dryRun` nutzbar; Werte sensibler Felder nie; Budget 5 s (`Timeout`), hängende Teile → Warnung `PartialResult` (Details: `docs/SPEC-PHASE5.md` §5) |
| `page.annotatedScreenshot` (ab S26) | `{ elementId?, selector?, padding?, maxDimension?, maxMarks? = 50 (1–200), includeOcr? }` | wie `element.screenshot` plus `marks: ScreenshotMark[] { label, elementId, tech, role, name?, rect, imageRect }` und `truncated`; Marke `N` = Element `e:N`, nur sichtbare, nicht verdeckte interaktive Elemente, größte zuerst (Fehler wie `element.screenshot`, u. a. `NotCapturable`) |
| `recorder.start` (ab S27) | `{ preferTech? }` | `{}` – Aufnahme für diese Verbindung (globale Hooks, die nichts schlucken und injizierte Eingaben ignorieren; Overlay `● REC`); `PickerBusy` (-32005) während eines Picks, einer ausgeführten Aktion oder einer anderen Aufnahme; `UnsupportedTech` bei unbekanntem `preferTech` (Details: `docs/SPEC-PHASE5.md` §6) |
| `recorder.pause` / `recorder.resume` (ab S27) | `{}` | `{}` – Hooks aus bzw. wieder ein; das Feld, in das getippt wurde, wird vorher abgeschlossen; nur die startende Verbindung (sonst `InvalidParams`) |
| `recorder.stop` (ab S27) | `{}` | `{ steps: RecordedStep[] }` – `RecordedStep { id, kind: "click" \| "doubleClick" \| "rightClick" \| "type" \| "sendKeys", selector?, unique?, unverified?, alternatives?, elementId?, target?: NodeSummary, text?, replace?, redacted?, redactedReason?, incomplete?, keys?, button?, modifiers?, offset?, warnings: string[] }`; wartet höchstens 5 s auf offene Selektoren; nur die startende Verbindung |
| `code.export` (ab S27) | `{ steps: RecordedStep[] (≤ 2000), language: "python" \| "csharp" \| "cli", timeoutMs? (0–60000) }` | `{ code, warnings: string[] }` – zustandslos; redigierte Schritte lesen ihr Geheimnis aus `UIX_SECRET_n`; der Text der Schritte erscheint nie im Log |

**Notifications (Server → Client, nur an den Client, der `picker.start` aufgerufen hat):** `picker.hover { node }`, `picker.picked { node, ancestors: NodeSummary[], selector?, unique?, model? }` (`ancestors` = Control-View-Pfad wie `tree.ancestors`, leer, wenn er nicht ermittelbar war; `selector`/`unique`/`model` wie `selector.generate`, fehlen, wenn die Generierung scheitert; Pfad und Selektor teilen sich ein Budget von 3 s, danach kommt der Pick ohne sie – er gilt trotzdem), `picker.cancelled { reason: "user" | "request" | "shutdown" }`, `picker.paused { durationMs: int }` (ab S8: `F2`, §3; danach folgt wieder `picker.hover`, sobald ein Element unter der Maus liegt)

**Notification `tree.changed` (ab S24, nur an die Verbindung, die beobachtet):** `{ changes: { elementId, kind: "children" | "updated" | "removed", node? }[], resync? }` – `children` = Kinderliste geändert, `updated` = eigene Zusammenfassung (in `node`), `removed` = Element weg, `resync: true` = alle beobachteten Knoten neu laden. Pro Verbindung ist höchstens eine Notification unterwegs; was währenddessen anfällt, kommt zusammengefasst in der nächsten (ein Rückstau über 1000 Änderungen wird zu `resync`). Das Verbindungsende leert das Watch-Set.

**Notifications des Recorders (ab S27, nur an die Verbindung, die `recorder.start` aufgerufen hat, in Reihenfolge):** `recorder.step { step }` (neuer Schritt, der Selektor folgt meist erst), `recorder.stepUpdated { step }` (ersetzt den Schritt gleicher `id`: Selektor fertig, Doppelklick, Warnung), `recorder.state { state: "recording" \| "paused" \| "stopped", reason? }`. Getippter Text steht nur in diesen Notifications und in `recorder.stop`; sensible, geschützte, höher privilegierte und nicht einstufbare Ziele ergeben `type { redacted: true, redactedReason }` ohne Text. Das Verbindungsende beendet die Aufnahme sofort (Hooks aus, ohne weitere Notifications).

Parameterlose Methoden akzeptieren `{}` oder fehlende `params`. `picker.cancel` darf jeder Client aufrufen.

**Selektoren und Highlight (ab S3):**
- `selector.validate`: Ein Syntaxfehler ergibt den Fehler `SelectorSyntax` (-32001, `data: { start, end, expected: string[] }`).
  Semantische Fehler (`UnknownKey`, `UnsupportedTech`, `InvalidRegex`) ergeben ein Ergebnis mit `count: 0` und Diagnosen; ausgewertet
  wird dann nichts. Warnungen kommen mit den Treffern. `count` ist immer die volle Trefferzahl, `matches` enthält die ersten
  `maxResults` (`truncated`: es gibt mehr). `segments[i].candidates` = deduplizierte Treffer nach Segment i. Überschreitet die
  Auswertung `timeoutMs`, kommt `Timeout`. `highlight: true` markiert die ersten 50 Treffer (Standardfarbe, 3 s) und liefert `highlightId`.
- `highlight.show`: Es gibt genau **ein** aktives Highlight, getrennt vom Picker-Overlay; ein neues ersetzt das alte. Es endet nach
  `durationMs` oder per `highlight.clear` und ist nicht an die Client-Verbindung gebunden (ein kurzer CLI-Aufruf darf es stehen lassen).
  Element-Ziele erscheinen mit ihrem aktuellen Rechteck (Label standardmäßig `role · name`). Elemente ohne Rechteck oder mit
  `isOffscreen` werden übersprungen (auch bei `selector.validate { highlight: true }`).
  Rechteck-Ziele haben nur mit `label` ein Label. Unbekannte oder veraltete `elementId` → `ElementStale`. `InvalidParams` bei:
  `color` nicht `#RRGGBB`, 0 oder mehr als 50 Ziele, Ziel ohne oder mit beiden Feldern, Rechteck mit Breite/Höhe ≤ 0.
- `UnsupportedTech` (-32007) als RPC-Fehler ab S14 nur bei `element.fromPoint { tech }` und `picker.start { tech }`; in Selektoren
  erscheint ein unbekannter oder nicht erlaubter `tech` weiter als Diagnose gleichen Namens (SPEC-PHASE3 §4.2).

**Fehlercodes:** `-32602 InvalidParams` · `-32001 SelectorSyntax` (data: `start`, `end`, `expected`) · `-32002 ElementStale` · `-32003 Timeout` · `-32004 AccessDenied` · `-32005 PickerBusy` · `-32006 NotFound` · `-32007 UnsupportedTech` · `-32008 NotCapturable` (ab S10: `element.screenshot` ohne sichtbaren Bereich) · ab S19 nur von `action.*`: `-32009 ActionsDisabled` · `-32010 ActionDenied` · `-32011 NotActionable` · `-32012 ActionFailed` (data: `ActionErrorData { reason, count?, waitedMs?, process?, unmet?, partial?, matches? }`, SPEC-PHASE4 §4.4)

**Fehlersemantik:**
- `InvalidParams`: fehlende Pflichtfelder, `null` für Pflichtfelder, unbekannte Enum-Werte, Zahlen als String, `elementId` nicht im Format `e:<n>`, `offset`/`limit` außerhalb des Bereichs.
- `ElementStale`: Das Element existiert nicht mehr, oder die `elementId` ist unbekannt bzw. abgelaufen (Ids werden nie wiederverwendet; die Registry hält höchstens 4096 Elemente und verdrängt die am längsten unbenutzten). Ein veraltetes Element wird sofort aus der Registry entfernt.
- `Timeout`: Die Ziel-App antwortet nicht (UIA-Transaktions-Timeout 5 s oder Watchdog). Andere Apps bleiben abfragbar, auch gleichzeitig:
  Jeder Zielprozess hat einen eigenen UIA-Worker (ab S8).
- `AccessDenied`: `tree.children` auf ein Element eines Prozesses mit höherer Integritätsstufe (UIPI, z. B. „als Administrator“ gestartet); die Meldung enthält den Hinweis, den Daemon erhöht zu starten.

`system.hello` meldet ab S2 die Capabilities `picker`, `tree` und `properties`, ab S3 zusätzlich `selectors` und `highlight`, ab S4 `generator`,
ab S8 `pause` (`picker.paused`), ab S10 `screenshot` (`element.screenshot`), ab S11 `fuzzy` (Operator `~=`, `FilterOp.fuzzy`), ab S12a
`spatial` (Anker-Pseudos, `labeledby`, `selector.anchor`), ab S14 `multitech` (`tech::`-Wechsel, `attr.*`, `[key]`, Stitching, `driverStatus`;
`docs/SPEC-PHASE3.md`), ab S19 `actions` (`action.*`; `dryRun` immer, Ausführen nur mit `actionPolicy.enabled`,
`docs/SPEC-PHASE4.md`), ab S24 `treeWatch` (`tree.watch`/`tree.unwatch`/`tree.changed`, `docs/SPEC-PHASE5.md` §3), ab S26 `snapshot`
(`page.snapshot`/`page.annotatedScreenshot`, `docs/SPEC-PHASE5.md` §5), ab S27 `recorder` (`recorder.*`, `code.export`,
`docs/SPEC-PHASE5.md` §6) und mit
`--automation uia2` außerdem `uia2`.

## 7. Phase 1.5 – MCP-Server (umgesetzt in S9)
### 7.1 Umfang
- `uix mcp` ist ein MCP-Server über stdio, gebaut mit dem offiziellen C#-MCP-SDK (NuGet `ModelContextProtocol.Core` 2.4.0, Apache-2.0;
  nur die Low-Level-Server-API ohne Hosting, damit die Tool-Schemas direkt aus dem Protokoll-Export kommen).
- Er ist ein **Proxy** zum Daemon über die Pipe (`Uix.Client`) und startet ihn bei Bedarf. Engine, Overlay und Picker bleiben im Daemon;
  `elementId`s sind dieselben wie im Protokoll. Verbunden wird erst beim ersten Tool-Aufruf; `initialize` und `tools/list` brauchen
  keinen Daemon.
- Registrierung im Repo über `.mcp.json` (`artifacts/mcp/uix.exe mcp`), damit Claude Code den Server bei der Weiterentwicklung nutzt.
  `artifacts/mcp/` ist ein Spiegel der Debug-Ausgabe von `Uix.Cli`, den der Build aktualisiert, solange ihn kein Prozess benutzt: Der
  MCP-Host hält `uix mcp` (und den davon gestarteten Daemon) die ganze Sitzung offen, und aus `artifacts/bin` gestartet würde das jeden
  Build an gesperrten Dateien scheitern lassen.
- Optionen: `--verbose` (Debug-Log), `--no-autostart`, `--pipe NAME` (Tests; schließt den Autostart aus).

### 7.2 Tools (read-only plus Highlight und interaktiver Pick)
| Tool | entspricht | MCP-Standard (Protokoll) |
|---|---|---|
| `uix_tree_roots`, `uix_tree_children`, `uix_tree_ancestors` | `tree.*` | `limit` 50, höchstens 500 (1000 / 5000) |
| `uix_element_properties`, `uix_element_from_point` | `element.*` | |
| `uix_selector_validate`, `uix_selector_generate`, `uix_selector_build` | `selector.*` | `maxResults` 20, höchstens 200 (100 / 1000) |
| `uix_highlight`, `uix_highlight_clear` | `highlight.*` | |
| `uix_element_screenshot` (ab S10) | `element.screenshot` | `maxDimension` 1568, höchstens 4096 (keiner / 8192); Ergebnis `ImageContent` + Text, `structuredContent` ohne `data` (`docs/SPEC-PHASE2.md` §3.4) |
| `uix_pick` | `picker.start` + wartet auf `picked`/`cancelled` | `timeoutMs` 60000 (1000–300000), danach `picker.cancel` |
| `uix_page_snapshot` (ab S26) | `page.snapshot` | `maxNodes` 150, höchstens 500 (300 / 2000); `maxChars` 8000 (12000); Ergebnis der Text, `structuredContent` ohne `text` |
| `uix_annotated_screenshot` (ab S26) | `page.annotatedScreenshot` | `maxDimension` 1568, höchstens 4096; `maxMarks` 40, höchstens 100 (50 / 200); Ergebnis `ImageContent` + Legende (`42 → e:42 button "Speichern"`), `structuredContent` ohne `data` |

Ohne `--allow-actions` sind das 14 Lese-Tools in dieser Reihenfolge (die ersten 12 byte-gleich zu Phase 3, Snapshot
`tests/Uix.Mcp.Tests/Snapshots/*.phase5.json`); die Aktions-Tools folgen nur mit Freischaltung danach (`docs/SPEC-PHASE4.md` §9).

- **Schemas:** `inputSchema` ist `ProtocolSchema.BuildInputSchema` des Params-DTOs der Methode (derselbe Exporter wie
  `protocol/schema`, verschachtelte DTOs inline statt `$ref`), ergänzt um `additionalProperties: false` und um `description`, `default`,
  `minimum`, `maximum` der MCP-Schicht. Die Form selbst wird nicht verändert; ein Contract-Test prüft genau das. Einziges MCP-eigenes
  DTO ist `PickToolParams { timeoutMs? }`. Kein `outputSchema` (die Ergebnisform ist das dokumentierte Protokoll-Result).
- **Argumente** werden mit den Regeln von `UixJson` in das Params-DTO deserialisiert (unbekannte Argumente werden abgelehnt) und
  unverändert an den Daemon geschickt, bis auf die kleineren Standardwerte oben. Werte außerhalb der MCP-Grenzen und ungültige Argumente
  ergeben ein Tool-Ergebnis mit `isError: true`, damit das Modell sich korrigieren kann (geprüft werden u. a. `limit`, `offset`,
  `maxResults`, `timeoutMs` und `durationMs`); ein unbekanntes Tool ergibt -32602. Unerwartete Ausnahmen werden ebenfalls zu
  `isError: true` mit Typ und Meldung.
- **Ergebnisse:** ein Text-Content für das Modell plus `structuredContent` = das Protokoll-Result (bei `uix_pick` die
  `picker.picked`-Notification). Der Text ist für sich vollständig (MCP-Hosts reichen nicht zwingend `structuredContent` weiter):
  eine Zeile pro Element (`e:42 button "OK" aid="OkButton" class="Button" rect=x,y,w,h notepad.exe pid=1234`, dazu `offscreen` bzw.
  `children`, wenn zutreffend; Namen auf 80 und Property-Werte auf 200 Zeichen gekürzt), dazu Zähler und Hinweise (`70 more: call uix_tree_children again with offset=50.`,
  `First 20 of 312 matches`, Kandidaten pro Segment, „No match: the first segment with 0 candidates …“).
- **Fehler:** Protokollfehler werden zu `isError: true` mit Code-Name und nächstem Schritt (`ElementStale: … look it up again`,
  `Timeout: … retry later`, `PickerBusy`, `AccessDenied` mit Hinweis). `SelectorSyntax` liefert die Diagnosen von `selector.parse` mit
  Position, einer Caret-Zeile unter dem Selektor und der Kurzreferenz der Syntax (ab S11 mit `~=` und Schwellwert, ab S12a mit
  `labeledby` und den Anker-Pseudos; `uix_selector_validate` zeigt die Anker-Zählung pro Segment). Semantische Fehler (`UnknownKey`, `InvalidRegex`, …)
  ergeben das normale Validate-Ergebnis mit `isError: true`.
- **Annotations:** `readOnlyHint: true` für alle Tools außer `uix_pick` (auch `uix_element_screenshot` und die Seiten-Tools) (Highlights verändern keine App); `destructiveHint: false`,
  `openWorldHint: false`. Die `instructions` von `initialize` erklären Ablauf, `elementId`s und Grenzen (< 4096 Zeichen).
- **`uix_pick`:** höchstens ein Pick gleichzeitig. Abbruch durch den User (`Esc`), Timeout und `picker.cancel` anderer Clients ergeben
  `isError: true` mit Klartext; bei Timeout oder Abbruch des Tool-Aufrufs schickt der Server `picker.cancel`.

### 7.3 Lebenszyklus und stdout
- **stdout** trägt ausschließlich MCP-Nachrichten (NDJSON, UTF-8 ohne BOM, LF). Alle Logs gehen mit Präfix `uix mcp:` auf stderr,
  auch die Autostart-Meldung (`starting daemon (…)`); `Console.Out` wird zusätzlich auf stderr umgelenkt.
- **stdin-EOF** bricht alle laufenden Tool-Aufrufe ab (das SDK allein würde auf sie warten), schließt die Daemon-Pipe und beendet den
  Prozess mit Exit 0; gemessen 13–35 ms, auch während eines Picks, eines Aufrufs an eine hängende App und gegenüber einem Daemon, der
  gar nicht antwortet (die Pipe wird sofort geschlossen, ohne auf Antworten zu warten). Der Daemon beendet daraufhin
  den Picker (Invariante 4a) und bricht die Requests der Verbindung ab (§6.1). Claude Code beendet den Prozessbaum 300 ms nach dem
  Schließen von stdin. Der Daemon selbst ist geteilt und läuft weiter (wie nach jedem CLI-Aufruf).
- **Daemon-Verlust:** Bricht die Verbindung ab (Daemon gestoppt oder abgestürzt), bekommen die gerade laufenden Aufrufe – oder, wenn
  keiner lief, der nächste Aufruf – `isError: true` mit „The Uix daemon has stopped (connection lost) …“: Ein neuer Daemon vergibt
  wieder `e:1`, alte Ids könnten also still ein anderes Element meinen. Der Aufruf danach verbindet neu (mit Autostart).
- **Budget:** Jeder Aufruf hat ein clientseitiges Budget inklusive Verbinden und Autostart: 30 s, bei `uix_selector_validate`,
  `uix_selector_generate` und `uix_pick` mindestens die erwartete Dauer (`timeoutMs` bzw. 5 s) + 20 s. Danach kommt
  „The Uix daemon did not answer within N s“ – auch wenn der Daemon gar nicht antwortet (der Client wartet nicht auf die Antwort
  auf `$/cancelRequest`).

### 7.4 Akzeptanzkriterien Phase 1.5
- **AK-M1:** Claude Code findet über MCP einen Button der TestApp per Selektor, highlightet ihn und erzeugt für ein vom User gepicktes Element einen eindeutigen Selektor.
- **AK-M2:** Läuft kein Daemon, startet `uix mcp` ihn transparent. Beendet sich der Daemon, meldet das Tool einen klaren Fehler statt zu hängen.

## 8. Nicht-funktionale Anforderungen
Abgesichert durch Desktop-Tests (`NfrDesktopTests`, `CliNfrDesktopTests`, `UiaTreeDesktopTests`, `UiaWorkerLaneDesktopTests`); gemessen am
2026-11-29: Overlay-Update p95 35 ms, Daemon-Start ~310 ms, Leerlauf 69 MB Working Set.
- Overlay-Update ≤ 50 ms (p95) nachdem die Maus stillsteht (TestApps)
- `tree.children` ≤ 200 ms bei ≤ 500 Kindern – Richtwert, der von der Ziel-App abhängt: Uix holt alle Kinder in einem gecachten UIA-Aufruf,
  die Dauer bestimmt dann der Provider (gemessen: WPF-ListBox mit 500 Einträgen ~220 ms, davon Uix < 5 %). Abgesichert wird, dass Uix höchstens
  25 % + 15 ms über dem nackten UIA-Aufruf liegt.
- Daemon-Start ≤ 1 s (Prozessstart, bis `system.hello` antwortet); RAM des Daemons < 150 MB im Leerlauf (Working Set)
- Eine hängende Ziel-App blockiert weder Anfragen an andere Apps noch desktopweite `>>`-Suchen (ab S8)
- Kein Absturz durch Ziel-Apps; alle UIA-Fehler werden auf Protokollfehler abgebildet
- Plattform: Windows 11 23H2+ (x64; ARM64 als Best Effort), .NET 10 LTS

## 9. Definition of Done
**Phase 1:** Alle Must-Features umgesetzt. AK1–AK7 sind erfüllt. Unit- und Contract-Tests sind grün, die Desktop-Tests
lokal grün. Die Checkliste `docs/manual-tests.md` ist abgehakt. SPEC und ARCHITECTURE entsprechen dem Code.

**Phase 1.5:** AK-M1 und AK-M2 erfüllt, `.mcp.json` eingecheckt, Tool-Schemas aus dem Export generiert.

## 10. Testmatrix
Uix.TestApp.Wpf, Uix.TestApp.WinForms, Notepad, Rechner (UWP), Datei-Explorer, Edge (UIA-Ebene)
– jeweils auf zwei Monitoren mit 100 % und 150 % DPI.

## 11. Roadmap (unverbindlich)
- **Phase 2 (umgesetzt, verbindlich spezifiziert in `docs/SPEC-PHASE2.md`; Übernahme in dieses Dokument nach dem Endtest):** Element-Screenshots (S10), Fuzzy-Match `~=` (S11), räumliche Anker
  und `labeledby` (S12a/S12b), Python-Client-Paket `uix-client` (S13)
- **Später (aus Phase 2 verschoben, in Phase 5 eingeplant):** UIA-Events für Auto-Refresh
- **Phase 3:** Weitere Treiber (MSAA/IA2, Java Access Bridge, Chromium/CDP, SAP GUI Scripting), Technologie-Wechsel per `tech::` (§5.3)
- **Phase 4 (umgesetzt, verbindlich spezifiziert in `docs/SPEC-PHASE4.md`):** Aktions-API (click/type/sendKeys/invoke/select/focus) mit
  Auto-Waiting und Default-Deny-Sicherheitsmodell (S19–S23)
- **Phase 5 (umgesetzt, verbindlich spezifiziert in `docs/SPEC-PHASE5.md`; Übernahme in dieses Dokument in S31):** UIA-Events und Live-Refresh (S24), lokaler OCR-Treiber `ocr::`
  (S25), LLM-Snapshot und Set-of-Mark-Screenshot (S26), Aktions-Recorder mit Code-Export (S27)
- **Phase 6 (geplant, verbindlich spezifiziert in `docs/SPEC-PHASE6.md`):** Chrome-/Edge-Extension (Manifest V3 + Native Messaging) als
  Treiber `web::` (S28, S29a, S29b) und SAP GUI Scripting `sap::` (S30)
- **Abschluss (S31, später):** Übernahme von `docs/SPEC-PHASE2..6.md` in dieses Dokument, Open-Source-`README.md`, Befunde aus dem
  manuellen Gesamt-Endtest

## 12. Offene Fragen
- Lizenz bzw. Open-Source-Strategie (beeinflusst nur die Auswahl der Abhängigkeiten; aktuell gilt: nur permissive Lizenzen)
- ~~Exakter Zuordnungsalgorithmus für „Text → Panel neu verknüpfen“ (§5.6)~~ – in S4 festgelegt (§5.6 „Zuordnung“); in S7 am echten Panel geprüft (Desktop-Test mit dem Inspector, Browser-Check gegen die WPF-TestApp)
