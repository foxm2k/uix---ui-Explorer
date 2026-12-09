# SPEC – Uix Phase 5 (Tree-Events, OCR-Treiber, KI-Vision, Recorder mit Code-Export)

> **Archiviert – konsolidiert in [`SPEC.md`](../../SPEC.md)** (v1.0, S31, 2026-12-09). Dieses Dokument bleibt unverändert als historischer Stand erhalten; maßgeblich ist allein `SPEC.md`. Die Abschnittsnummern hier sind die alten – `SPEC.md` Anhang A nennt zu jedem Abschnitt den neuen Ort.

Status: v0.3 · 2026-12-04 · Planung freigegeben (D0–D20), Probes P-E1/P-O1 ausgewertet (`docs/ARCHITECTURE.md` §16.1; §3.2, §3.3 und §4.4 präzisiert), S24 umgesetzt (§3.3 Hänger-Probe, §3.5/§3.6 Watch-Zeitpunkt) · verbindlich für
Phase 5, ergänzt `SPEC.md`, `docs/SPEC-PHASE2.md`, `docs/SPEC-PHASE3.md` und `docs/SPEC-PHASE4.md`. Bei Widerspruch gilt für
Phase-5-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den vier anderen.

## 1. Umfang
| ID | Feature | Slice |
|----|---------|-------|
| F23 | **Tree-Events und Live-Refresh:** abonnierbare Struktur-/Zustandsänderungen beobachteter Knoten (`tree.watch`/`tree.unwatch`, Notification `tree.changed`), UIA-Events mit Debouncing und Storm-Schutz, Polling-Diff für Fremdtreiber und UIA2, „Live refresh“ im Visual Tree des Inspectors | S24 |
| F24 | **Lokaler OCR-Treiber `ocr::`** (`Uix.Driver.Ocr`): `Windows.Media.Ocr` über eine schmale eigene WinRT-ABI-Interop, Zeilen und Wörter als Knoten mit physischen Rechtecken, `~=`, Anker, Generator-Profil, Hardware-Aktionen | S25 |
| F25 | **KI-Vision:** LLM-Accessibility-Snapshot (`page.snapshot`) und Set-of-Mark-Screenshot (`page.annotatedScreenshot`) im Daemon, CLI, Python, zwei neue Lese-Tools in MCP (`uix_page_snapshot`, `uix_annotated_screenshot`) | S26 |
| F26 | **Aktions-Recorder mit Code-Export:** Aufnahme von Klicks und Eingaben im Daemon (Hooks nur lesend), Zielauflösung über Router und Generator, strikter Datenschutz, Recorder-Ansicht im Inspector, zustandsloser Export nach Python (`uix-client`), C# (`Uix.Client`) und CLI (PowerShell) | S27 |

**Abgrenzung des Recorders (D0, mit dem User abgestimmt):** Uix nimmt Bedienschritte auf und **exportiert Code**. Es gibt kein
eigenes Ablaufformat, keine Persistenz von Aufnahmen im Daemon, kein Replay im Daemon, keinen Workflow-Designer und keinen
Test-Runner. Ausgeführt wird exportierter Code vom Nutzer selbst, gegen einen Daemon mit Aktionsfreigabe (Phase 4).

**Out of scope Phase 5:** Drag-and-Drop, Scrollen/Mausrad und Hover im Recorder; Recorder und `tree.watch` über MCP; Recorder-Befehl in
der CLI; Cloud-OCR oder fremde OCR-Engines; native Events der Fremdtreiber (CDP-DOM-Events, MSAA-WinEvents, JAB-Callbacks – dort
Polling); Konfidenzwerte von OCR (die API liefert keine); Veröffentlichung von `Uix.Client` als Paket.

## 2. Versionierung und Kompatibilität
- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert
  (ein Sprung auf 2 hieße eine neue Pipe, die installierte Clients nicht fänden).
- Neue Capabilities: `treeWatch` (S24), `snapshot` (S26), `recorder` (S27). Der OCR-Treiber erscheint über `drivers`/`driverStatus`
  (`ocr`) und braucht `multitech`.
- Neue Notifications gehen nur an den Client, der sie abonniert hat (`tree.watch`) bzw. die Aufnahme gestartet hat
  (`recorder.start`). Ein Client, der nichts davon aufruft, sieht exakt das Verhalten von Phase 4 (plus Capabilities und den Treiber
  `ocr` in `driverStatus`, abgedeckt durch die Forward-Compat-Regeln aus SPEC-PHASE2 §2).
- Kein neuer Fehlercode. Konflikte um die Eingabe-Hooks (Picker, Recorder, ausgeführte Aktionen) ergeben `-32005 PickerBusy` mit
  einer Meldung, die den Grund nennt.
- MCP: Ohne `--allow-actions` liefert `tools/list` 14 Tools; die ersten 12 sind **byte-gleich** zu Phase 3, die zwei neuen folgen
  (§5.6). Mit `--allow-actions` folgen danach die sechs Aktions-Tools wie in Phase 4.

## 3. Tree-Events und Live-Refresh (S24)
### 3.1 Watch-Modell
- Jede Verbindung hat **ein** Watch-Set: eine Menge beobachteter `elementId`s (typisch die aufgeklappten Knoten des Baums) und eine
  `view`. `tree.watch { add?, remove?, view? }` ändert das Set (idempotent), `tree.unwatch {}` leert es.
- Beobachtet wird pro Knoten: **seine Kinderliste** (hinzugekommen, entfernt, umsortiert) und **seine eigene Zusammenfassung**
  (`NodeSummary`-Felder: `name`, `role`, `rect`, `isOffscreen`, `hasChildren`, …).
- Beobachtete Elemente sind in der Registry **gepinnt** (keine LRU-Verdrängung), solange sie im Set stehen.
- Obergrenzen: 200 Knoten pro Verbindung, 1000 im Daemon, Event-Registrierungen in höchstens 16 Top-Level-Fenstern gleichzeitig.
  Darüber werden Knoten mit dem Grund `limit` abgelehnt (`rejected`).
- Ein Knoten, der veraltet (`ElementStale`), kommt einmal als `removed` und fällt aus dem Set.

### 3.2 Quellen der Änderungen
| Treiber | Quelle | Bemerkung |
|---|---|---|
| UIA (UIA3) | UIA-Events: `StructureChanged` auf jedem beobachteten Knoten (`TreeScope.Element \| Children`, D3, von P-E1 bestätigt: `Subtree` liefert Duplikate) sowie `PropertyChanged` für `Name`, `BoundingRectangle`, `IsOffscreen`, `IsEnabled` | Die Events sind nur Auslöser; was sich geändert hat, ermittelt ein Diff (§3.3) |
| UIA, Knoten mit Framework `Win32` oder `WinForm` | Polling-Diff (1 Hz) | P-E1: Win32-Controls über UIAs MSAA-Proxy lösen weder Struktur- noch `Name`-Events aus |
| UIA2 (`--automation uia2`) | Polling-Diff (1 Hz) | keine Events |
| CDP, MSAA, Java | Polling-Diff (1 Hz) der beobachteten Knoten | native Events sind out of scope |

- **Threading (D2):** Event-Callbacks schreiben nur `(Fenster, RuntimeId, Art, Zeit)` in einen Channel und kehren sofort zurück; sie
  rufen nie UIA auf. Registrieren und Abmelden laufen auf der Lane des Zielprozesses (Watchdog, Isolation hängender Apps). Lanes mit
  registrierten Handlern sind `keepAlive` (kein Idle-Cleanup, kein Verdrängen), weil die Handler an der Automation-Instanz der Lane
  hängen.

### 3.3 Debouncing, Diff und Storm-Schutz
- Events werden pro Top-Level-Fenster gesammelt: **150 ms nachlaufend**, spätestens **500 ms** nach dem ersten Event wird ausgewertet.
- **Diff:** Für jeden betroffenen beobachteten Knoten holt der Daemon die Kinder (ein gecachter Aufruf wie `tree.children`) und seine
  Zusammenfassung und vergleicht sie mit dem letzten Stand (Identität der Kinder, Reihenfolge, Summary-Felder). Nur echte Änderungen
  ergeben eine Notification; ein Event ohne Änderung bleibt still.
- **Budget pro Auswertung:** höchstens 50 Knoten; der Rest folgt in der nächsten Runde.
- **Storm-Schutz (D4):** Token-Bucket pro Fenster. Über 300 Events in einem gleitenden 1-s-Fenster (P-E1: ein künstlicher Sturm in WPF erzeugte ~370/s) geht das Fenster in den **Storm-Modus**:
  Die Handler dieses Fensters werden abgemeldet, die beobachteten Knoten dort 2 s lang nur per Polling (1 Hz) verglichen, danach
  werden die Handler neu registriert. Beim Eintritt erhält der Client einmal `resync: true` für die Knoten des Fensters.
- **Hängende Ziel-App (S24):** UIA stellt die Events aller Ziele eines Client-Prozesses nacheinander zu; ein hängender Provider
  verzögert deshalb auch die Events gesunder Apps. Der Daemon prüft die Fenster mit Event-Handlern einmal pro Sekunde per
  `WM_NULL` (≤ 200 ms); antwortet eines nicht, werden **alle** event-basierten Knoten zusätzlich per Polling (1 Hz) verglichen, bis
  wieder alle antworten (Änderungen gesunder Apps kommen dann in ≤ 2 s).
- **Picker hat Vorrang:** Während ein Picker läuft, pausiert die Auswertung daemonweit (Events werden nur gezählt); nach dem Pick folgt
  eine Auswertung aller betroffenen Knoten. Overlay-Update p95 ≤ 50 ms bleibt die Messlatte.

### 3.4 Lebenszyklus und Cleanup
- Endet die Verbindung, werden ihr Watch-Set geleert, Pins gelöst und nicht mehr benötigte Handler abgemeldet (auf der Lane; ein
  Hänger trifft nur diesen Prozess und wird vom Watchdog aufgegeben).
- Schließt ein Fenster, verschwinden seine Handler mit dem Element; die Knoten kommen als `removed`.
- `uix daemon` beendet sich wie bisher; Handler werden beim Shutdown best effort abgemeldet (Frist 2 s gemeinsam mit den Lanes).

### 3.5 Protokoll
```
TreeWatchParams    { add?: string[], remove?: string[], view?: TreeView }       // add/remove ≤ 200 Einträge
TreeWatchResult    { watched: int, rejected?: WatchRejection[] }
WatchRejection     { elementId, reason: "stale" | "limit" | "unsupported" }
TreeUnwatchParams  {}
TreeChangedNotification { changes: TreeChange[], resync?: bool }
TreeChange         { elementId, kind: TreeChangeKind, node?: NodeSummary }        // node bei "updated"
TreeChangeKind     = "children" | "updated" | "removed"
```
| Methode | Params | Result |
|---|---|---|
| `tree.watch` | `TreeWatchParams` | `TreeWatchResult` (`view` ändert sich nur mit einem leeren Set bzw. ersetzt die View aller Knoten; die Antwort kommt, wenn die neuen Knoten registriert und erfasst sind – Änderungen danach werden gemeldet) |
| `tree.unwatch` | `{}` | `{}` |

- **Notification** `tree.changed` (nur an die Verbindung, die beobachtet): `children` = die Kinderliste hat sich geändert (der Client
  lädt `tree.children` neu), `updated` = die eigene Zusammenfassung (frisch in `node`), `removed` = Element weg. `resync: true` = der
  Client soll alle beobachteten Knoten neu laden.
- `InvalidParams`: keine `elementId` im Format `e:<n>`, mehr als 200 Einträge. Unbekannte/veraltete Ids → `rejected` (`stale`),
  kein Fehler.
- Capability `treeWatch`. C#-Client: Event `TreeChanged`; Python: über `on_notification`.

### 3.6 Inspector „Live refresh“
- Schalter „Live refresh“ in der Baum-Toolbar (Default an, nur mit Capability `treeWatch`). Beobachtet werden die aufgeklappten
  Knoten der aktuellen View (bei Auf-/Zuklappen per `add`/`remove`).
- Bei `children` lädt der Baum die Kinder des Knotens neu und **übernimmt Auswahl, Aufklapp-Zustand und Scrollposition**:
  Identität über die `elementId` (die Registry vergibt pro Element genau eine). Entfernte Knoten verschwinden; ist der ausgewählte
  darunter, bleibt die Auswahl auf dem nächsten Vorfahren und der Detailbereich zeigt „removed“.
- **Pause während eines Picks:** Updates werden gepuffert und nach dem Pick angewandt.
- Nach einem erfolgreichen `tree.watch` lädt der Inspector die Kinder der neu beobachteten Knoten einmal nach: Sie wurden vor dem
  Beobachten geladen, eine Änderung dazwischen würde sonst nie gemeldet.
- Ohne Capability oder mit ausgeschaltetem Schalter verhält sich der Baum wie in Phase 4 (manuelles Refresh).

## 4. OCR-Treiber `ocr::` (S25)
### 4.1 Engine und Sprachen
- `Windows.Media.Ocr` (rein lokal, Teil von Windows), angesprochen über eine **schmale eigene WinRT-ABI-Interop** in `Uix.Driver.Ocr`
  (D1): Interfaces als `[GeneratedComInterface]`, Aktivierung per `RoGetActivationFactory`, `HSTRING` über CsWin32, `SoftwareBitmap`
  aus einem eigenen `IBuffer`, `IAsyncOperation` per Polling von `IAsyncInfo`. Kein Windows-SDK-TFM, keine Projektion, keine
  NuGet-Abhängigkeit (dokumentierte Ausnahme von „nur CsWin32“ wie IA2). Die IIDs parametrisierter Interfaces prüft ein Contract-Test
  mit dem öffentlichen WinRT-GUID-Algorithmus.
- Sprache: `drivers.ocr.language` (BCP-47, z. B. `de-DE`), sonst die Profilsprachen (`TryCreateFromUserProfileLanguages`). Ist keine
  OCR-Sprache installiert, meldet `driverStatus` `unavailable` mit Hinweis (Windows-Einstellungen → Sprache → Texterkennung).
- `IOcrEngine` (intern) kapselt die Engine; Tests ersetzen sie durch einen Fake mit skriptbaren Ergebnissen.

### 4.2 Anbindung (Opt-in)
- `ocr::` kann an **jedes UIA-Element mit Rechteck** andocken (`CanAttachTo("uia")`), nicht nur an Fenster:
  `window[name="Remote"] >> ocr::word[name="Start"]`, `window >> pane[aid="Canvas"] > ocr::line[name~="Summe"]`. Die Einstiegswurzel
  (`region`) deckt den sichtbaren Teil des Host-Rechtecks ab.
- **Kein Claim, kein Stitching:** OCR erscheint nicht von selbst im Baum, im Picker-Hover oder in `element.fromPoint` ohne `tech`
  (`CanClaimPrimary = false`, Claim `none`). Explizit: `ocr::` in Selektoren, `element.fromPoint { tech: "ocr" }`,
  `picker.start { tech: "ocr" }`, „Inspect with OCR“ (nur für Knoten mit Rechteck), `includeOcr` in S26.
- Der Treiber lädt erst beim ersten expliziten Gebrauch; vorher keine Mehrlast. Einzige Ausnahme (mit dem User abgestimmt, S25):
  eine einmalige Sprach-Probe beim Daemon-Start auf einem kurzlebigen Thread für `driverStatus`/`uix status` (ohne konfigurierte
  Sprache einmal `TryCreateFromUserProfileLanguages`, Engine sofort freigegeben); Worker, Aufnahmen und Erkennung erst bei Bedarf.

### 4.3 Vokabular und Identität
- Rollen: `region` (Einstiegswurzel, Name leer), `line` (Name = Zeilentext), `word` (Name = Wort). `word`-Knoten sind Kinder ihrer
  `line`, `line`-Knoten Kinder der `region`; Dokumentreihenfolge = Lesereihenfolge der Engine.
- Keys: `name`; `fw` = `ocr`. Keine `aid`/`class`. Properties im Inspector: `Text`, `Language`, `BoundingRectangle`, `Line`.
- Identität: Host-Identität + quantisiertes Rechteck (4 px) + Text-Hash. Ein Element gilt als **veraltet**, wenn eine frische Erkennung
  im Host kein Wort/keine Zeile mit gleichem Text an derselben Stelle (± 3 px) findet.

### 4.4 Aufnahme, Cache, DPI und Sichtbarkeit
- Aufnahme über `ScreenCapture` (physische Pixel; Daemon-Overlays sind per `WDA_EXCLUDEFROMCAPTURE` nie im Bild). Bildkoordinaten +
  Ursprung der Aufnahme = physische Bildschirmpixel (Invariante 7); keine DPI-Umrechnung.
- Größer als `MaxImageDimension` (10000 px): in überlappenden Kacheln erkennen und Wörter an den Kanten deduplizieren.
- `drivers.ocr.upscale` (`auto`, 1 oder 2; Default `auto` = 2× für Hosts bis 1 Megapixel, sonst 1×): bilineare Vergrößerung vor der
  Erkennung für kleine UI-Schrift (P-O1: 9 pt bei 100 % 27/30 → 29/30 Wörter); Rechtecke werden zurückgerechnet.
- **Sichtbarkeit:** Ein Wort, dessen Mittelpunkt laut `WindowFromPoint` nicht zum Top-Level-Fenster des Hosts gehört (verdeckt), wird
  verworfen. Ein Host ohne sichtbaren Bereich hat keine Kinder (Warnung `MissingBounds` bei Ankern wie gehabt).
- **Cache (D6):** pro Host-Rechteck das letzte Ergebnis mit Pixel-Hash. Neu aufgenommen wird immer (billig); bei gleichem Hash und
  Alter ≤ 500 ms (`drivers.ocr.cacheMs`) wird das alte Ergebnis wiederverwendet. Erkennung auf **einem** OCR-Worker, höchstens ein
  Lauf gleichzeitig, Frist pro Lauf 5 s (→ `Timeout`).

### 4.5 Selektoren und Generator
- `~=`, ` i`, Anker (`:right-of(…)` usw.) und `:nth` wirken unverändert (Core). Fuzzy ist der empfohlene Vergleich für OCR-Text.
- Generator-Profil `ocr`: Ziel `word` bzw. `line` mit `name~="…"` (Schwellwert 0.8); bei Mehrdeutigkeit zuerst Anker auf ein
  benachbartes eindeutiges Wort, dann `:nth`. Der Host-Teil kommt aus dem UIA-Generator.

### 4.6 Aktionen und Guard
- OCR-Elemente haben **keinen semantischen Weg**: `click` und `focus` laufen über Hardware (Klick in die Mitte des Rechtecks bzw. an
  `offset`), `auto` plant Hardware. `type`, `select` und `invoke` ergeben `NotActionable` (`noSemanticEquivalent` bzw. `notEditable`) –
  OCR kann nie wissen, ob ein Feld sensibel ist.
- Prüfungen vor dem Batch: frische Erkennung im Host (Wort noch da, Rechteck stabil), Hit-Test per `WindowFromPoint` (Top-Level-Fenster
  des Hosts), dazu alle Hardware-Regeln aus SPEC-PHASE4 §5.9.
- Zielprozess für den Guard: Prozess des Top-Level-Fensters des Hosts. Policy `techs` kennt `ocr` (Default „alle“ schließt es ein).
- **Neu `guarded`** (SPEC-PHASE4 §3.5, umgesetzt in S25 mit Contract-Test): `mstsc.exe`, `msrdc.exe`, `vmconnect.exe` – Eingaben dort
  wirken auf einem anderen Rechner.

### 4.7 Konfiguration, Status, CLI
- `config.json`: `{"drivers":{"ocr":{"enabled":true,"language":null,"upscale":"auto","cacheMs":500}}}`.
- `uix status` zeigt `ocr` mit Sprache bzw. Grund; `uix at x y --tech ocr`; `uix validate "… >> ocr::word[…]"`.

## 5. LLM-Snapshot und Set-of-Mark (S26)
### 5.1 Auswahl und Verdichtung
- Wurzel: genau eins von `elementId`/`selector` (der Selektor muss genau ein Element treffen, sonst `InvalidParams` mit der
  Trefferzahl in der Meldung). Ausgewertet wird der gestitchte Teilbaum (UIA mit den gestitchten Treibern CDP und Java; MSAA, wenn die
  Wurzel ein MSAA-Knoten ist), optional plus OCR (`includeOcr`).
- Jeder Treiber meldet in seinem Vokabular, welche Rollen **interaktiv** sind (offene Strings, Invariante 2). Nur interaktive Knoten
  bekommen eine `elementId` (D9).
- Verdichtung: unbenannte Container ohne interaktive Nachfahren entfallen; unbenannte Container mit einem Kind werden hochgezogen;
  benannte Container (Gruppen, Dialoge, Tabs, Überschriften) bleiben als Struktur; Text ohne Interaktion nur, wenn er benannt ist und
  nicht schon Name eines Nachbarn; Listen mit mehr als 50 Einträgen zeigen die ersten 20 und eine Zeile `… 312 more listitem`.
- Nicht sichtbare Knoten (`isOffscreen`) entfallen, außer `includeOffscreen`. `value` nur für editierbare, **nicht sensible** Felder
  (sensibel wie SPEC-PHASE4 §3.6; Passwortfelder werden nie gelesen).
- OCR (`includeOcr`): Zeilen, die nicht schon als Name eines Knotens im selben Rechteck vorkommen, erscheinen als `ocr:line`.

### 5.2 Textformat
```
window "Uix TestApp" e:3 Uix.TestApp.Wpf.exe
  group "Formular"
    text "Name:"
    edit e:12 labeledby="Name:" value="Max"
    button "Speichern" e:14 disabled
  cdp:document "Login" e:20
    cdp:textbox "E-Mail" e:21 focused
```
- Eine Zeile pro Knoten, zwei Leerzeichen Einrückung pro Ebene; Tech-Präfix bei `tech ≠ uia`; Name in `"…"` (Escapes `\"`, `\\`,
  `\n`; auf 80 Zeichen gekürzt), danach `e:N`, Attribute und Zustände (`disabled`, `checked`, `selected`, `expanded`, `collapsed`,
  `focused`, `offscreen`, `readonly`, `password`). Inhalte der Ziel-App können die Struktur nicht fälschen (Escaping).
- `nodes` liefert dieselbe Information strukturiert (flache Liste mit `depth`).

### 5.3 Budget
- `maxNodes` (Default 300, 1–2000), `maxChars` (Default 12000 ≈ 3k Tokens, 1000–100000). Wird ein Limit erreicht, endet der Text mit
  `… truncated: N more nodes; call again with elementId=e:X for the subtree` und `truncated: true`.
- UIA holt den Teilbaum mit einem gecachten Aufruf (`TreeScope.Subtree`, Control View), CDP aus dem DOM-Snapshot; Budget 5 s
  (→ `Timeout`), hängende Teile → Warnung `PartialResult`.

### 5.4 Set-of-Mark-Rendering
- Grundlage ist `element.screenshot` (gleiche Aufnahme, gleiches Clipping, gleiches `maxDimension`). Marken bekommen die interaktiven,
  sichtbaren und unverdeckten Elemente des Snapshots (Mittelpunkt per `WindowFromPoint` im Fenster des Elements), höchstens `maxMarks`
  (Default 50, 1–200), bevorzugt größere/obenliegende.
- Beschriftung = Zahl aus `e:N` (`42` für `e:42`) in einer eigenen Bitmap-Ziffernschrift (verwaltet, ohne GDI-Text, ohne Abhängigkeit),
  gezeichnet **nach** dem Verkleinern in Bildpixeln: Rahmen 2 px in einer kontrastreichen Farbpalette, Beschriftung auf vollem Farbfeld
  mit weißen Ziffern und dunklem Rand, gierig platziert (Ecken innen/außen, keine Überlappung mit anderen Beschriftungen).
- Die Legende im Ergebnis ordnet jede Marke ihrem Element zu (Rolle, Name, Rechteck in physischen und in Bildpixeln).

### 5.5 Protokoll
```
PageSnapshotParams   { elementId?, selector?, maxNodes?, maxChars?, includeOffscreen?: bool, includeOcr?: bool }
PageSnapshotResult   { text, nodes: SnapshotNode[], total: int, truncated: bool, durationMs: int, diagnostics: Diagnostic[] }
SnapshotNode         { elementId?, depth: int, tech, role, name?, value?, states?: string[], rect?: Rect }
AnnotatedScreenshotParams { elementId?, selector?, padding?, maxDimension?, maxMarks?, includeOcr?: bool }
AnnotatedScreenshotResult { mimeType, data, width, height, rect, scale, occluded?, marks: ScreenshotMark[], truncated: bool }
ScreenshotMark       { label: int, elementId, tech, role, name?, rect: Rect, imageRect: Rect }
```
| Methode | Params | Result |
|---|---|---|
| `page.snapshot` | `PageSnapshotParams` | `PageSnapshotResult` |
| `page.annotatedScreenshot` | `AnnotatedScreenshotParams` | `AnnotatedScreenshotResult` (Fehler wie `element.screenshot`, u. a. `NotCapturable`) |

Capability `snapshot`.

### 5.6 MCP (13. und 14. Tool)
| Tool | entspricht | MCP-Standard (Protokoll) |
|---|---|---|
| `uix_page_snapshot` | `page.snapshot` | `maxNodes` 150, höchstens 500; `maxChars` 8000 |
| `uix_annotated_screenshot` | `page.annotatedScreenshot` | `maxDimension` 1568, höchstens 4096; `maxMarks` 40, höchstens 100 |
- Annotations `readOnlyHint: true`, `destructiveHint: false`, `openWorldHint: false`. Ergebnis von `uix_page_snapshot`: der Text;
  von `uix_annotated_screenshot`: `ImageContent` plus Legende als Text (`42 → e:42 button "Speichern"`), `structuredContent` ohne
  `data`.
- **Baseline (D12):** neuer Snapshot `tools-list.phase5.json`/`instructions.phase5.json`; der Phase-3-Test wird zum Präfix-Test (die
  ersten 12 Tools byte-gleich). Die `instructions` erwähnen beide Tools und die `e:N`-Marken und bleiben < 4096 Zeichen.
- Kein Recorder- und kein Watch-Tool in MCP.

### 5.7 CLI und Python
- `uix snapshot <e:N | selector> [--max-nodes N] [--max-chars N] [--ocr] [--offscreen] [--json]`;
  `uix screenshot … --annotate [--max-marks N] [--ocr]` schreibt das annotierte PNG und die Legende auf stdout.
- Python: generierte Methoden `page_snapshot`/`page_annotated_screenshot` plus ergonomische Kurzformen.

## 6. Aktions-Recorder mit Code-Export (S27)
### 6.1 Sitzung und Ausschluss
- `recorder.start { preferTech? }` startet eine Aufnahme für die aufrufende Verbindung; Notifications gehen nur an sie. Endet die
  Verbindung, endet die Aufnahme sofort (Hooks aus, Overlay weg; wie Invariante 4a).
- **Gegenseitiger Ausschluss (D13):** Picker, Recorder und **ausgeführte** Aktionen (`dryRun` bleibt erlaubt) schließen sich aus;
  Konflikte ergeben `PickerBusy` (-32005) mit Grund. `recorder.pause` hängt die Hooks aus, `recorder.resume` ein.
- Sichtbar: ein Overlay `● REC` (bzw. `❚❚ REC paused`) am Bildschirmrand, `WS_DISABLED`, vom Screenshot ausgeschlossen.
- Die Recorder-Hooks lassen **alle** Eingaben durch (nichts wird geschluckt) und ignorieren injizierte Eingaben (`LLMHF_INJECTED`).
  Klicks auf `blocked`-Prozesse (Uix, Inspector samt WebView2, Anmelde-UI) werden ignoriert.

### 6.2 Erfassung und Bündelung
- Schritte: `click`, `doubleClick` (zwei Klicks innerhalb von Doppelklickzeit und -abstand), `rightClick`, `type` (Text eines Felds),
  `sendKeys` (benannte Tasten und Chords: `Enter`, `Tab`, `Esc`, `Ctrl+S`, … in der Grammatik von SPEC-PHASE4 §5.4). Mittlere Taste,
  Rad, Drag: nicht aufgezeichnet (ein Drag erzeugt eine Warnung).
- **Text primär aus dem Feldwert (D14):** Tastenanschläge in ein Feld werden nur **gezählt**, nie als Zeichen gespeichert. Verlässt der
  Fokus das Feld (oder endet/pausiert die Aufnahme), liest der Recorder den Wert (`Value`) und erzeugt `type { text, replace: true }`.
  Das erfasst auch IME, Einfügen und Autokorrektur. Benannte Tasten (Enter, Tab, Chords) werden als eigene `sendKeys`-Schritte
  aufgezeichnet, wenn sie nicht reine Feldnavigation durch Tab sind (Tab nach einem Text wird `sendKeys` nur, wenn kein Fokuswechsel
  erkannt wurde).
- **Fallback:** Felder ohne lesbaren Wert (z. B. contenteditable) übersetzen Tastenanschläge per `ToUnicodeEx(…, 0x4)` – erst nachdem
  das Feld als **nicht sensibel** eingestuft ist; vorher werden Zeichen nicht gespeichert (der Schritt trägt dann `incomplete`).

### 6.3 Zielauflösung
- Der Recorder verfolgt das Element unter dem Cursor wie der Picker (Latest-wins). Beim Mouse-Down gilt das zuletzt erkannte Element,
  wenn es ≤ 150 ms alt ist und ≤ 4 px vom Klickpunkt liegt, sonst ein sofortiger Hit-Test (über den Router: `primary`-Claim, sonst UIA;
  `preferTech` als Vorliebe).
- Direkt danach sichert der Daemon die Vorfahrenkette (wie `tree.ancestors`); der Selektor entsteht asynchron über `selector.generate`
  (Budget 3 s, eine Queue pro Aufnahme). Ist das Element bis dahin veraltet, entsteht der Selektor aus der gesicherten Kette und trägt
  `unverified`. Für Web-Inhalt wird die eindeutige CDP-Alternative (z. B. `attr.data-testid`) bevorzugt.

### 6.4 Datenschutz (Invariante 19)
- Sensibel (dann **kein** Text, sondern ein redigierter Platzhalter-Schritt `type { redacted: true, redactedReason }`): sensible Felder
  (SPEC-PHASE4 §3.6), Ziele in `blocked`- oder `guarded`-Prozessen, Ziele mit höherer Integritätsstufe als der Daemon und Felder, deren
  Einstufung nicht rechtzeitig gelingt. Die Einstufung startet schon beim Klick (Hit-Test) bzw. beim Fokuswechsel.
- Tasten gehören nur zum Feld, solange sie dort ankommen: Tasten in ein Vordergrundfenster eines `blocked`-Prozesses (Inspector,
  Anmelde-UI) werden ignoriert; ein Wechsel des Vordergrundfensters, Alt+Tab/Win-Chords, Klicks auf `blocked`-Prozesse und
  Pause/Resume beenden das Feld. Nach einem Feld, das Enter/Tab beendet hat, bestimmt der Fokus das nächste Feld (z. B. ein
  Passwortfeld, in das die App den Fokus setzt).
- Aufgezeichneter Text steht nur in den Notifications an den startenden Client und in `code.export`; nie in Logs, Audit, Fehlern oder
  Dateien des Daemons. Der Daemon speichert keine Aufnahme.
- Export: redigierte Schritte werden zu Code, der das Geheimnis aus einer Umgebungsvariablen liest (`UIX_SECRET_1`, …) bzw. per
  `--text-stdin`.

### 6.5 Schritt-Modell und Protokoll
```
RecorderStartParams   { preferTech? }                       → RecorderStartResult { }
RecorderStopResult    { steps: RecordedStep[] }             // recorder.pause/resume/stop: Params {}
RecordedStep          { id: int, kind: RecordedStepKind, selector?, unique?: bool, unverified?: bool, alternatives?: string[],
                        elementId?, target?: NodeSummary, text?, redacted?: bool, redactedReason?, incomplete?: bool,
                        keys?, button?: MouseButton, modifiers?: string[], offset?: Point, warnings: string[] }
RecordedStepKind      = "click" | "doubleClick" | "rightClick" | "type" | "sendKeys"
RecorderStateNotification { state: "recording" | "paused" | "stopped", reason? }
CodeExportParams      { steps: RecordedStep[], language: "python" | "csharp" | "cli", timeoutMs? }
CodeExportResult      { code, warnings: string[] }
```
- Notifications `recorder.step { step }` (neu), `recorder.stepUpdated { step }` (Selektor fertig), `recorder.state`.
- `code.export` ist zustandslos (`Uix.Core/Codegen`), auch für bearbeitete Schritte; Capability `recorder`.

### 6.6 Code-Export
- **Python** (`uix-client`): `client.click(selector)`, `client.type_text(selector, text)`, … mit escapten String-Literalen.
- **C#** (`Uix.Client`): neue ergonomische Überladungen `ClickAsync(selector)`, `TypeTextAsync(selector, text)`, … (D16);
  Selektoren als Raw-String-Literale.
- **CLI:** PowerShell-Skript mit `uix click '…'` (`'` verdoppelt), Text über `--text-stdin`.
- Jeder Export beginnt mit einem Kommentar, dass ein Daemon mit `--allow-actions --allow-process …` nötig ist (Liste aus den Zielen).

### 6.7 Inspector
- Ansicht „Recorder“: Start/Pause/Resume/Stop, Schritt-Liste (bearbeitbar: Selektor, Text, Tasten, löschen, verschieben), pro Schritt
  „Editor“ (Selektor in den Selektor-Editor), Validate und Highlight, Live-Code-Export (Python/C#/PowerShell) mit Kopieren. Während der
  Aufnahme sind Pick, Anker-Pick und „Execute“ gesperrt („Dry run“ bleibt). Redigierte Schritte haben kein Textfeld. Vom Nutzer
  bearbeitete Felder bleiben bei späteren `recorder.stepUpdated` erhalten; ein Verbindungsabbruch beendet die Aufnahme, die Schritte
  bleiben zum Bearbeiten und Exportieren.
- Umgesetzt (S27): `src/inspector-web/src/recorder/recorderStore.ts` (React-frei) und `src/ui/RecorderPanel.tsx`; nur mit Capability
  `recorder` sichtbar.

## 7. Protokoll-Delta (Überblick)
| Änderung | Slice |
|---|---|
| `tree.watch`, `tree.unwatch`, Notification `tree.changed`, DTOs §3.5, Capability `treeWatch` | S24 |
| Treiber `ocr` in `drivers`/`driverStatus`; `tech: "ocr"` für `element.fromPoint`/`picker.start` | S25 |
| `page.snapshot`, `page.annotatedScreenshot`, DTOs §5.5, Capability `snapshot` | S26 |
| `recorder.start/pause/resume/stop`, `code.export`, Notifications `recorder.step/stepUpdated/state`, DTOs §6.5, Capability `recorder` | S27 |

Jede Änderung folgt Invariante 11 (DTO → `tools/SchemaExport` → TS und Python → Protokoll-Tabelle in `SPEC.md` → Contract-Snapshots);
C#-Events in `UixClient` werden von Hand ergänzt.

## 8. Akzeptanzkriterien Phase 5
- **AK-E1 (S24):** Eine Strukturänderung in der TestApp (Einträge hinzufügen/entfernen, Umbenennen) erscheint als `tree.changed` in
  ≤ 500 ms; Events ohne Änderung erzeugen keine Notification.
- **AK-E2 (S24):** Ein Event-Sturm (TestApp erzeugt tausende Änderungen) hält die Notifications bei ≤ 2/s mit `resync`; der Daemon
  bleibt reaktionsfähig; Overlay-Update p95 ≤ 50 ms bleibt erfüllt.
- **AK-E3 (S24):** Verbindungsende oder `tree.unwatch` meldet alle Handler ab (Zähler 0); eine hängende App blockiert weder andere
  Watches noch andere Anfragen.
- **AK-E4 (S24):** Der Inspector übernimmt Änderungen ohne Verlust von Auswahl, Aufklapp-Zustand und Scrollposition und pausiert
  während eines Picks.
- **AK-O1 (S25):** Gegen den Fake: Rollen, Identität, Stale, Kacheln, Verdeckung, Cache, Generator-Profil.
- **AK-O2 (S25):** Die Canvas-Fläche der TestApp (für UIA ohne Inhalt) liefert über `ocr::word[name="…"]`, `~=` und Anker die bekannten
  Wörter; Rechtecke weichen ≤ 3 px ab.
- **AK-O3 (S25):** Ohne `ocr::`/`tech: "ocr"` wird keine Erkennung ausgeführt (Zähler); Picker-NFR unverändert.
- **AK-O4 (S25):** `dryRun` plant für OCR-Ziele Hardware; ein Hardware-Klick trifft das Wort (`Category=Input`); `type` wird abgelehnt.
- **AK-O5 (S25):** Verdeckte Wörter werden nicht geliefert.
- **AK-V1 (S26):** Der Snapshot eines TestApp-Fensters enthält alle interaktiven Elemente mit `e:N`, hält die Budgets ein, und jede
  `elementId` ist direkt in `action.*` (`dryRun`) nutzbar.
- **AK-V2 (S26):** Im annotierten PNG liegen die Rahmen an den erwarteten Bildpositionen (Pixeltest nach dem Verkleinern), die
  Legende stimmt.
- **AK-V3 (S26):** `tools/list` = Phase-5-Snapshot (14 Tools), die ersten 12 byte-gleich zu Phase 3; `instructions` < 4096 Zeichen.
- **AK-V4 (S26):** Snapshot über Treibergrenzen (CDP, MSAA, Java) und mit `includeOcr`.
- **AK-R1 (S27):** Eine Aufnahme gegen die TestApps liefert die erwarteten Schritte mit eindeutigen Selektoren (Fake-Hooks; echt mit
  markierter Eingabe unter `Category=Input`).
- **AK-R2 (S27):** Eingaben in ein Passwortfeld erscheinen nirgends im Klartext (Volltextsuche über Notifications, Logs, Export).
- **AK-R3 (S27):** Ausschluss mit Picker und Aktionen; Klicks auf den Inspector werden ignoriert; Verbindungsende beendet die Hooks.
- **AK-R4 (S27):** Der exportierte Python-, C#- und PowerShell-Code reproduziert die Aufnahme gegen einen Daemon mit Aktionen (gleiches
  Action-Log der TestApp).
- **AK-R5 (S27):** Recorder-Ansicht im Inspector (Vitest und Inspector-Desktop).

Umsetzung der Recorder-AKs (S27): AK-R1 `RecorderDesktopTests` (echter UIA-Treiber, Fake-Hooks) und `RecorderHookInputTests`
(echte Hooks, markierte Eingabe, `Category=Input`, nur mit `UIX_TEST_INPUT=1`); AK-R2 `RecorderServiceTests`/`RecorderRpcTests`
(Volltextsuche über Notifications, rohe Pipe, Daemon-Log, Audit, Export); AK-R3 `RecorderRpcTests`/`RecorderServiceTests`; AK-R4
`RecorderExportDesktopTests` (`tests/Uix.Cli.Tests`: Klick, Text mit feindlichen Zeichen, redigiertes Passwort über `UIX_SECRET_1`,
Checkbox – `sendKeys` braucht Hardware und ist dort nicht Teil des Ablaufs, der Export von `sendKeys` ist per Codegen-Snapshot
abgesichert); AK-R5 `recorderStore.test.ts`, `recorderViews.test.tsx` und `InspectorDesktopTests.Recorder_records_steps_live_and_exports_code`.
- **AK-T4 (S27):** alle Tests aus Phase 1–4 unverändert grün, NFRs unverändert.

## 9. Nicht-funktionale Anforderungen
- Ohne Nutzung der neuen Funktionen keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB im Leerlauf, Overlay-Update p95 ≤ 50 ms.
- Tree-Events: Latenz Änderung → Notification ≤ 500 ms; CPU des Daemons bei Event-Sturm begrenzt (Wert aus P-E1).
- OCR: Erkennung eines Full-HD-Bereichs ≤ 1 s, kleiner Bereiche ≤ 100 ms (P-O1: dichtes Full HD ~340 ms, kleine Bereiche 25–50 ms).
- Snapshot ≤ 1 s für 300 Knoten (UIA, TestApp); annotierter Screenshot ≤ 400 ms (Full HD).
- Recorder: keine spürbare Eingabeverzögerung (Hook-Callback wie beim Picker nur Channel-Schreiben).

## 10. Teststrategie
- Logik test-first gegen Fakes: Debouncer/Diff/Storm mit manueller Uhr und Fake-Event-Quelle; OCR gegen `FakeOcrEngine`;
  Snapshot-Verdichtung gegen `FakeTree`; Codegen mit Snapshot-Tests und Kompilier-/Ausführungsproben; Recorder gegen eine Fake-Hook-
  Plattform.
- Desktop (`Category=Desktop`): TestApps mit dynamischen Bereichen (S24), Canvas-Fläche (S25), Formularen (S26/S27).
- Hardware-Eingaben (`Category=Input`, nur mit `UIX_TEST_INPUT=1`): OCR-Klick, echte Recorder-Aufnahme mit markierter Eingabe
  (`dwExtraInfo`-Marker, akzeptiert nur im In-Process-`TestDaemon`).
- OCR-Tests nutzen lateinische Schrift (deutsch/englisch) und überspringen sich ohne installierte OCR-Sprache.

## 11. Definition of Done Phase 5
Alle Slices S24–S27 umgesetzt, AK-E1 … AK-T4 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-, Desktop- und
CLI-Tests grün; rein visuelle Prüfungen in `docs/manual-tests.md`; SPEC-PHASE5, ARCHITECTURE, CLAUDE.md und die Protokoll-Tabelle in
`SPEC.md` entsprechen dem Code.

**Stand (2026-12-05): automatisiert erfüllt.** S24–S27 sind umgesetzt; Build ohne Warnungen, `SchemaExport --check`, Web
(`lint`/`test`/`build`), Unit-/Contract-, Python- und die sequenzielle Desktop-/CLI-Suite sind grün (ohne `UIX_TEST_INPUT`); die
`Category=Input`-Läufe mit `UIX_TEST_INPUT=1` liefen live nach Rücksprache mit dem User (AK-O4 in S25, AK-R1 mit echten Hooks am
2026-12-05, grün in ~11 s). Offen
sind nur der gesammelte manuelle Endtest (`docs/manual-tests.md`, Schnelldurchläufe Phase 1–5) und die
Übernahme von `docs/SPEC-PHASE2.md` … `-PHASE5.md` in `SPEC.md` (Abschluss-Slice S31).

## 12. Offene Fragen
- ~~Genauer Storm-Schwellwert und Scope der Registrierung~~ – P-E1: > 300 Events/s pro Fenster, `Element | Children` (§3.2/§3.3).
- ~~Interop-Details und `upscale`-Default für OCR~~ – P-O1: Option B trägt, `upscale: auto` (§4.1/§4.4).
- ~~Latenz Klick → Fokus-Event → Einstufung, Hooks bei elevated Fenstern, `ToUnicodeEx` und Tottasten~~ – P-R1: Einstufung beim
  Klick in ≈ 2 ms, `ToUnicodeEx` nur mit `0x4` plus eigener Tottasten-Komposition, Hooks koexistieren; erhöhte Fenster nur manuell
  prüfbar, Ziele höherer IL werden ohnehin redigiert (`docs/ARCHITECTURE.md` §16.1).
