# SPEC – Uix Phase 2 (Screenshots, Fuzzy, Anker, Python-Client)

> **Archiviert – konsolidiert in [`SPEC.md`](../../SPEC.md)** (v1.0, S31, 2026-12-09). Dieses Dokument bleibt unverändert als historischer Stand erhalten; maßgeblich ist allein `SPEC.md`. Die Abschnittsnummern hier sind die alten – `SPEC.md` Anhang A nennt zu jedem Abschnitt den neuen Ort.

Status: v0.6 · 2026-12-01 · Phase 2 umgesetzt (S10, S11, S12a, S12b, S13) · verbindlich für Phase 2, ergänzt `SPEC.md` (v0.7). Bei Widerspruch gilt für Phase-2-Themen dieses Dokument;
alles, was hier nicht geändert wird, gilt unverändert aus `SPEC.md`. Am Ende von Phase 2 wird der Inhalt in `SPEC.md` übernommen.

## 1. Umfang
| ID | Feature | Slice |
|----|---------|-------|
| F9 | **Element-Screenshots:** Ausschnitt eines Elements oder Rechtecks als PNG (Protokoll, CLI, MCP mit `ImageContent`, Vorschau im Inspector) | S10 |
| F10 | **Unscharfe Treffer:** Operator `~=` mit Ähnlichkeits-Score 0.0–1.0, Schwellwert optional (Default 0.8), kombinierbar mit ` i` | S11 |
| F11 | **Räumliche Anker:** `:right-of(…)`, `:left-of(…)`, `:above(…)`, `:below(…)`, `:near(…)`; UIA-Key `labeledby`; Generator nutzt `labeledby` und Anker vor `:nth` | S12a (Engine, Protokoll, CLI, Generator), S12b (Inspector) |
| F12 | **Python-Client `uix-client`:** reines Python ≥ 3.11 ohne Laufzeit-Abhängigkeiten, generierte Typen, Autostart, typisierte Exceptions, Abbruch, `wait_for` | S13 |

**Verschoben (spätere Roadmap):** UIA-Events / Auto-Refresh. **Weiter out of scope:** Aktionen (click/type/invoke), weitere Treiber,
Remote-Zugriff, Persistenz von Selektor-Bibliotheken, Veröffentlichung auf PyPI.

## 2. Versionierung und Abwärtskompatibilität
- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, die Pipe bleibt `uix.v1.<sessionId>`, `daemon.json` bleibt unverändert.
- Neue Fähigkeiten meldet `system.hello` als Capabilities: `screenshot` (S10), `fuzzy` (S11), `spatial` (S12a; schließt `labeledby` ein).
  Clients prüfen die Capability, bevor sie eine Funktion anbieten.
- **Neue Regel zu SPEC §6.2 (Forward-Compatibility):** Clients müssen unbekannte Felder, unbekannte Werte von String-Enums in
  *Ergebnissen* (z. B. `FilterOp`) und unbekannte Diagnose-Codes tolerieren (anzeigen oder ignorieren, nicht abstürzen). Die eigenen
  Clients (Inspector, `uix mcp`, Python) halten sich daran; der Python-Generator erzeugt tolerante Enums (§9.3).
- Jeder v1-Selektor bleibt gültig und liefert dieselben Treffer in derselben Reihenfolge. Neue Werte in Ergebnis-Enums (`FilterOp.fuzzy`,
  `ModelSegment.anchors`) entstehen nur, wenn der Client die neue Syntax benutzt.
- Ein v1-Daemon lehnt v2-Syntax mit `SelectorSyntax` ab; Clients erkennen das vorab an der fehlenden Capability.

## 3. Element-Screenshots (S10)
### 3.1 Aufnahme
- Aufgenommen wird **der Bildschirminhalt** (das, was der User sieht) im angefragten Rechteck: GDI-`BitBlt` vom Bildschirm-DC mit
  `SRCCOPY | CAPTUREBLT` in eine 32-bpp-DIB, auf einem Thread mit `PER_MONITOR_AWARE_V2`-Kontext. Koordinaten sind physische Pixel
  (Invariante 7). Die Ziel-App wird dabei **nicht** angesprochen: Eine hängende App kann die Aufnahme nicht blockieren, nur das Holen des
  aktuellen Element-Rechtecks läuft (wie beim Highlight) über die Lane des Prozesses (Invariante 3) und kann `Timeout` liefern.
- Zielbereich: Element-Rechteck (frisch gelesen) bzw. das übergebene `rect`, um `padding` Pixel auf allen Seiten vergrößert und auf den
  virtuellen Bildschirm geclippt. Das Ergebnis meldet das **tatsächlich aufgenommene** Rechteck.
- Bereiche des virtuellen Bildschirms ohne Monitor (nicht rechteckige Anordnung) erscheinen schwarz. Geschützte Inhalte (DRM) und
  HDR-Monitore können schwarz bzw. farblich verfälscht erscheinen (nur dokumentiert).
- **Eigene Overlays erscheinen nie im Bild.** Alle Overlay-Fenster des Daemons (Highlight-Pool, Picker-Overlay samt Label) bekommen beim
  Erzeugen `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`. Ein Desktop-Test prüft das auf den echten Layered Windows (Rahmen per
  Color-Key, Label mit Alpha). Wirkt es dort nicht zuverlässig, gilt der Fallback: Overlays für die Aufnahme verstecken, `DwmFlush`,
  aufnehmen, wieder zeigen. Nebenwirkung von `WDA_EXCLUDEFROMCAPTURE`: Die Overlays fehlen auch in Screenshots/Bildschirmfreigaben
  anderer Tools (dokumentiert in `docs/manual-tests.md`).
- **Verkleinern:** Ist `max(width, height)` größer als `maxDimension`, wird proportional verkleinert (Flächenmittelung/Box-Filter in
  verwaltetem Code: jedes Zielpixel ist der gerundete Mittelwert der überdeckten Quellpixel), jede Kante mindestens 1 px.
  `scale` = Bildbreite / Rechteckbreite (≤ 1, auf 4 Stellen gerundet). Es wird nie vergrößert. (GDI `StretchBlt`/`HALFTONE` war
  verworfen: es verschob einfarbige Flächen sichtbar, z. B. `#DC2828` → `#D91616`.)
- **Kodierung:** PNG im Speicher (keine temporären Dateien), RGB 8 bit ohne Alpha, Zeilenfilter adaptiv, Deflate über `ZLibStream`,
  CRC-32 selbst implementiert – keine neue Abhängigkeit, kein COM.
- **Hardware-gerenderte Inhalte:** In automatisierten Hintergrundsitzungen war der Inhalt hardware-gerenderter WPF-Fenster weiß – auch
  per `PrintWindow(PW_RENDERFULLCONTENT)`, GDI-Inhalte (WinForms) dagegen korrekt. Die Pixel-Tests starten die WPF-TestApp deshalb mit
  `--software-rendering`; der hardware-gerenderte Fall ist ein manueller Test (`docs/manual-tests.md` S10-02).
- **Verdeckung (`occluded`):** nur bei Element-Zielen. An fünf Punkten des sichtbaren Element-Rechtecks (Mitte und die vier Viertelpunkte)
  wird `WindowFromPoint` gefragt; gehört weder das getroffene Fenster noch sein Top-Level-Fenster zum Prozess des Elements (und nicht
  zum Daemon), ist `occluded: true`. So gelten Kindfenster anderer Prozesse im Fenster des Elements (WebView2, UWP-CoreWindow unter
  `ApplicationFrameHost.exe`) nicht als Verdeckung. Die Aufnahme
  erfolgt trotzdem (sie zeigt dann das verdeckende Fenster). Overlay-Fenster des Daemons sind `WS_DISABLED` und werden von
  `WindowFromPoint` ohnehin übergangen.

### 3.2 Protokoll
```
ElementScreenshotParams { elementId?, rect?: Rect, padding?: int = 0 (0–500), maxDimension?: int (16–8192) }   // genau eins von elementId/rect
ElementScreenshotResult { mimeType: "image/png", data: string (base64), width: int, height: int,
                          rect: Rect (aufgenommen, physische Pixel), scale: double, occluded?: bool }
```
| Methode | Params | Result |
|---|---|---|
| `element.screenshot` | `ElementScreenshotParams` | `ElementScreenshotResult` |

- Grenzen: Der aufgenommene Bereich darf höchstens 8192 × 8192 Pixel groß sein. Ein größeres `rect` (nach Padding und Clipping) →
  `InvalidParams`; ein Element, dessen Bereich größer ist → `NotCapturable`.
- Fehler: unbekannte/veraltete `elementId` → `ElementStale`; beide oder keines von `elementId`/`rect`, Rechteck mit Breite/Höhe ≤ 0,
  Werte außerhalb der Bereiche → `InvalidParams`; Element ohne Rechteck, mit `isOffscreen`, Bereich nach dem Clipping leer, Aufnahme
  scheitert (gesperrter/sicherer Desktop) → **neu `-32008 NotCapturable`** (Meldung nennt den Grund); hängende App beim Lesen des
  Rechtecks → `Timeout`.
- Capability `screenshot`.

### 3.3 CLI
`uix screenshot <e:N | selector> | --rect x,y,w,h  --out <datei.png | -> [--padding N] [--max-dimension N] [--json]`
- Ein Selektor muss genau ein Element treffen (`selector.validate` mit `maxResults: 2`), sonst Exit 2 mit Trefferzahl.
- `--out -` schreibt die PNG-Bytes nach stdout; sonst erscheint eine Zeile `wrote <pfad> (WxH, rect=x,y,w,h, scale=…)`, bei Verdeckung
  zusätzlich `warning: occluded …` auf stderr. `--json` gibt das Ergebnis ohne `data`, aber mit `path` aus.
- Exit-Codes: 0 = geschrieben, 1 = Fehler, 2 = Selektor ohne eindeutigen Treffer.

### 3.4 MCP (12. Tool)
| Tool | entspricht | MCP-Standard (Protokoll) |
|---|---|---|
| `uix_element_screenshot` | `element.screenshot` | `maxDimension` 1568, höchstens 4096 (keiner / 8192) |
- Ergebnis: ein Text-Content (`Screenshot of e:42: 312x48 px PNG of the screen area x,y,w,h (physical pixels).`, ggf. `, scaled by …`
  und „Occluded: another window covers part of the element …“) **plus** ein `ImageContent` (`image/png`, base64). `structuredContent` = Protokoll-Result **ohne `data`** (sonst wäre das Bild doppelt in der Antwort).
- Annotations: `readOnlyHint: true`, `destructiveHint: false`, `openWorldHint: false`. Die Beschreibung weist darauf hin, dass der
  Bildinhalt an das Modell geht.
- Schema wie gehabt aus `ProtocolSchema.BuildInputSchema(ElementScreenshotParams)` plus Dokumentation; `NotCapturable` wird als
  `isError` mit Hinweis gemeldet („scroll the element into view / bring its window to the front“).

### 3.5 Inspector
- Das Detail-Panel zeigt für das ausgewählte Element (Baum-Auswahl oder Pick) automatisch eine kompakte Vorschau (`maxDimension` 480,
  Anzeige per CSS höchstens so breit wie das Panel und 240 px hoch), mit „Refresh“ und dem Hinweis „Partly covered …“ bei `occluded`.
  Jede neue Auswahl bricht die laufende Aufnahme ab (`$/cancelRequest`); angezeigt wird nur das Ergebnis der aktuellen Auswahl. Nach
  einem Pick holt die Shell den Inspector nach vorn; verdeckt er dabei das Element, zeigt die Vorschau das (Hinweis, „Refresh“).
- Darstellung als `<img src="data:image/png;base64,…">`. Die Build-CSP erlaubt bereits `img-src 'self' data:`; `script-src` und
  `style-src` bleiben unverändert `'self'` (Größen nur über Attribute/CSS-Klassen, keine Inline-Styles im Markup).
- Ohne Capability `screenshot` (älterer Daemon) bleibt der Bereich ausgeblendet.

## 4. Selektor-Sprache v2
### 4.1 Grammatik (Änderungen gegenüber SPEC §5.1 fett)
```
selector    := ['>>'] segment (combinator segment)*
combinator  := '>' | '>>'
segment     := [tech '::'] (role | '*') filters? spatial* nth?          ; neu: spatial*
filters     := '[' filter (',' filter)* ']'
filter      := key op string [threshold] [' i']                       ; neu: threshold
op          := '=' | '!=' | '=~' | '*=' | '^=' | '$=' | '~='           ; neu: '~=' (unscharf)
threshold   := digit ['.' digit{1,3}]                                 ; nur nach '~=', Wert 0 < t ≤ 1, Default 0.8
spatial     := ':' relation '(' anchor [',' int] ')'                  ; int = maxDistance (physische Pixel, ≥ 1)
relation    := 'right-of' | 'left-of' | 'above' | 'below' | 'near'    ; geschlossene Menge (Sprache, kein Treiber-Vokabular)
anchor      := ['>' | '>>'] aseg (combinator aseg)*                   ; relativer Selektor; ohne Präfix = '>>'
aseg        := [tech '::'] (role | '*') filters? nth?                 ; keine spatial-Pseudos im Anker (keine Verschachtelung)
nth, key, ident, string, int    wie v1
```
- **Konfliktfreiheit:** v1 erlaubt nach einem String nur ` i`, `,` und `]`; eine Zahl ist dort neu. Nach dem Segment erlaubt v1 nur `::`
  bzw. `:nth(`; `:<relation>(` ist neu. `right-of` usw. sind schon gültige v1-`ident`s. `~=` war in v1 ein Syntaxfehler.
- **Leerraum:** wie v1 überall innerhalb von `[…]`, `:nth(…)` und neu `:<relation>(…)`; zwischen String, Schwellwert und ` i` optional
  (`"x"0.7i` ist gültig), kanonisch je ein Leerzeichen: `[name~="x" 0.7 i]`.
- **Reihenfolge:** Anker-Pseudos stehen vor `:nth`. `:nth(1):right-of(…)` ist ein Syntaxfehler (erwartet: Kombinator oder Ende).
  Mehrere Anker-Pseudos an einem Segment sind erlaubt (UND-verknüpft), ihre Reihenfolge bleibt erhalten.
- **Syntaxfehler:** Schwellwert bei einem anderen Operator („A threshold is only allowed after '~='“), Schwellwert außerhalb von
  `(0, 1]` oder mit mehr als 3 Nachkommastellen, unbekannte Relation (erwartet: die fünf Namen bzw. `nth`), Anker-Pseudo im Anker,
  `maxDistance` < 1.
- **Kanonische Form:** Schwellwert 0.8 entfällt; sonst kürzeste invariante Dezimaldarstellung (`0.75`, `1`). Anker-Text ohne führendes
  `>>`, mit führendem `>` nur, wenn angegeben. `maxDistance` nur, wenn angegeben. Redundante `uia::`-Präfixe im Anker entfallen wie in v1.
- **Beispiele:**
  ```
  window[process="Uix.TestApp.Wpf.exe"] >> button[name~="Speichern"]
  window[aid="MainForm"] >> listitem[name~="rechnung 2024" 0.7 i]
  window[aid="LoginWindow"] >> edit:right-of(text[name="Benutzername:"])
  window[aid="LoginWindow"] >> edit:below(text[name="Passwort"]):nth(1)
  window[aid="Settings"] >> checkbox:near(> text[aid="ProxyHint"], 40)
  window[aid="LoginWindow"] >> edit[labeledby="Benutzername:"]
  ```

### 4.2 Unscharfer Vergleich `~=` (S11)
- **Score:** `s = 1 − d / max(|a|, |b|)` mit `d` = OSA-Damerau-Levenshtein-Distanz (Einfügen, Löschen, Ersetzen, Vertauschen
  benachbarter Zeichen) über **Unicode-Codepoints** der normalisierten Werte; zwei leere Werte ergeben 1.0. Treffer, wenn `s ≥ t`.
- **Normalisierung** (beide Seiten): NFC, Leerraum an den Enden entfernt, Leerraumfolgen im Inneren zu einem Leerzeichen; mit ` i`
  zusätzlich invariantes Kleinschreiben pro Codepoint. Akzente werden nicht entfernt. Leerraum = `char.IsWhiteSpace` bzw.
  `Rune.IsWhiteSpace` (wie im Parser); einzelne Surrogates (nicht NFC-normalisierbar) werden als U+FFFD verglichen, ohne Fehler.
- Fehlende Attribute gelten wie in v1 als leerer String (`[name~="x"]` trifft sie also nicht).
- **Kosten:** Banded-Berechnung mit Abbruch: Aus `t` folgt die maximal erlaubte Distanz `k = ⌊(1 − t) · max(|a|, |b|)⌋` (dezimal
  gerechnet: `(1 − 0.8) · 10` ist genau 2, ein Score von genau `t` trifft also); ist der Längenunterschied größer als `k`, wird gar
  nicht gerechnet. Vor dem Band prüft eine Untergrenze über Zeichenhäufigkeiten (64 Buckets, `d ≥ max(|A − B|, |B − A|)`), die die
  meisten unähnlichen Werte in O(n) verwirft; die Zeile bricht ab, sobald ihr Minimum `k` übersteigt. Bekannte Grenze: Ist nur
  **eine** Seite sehr lang und der Schwellwert sehr niedrig, ist ein einzelner Vergleich O(n · k) und nicht abbrechbar (z. B. ein
  1-MB-Name gegen einen 1024-Zeichen-Wert mit `0.001`); in UIA-Bäumen praktisch nicht relevant, `timeoutMs` greift danach. Sind nach der Normalisierung beide Werte länger als 1024 Codepoints, wird nur
  auf Gleichheit geprüft. `~=` wird nie an UIA delegiert (wie Regex/`*=`); die Rolle und exakte Filter desselben Segments schon.
- **Warnung `FuzzyLooksLikeRegex`** (Checker in `Uix.Core`, Position = Operator): der Wert beginnt mit `^`, endet mit `$` oder enthält
  `\d`, `\w`, `\s`, `.*`, `.+` oder `(?` – vermutlich war `=~` gemeint.
- Der Generator erzeugt nie `~=`. Es gibt keinen Score pro Treffer im Ergebnis.
- **Umsetzung (S11):** `FuzzySimilarity` in `Uix.Core` (Normalisierung, OSA mit Band, `IsMatch`); der Parser speichert den
  geschriebenen Schwellwert (`Filter.Threshold`, `null` = Default), der Formatter lässt 0.8 weg. Kulturunabhängig: Parsen per
  `CultureInfo.InvariantCulture`, `"0,75"` ist ein Syntaxfehler.

### 4.3 Räumliche Anker (S12a)
**Geometrie** (Rechtecke halboffen, physische Pixel; `C` = Kandidat, `A` = Anker; Toleranz 2 px):

| Relation | Bedingung | Abstand |
|---|---|---|
| `right-of(A)` | `C.left ≥ A.right − 2` und vertikale Überlappung (`C.top < A.bottom ∧ A.top < C.bottom`) | `max(0, C.left − A.right)` |
| `left-of(A)` | `C.right ≤ A.left + 2` und vertikale Überlappung | `max(0, A.left − C.right)` |
| `below(A)` | `C.top ≥ A.bottom − 2` und horizontale Überlappung | `max(0, C.top − A.bottom)` |
| `above(A)` | `C.bottom ≤ A.top + 2` und horizontale Überlappung | `max(0, A.top − C.bottom)` |
| `near(A)` | Abstand ≤ `maxDistance`, Default **100 px** (fest, unabhängig von der DPI) | `√(dx² + dy²)` der Lücke zwischen den Rechtecken (0 bei Überlappung) |

- `maxDistance` begrenzt bei den Richtungs-Relationen zusätzlich den Abstand (Default: unbegrenzt).
- Nie verwandt sind: `C` und `A` identisch (Identity) sowie Rechtecke, von denen eines das andere enthält (Container des Ankers).
- Elemente ohne Rechteck oder mit `isOffscreen` sind weder Kandidat noch Anker eines Anker-Pseudos (Warnung `MissingBounds` mit Anzahl).
- **Anker-Kontext:** Der Anker-Selektor wird pro Kontext des Segments ausgewertet (dieselben Kontexte wie das Segment, also die Treffer
  des vorigen Segments bzw. der Desktop beim ersten Segment), ohne Präfix als `>>`, mit `>` als Kinder. Einmal pro Kontext und Pseudo.
- **Mehrdeutige Anker:** Ein Kandidat erfüllt das Pseudo, wenn die Relation zu **mindestens einem** Anker des Kontexts gilt; sein Abstand
  ist der kleinste. Findet ein Anker-Selektor in einem Kontext mehr als ein Element → Warnung `AmbiguousAnchor` (Position = Anker-Text,
  Meldung mit der größten Anzahl). Findet er in keinem Kontext etwas → Warnung `AnchorNotFound`; das Segment hat dann keine Treffer.
- **Reihenfolge:** Segmente mit Anker-Pseudos ordnen ihre Treffer **pro Kontext nach dem Abstand zum ersten Pseudo** (aufsteigend, bei
  Gleichstand Dokumentreihenfolge). `:nth(n)` wählt danach den n-nächsten: `edit:right-of(text[name="Name:"]):nth(1)` = das nächste
  Eingabefeld rechts vom Label. Segmente ohne Anker behalten die Dokumentreihenfolge (v1 unverändert). Bei verschachtelten Kontexten
  (SPEC §5.5) wird für Segmente mit Anker jeder Kontext einzeln ausgewertet (keine Zusammenlegung).
- **Ergebnis:** `SegmentResult.anchors` meldet pro Anker-Pseudo die gefundenen Anker (Summe über die Kontexte).
- `INode` bekommt ein Snapshot-Rechteck und `isOffscreen` (Core-eigener Rechtecktyp, keine Windows-Typen; Invariante 1). Der UIA-Treiber
  liest `BoundingRectangle`/`IsOffscreen` im selben CacheRequest wie die übrigen Attribute.
- **Umsetzung (S12a):** `NodeBounds`/`INode.Bounds`/`INode.IsOffscreen` und `SpatialGeometry` in `Uix.Core`; der Matcher wertet
  Segmente mit Ankern pro Kontext aus (`StepRun.AnchoredAsync`), die Anker-Selektoren laufen über dieselbe Auswertung wie Selektoren
  (relativ zum Kontext). Mehrdeutige Anker zählen mit dem kleinsten Abstand; `AmbiguousAnchor` nennt die größte Anzahl pro Kontext.
  Elemente ohne verwendbares Rechteck zählen für `MissingBounds` (eine Warnung pro Segment), ein Anker ohne Rechteck zählt trotzdem
  als „gefunden“ (kein `AnchorNotFound`). Tippfehler-Schutz: `rolle:bezeichner(` gilt als Pseudo-Versuch (Meldung mit den Relationen),
  `rolle:bezeichner` ohne Klammer weiter als Tippfehler für `tech::`.

### 4.4 UIA-Key `labeledby` (S12a)
- Neuer Key im UIA-Vokabular: `labeledby` = `Name` des Elements aus der UIA-Property `LabeledBy` (fehlt sie: leer). Kanonische
  Key-Reihenfolge damit `aid, name, labeledby, class, fw, process`, danach weitere alphabetisch (v1-Selektoren ändern sich nicht, weil
  `labeledby` dort ein unbekannter Key war).
- Kosten: Der Name des Label-Elements braucht einen weiteren Roundtrip pro Element mit `LabeledBy`. Der Treiber holt ihn deshalb nur,
  wenn ein Segment `labeledby` filtert, für `element.properties`/das Modell und im Generator – nie für alle Kandidaten einer Suche.
  `labeledby` wird nicht an UIA delegiert.
- **Umsetzung (S12a):** Der `LabeledBy`-Verweis kommt nur in die CacheRequests, die Labels brauchen (Suche/Kinder mit `labeledby`-Filter
  bzw. vom Generator angefordert über `IDriver.FindAsync(…, keys, …)`, Element-Pfade der Selektor-Engine); der Name des Labels wird live
  gelesen. Top-Level-Fenster tragen nie ein Label (`window[labeledby=…]` trifft also nichts). `element.properties` zeigte `LabeledBy`
  schon vorher (`text "Benutzername:"`).

## 5. Generator und SelectorModel
### 5.1 Generator (S12a, Änderungen gegenüber SPEC §5.5)
- Schritt 3: Ziel-Keys in der Reihenfolge `aid` → `name` → **`labeledby`** → `class`. Damit hat `labeledby` immer Vorrang vor
  geometrischen Ankern.
- **Neuer Schritt 4b** (vor dem letzten Ausweg `:nth`): Ist das Ziel nach Schritt 4 nicht eindeutig und hat es ein Rechteck, sucht der
  Generator im Kontext des Zielsegments Anker-Kandidaten: Elemente der Anker-Rollen des Treiber-Profils (UIA: `text`) mit einem stabilen
  Wert aus den Anker-Keys (UIA: `aid`, `name`), die im Kontext eindeutig sind. Die bis zu 5 nächsten werden in der Relationsfolge
  `right-of` (Label links), `below` (Label darüber), `left-of`, `above`, `near` geprüft – mit der Rolle des Ziels und, falls vorhanden,
  der selektivsten Attributmenge. Gewonnen hat das erste Paar, das das Ziel **eindeutig** macht; sonst das erste, bei dem das Ziel der
  nächste Treffer ist (`:nth(1)`). Erst danach greift Schritt 5 (`:nth(n)` ohne Anker).
- Kosten: pro Kontext ein zusätzliches `FindAsync` für die Anker-Rolle, der Rest lokal über die Snapshot-Rechtecke; Budgets unverändert
  (5 s bzw. 3 s beim Pick).
- Ziel (AK-A1): Namenlose Eingabefelder der TestApps bekommen einen Selektor mit `labeledby` oder Anker statt eines reinen `:nth(n)`.
- **Umsetzung (S12a):** Schritt 4b läuft nur, wenn der Fenster-Anker eindeutig ist (ein Kontext), und nach dem Zwischen-Anker (Schritt 4:
  ein eindeutiges Vorfahren-Element gewinnt also vor einem Label). „Selektivste Attributmenge“ = kleinste Trefferzahl, bei Gleichstand
  die mit weniger Keys (oft nur die Rolle). Treiber-Profil: `GeneratorProfile.LabelRoles`/`LabelKeys` (UIA: `text`; `aid`, `name`).
  Die WPF-TestApp hat dafür die Gruppe „Formular“ (`AnchorForm`): Vorname/Nachname/IBAN neben Labels, „Prüfen“, ein Feld nur mit
  `LabeledBy` („Benutzername:“, eigener Automation-Peer, damit WPF den Label-Text nicht in `Name` kopiert) und „Kommentar:“ darüber.

### 5.2 SelectorModel
```
FilterOp          += "fuzzy"                                   (S11)
ModelAttribute    += threshold?: double                        (S11; fehlt = 0.8; nur bei op "fuzzy")
                                                               (selector.model: ein geschriebenes 0.8 erscheint als „fehlt“;
                                                               selector.build: bei "fuzzy" 0 < t ≤ 1 mit ≤ 3 Nachkommastellen,
                                                               sonst InvalidParams; bei anderen Operatoren ignoriert)
ModelSegment      += anchors?: ModelAnchor[]                   (S12a)
ModelAnchor        { relation: SpatialRelation, selector: string, maxDistance?: int, included: bool, elementId? }
SpatialRelation    = "rightOf" | "leftOf" | "above" | "below" | "near"
```
- `ModelAnchor.selector` ist der kanonische Text des relativen Anker-Selektors (String statt verschachteltem Modell: rekursive Typen
  lassen sich nicht als inline aufgelöstes MCP-`inputSchema` darstellen). `selector.build` prüft ihn mit und meldet Fehler mit Positionen
  im erzeugten Gesamttext.
- **Relink (`selector.model { elementId, text }`) bleibt rein strukturell:** Anker-Pseudos werden ungeprüft als `ModelAnchor`
  (`included: true`, ohne `elementId`) übernommen; ob sie zum Element passen, zeigt erst Validate. Fuzzy-Filter werden beim strikten
  Zuordnen wie andere Filter gegen den Snapshot-Wert geprüft.
- Der Generator setzt Anker nur, wenn er Schritt 4b nutzt; das Panel kann weitere per Anker-Pick hinzufügen (§8).

## 6. Protokoll-Delta (Überblick)
| Änderung | Slice |
|---|---|
| Methode `element.screenshot` (`ElementScreenshotParams` → `ElementScreenshotResult`), Fehler `-32008 NotCapturable`, Capability `screenshot` | S10 |
| `FilterOp.fuzzy`, `ModelAttribute.threshold`, Diagnose `FuzzyLooksLikeRegex` (warning), Capability `fuzzy` | S11 |
| `ModelSegment.anchors`, `ModelAnchor`, `SpatialRelation`, `SegmentResult.anchors?: AnchorResult[]` mit `AnchorResult { index, text, candidates }`, Diagnosen `AmbiguousAnchor`/`AnchorNotFound`/`MissingBounds` (warning), UIA-Key `labeledby`, Capability `spatial` | S12a |
| Methode `selector.anchor { elementId, anchorElementId, contextElementId? }` → `{ anchor: ModelAnchor, unique: bool, diagnostics }` | S12a (genutzt in S12b) |

- `selector.anchor`: bestimmt die Relation des Ziels (`elementId`) zum Anker (`anchorElementId`) – die erste zutreffende in der
  Reihenfolge von §5.1, sonst `near` mit `maxDistance` = aufgerundeter Abstand, falls > 100 – und erzeugt den relativen Anker-Selektor im
  Kontext `contextElementId` (Default: Top-Level-Fenster des Ziels) nach den Regeln des Generators (eindeutig, sonst mit `:nth`).
  `unique` sagt, ob der Anker-Selektor im Kontext eindeutig ist. Ziel oder Anker ohne Rechteck bzw. offscreen → `InvalidParams` mit
  Grund; veraltete Ids → `ElementStale`.
- Jede Protokolländerung folgt Invariante 11 (DTO → `tools/SchemaExport` → Protokoll-Tabelle → Contract-Snapshots), die
  Protokoll-Tabelle in `SPEC.md` §6 wird pro Slice nachgezogen.

## 7. CLI und MCP
- `uix screenshot` (S10, §3.3). `uix validate` zeigt ab S12a pro Segment auch die Anker-Zählung (`anchor 1: text[name="…"] → 1`).
- MCP: neues Tool `uix_element_screenshot` (S10, §3.4). Die Kurzreferenz der Syntax in Tool-Beschreibungen und `SelectorSyntax`-Fehlern
  lernt `~=` mit Schwellwert (S11) und die Anker-Pseudos (S12a). Die `instructions` von `initialize` bleiben < 4096 Zeichen.

## 8. Inspector
- **S10:** Screenshot-Vorschau im Detail-Panel (§3.5).
- **S11:** Tokenizer (`selectorTokens.ts`) kennt `~=` und den Schwellwert; das Attribut-Panel bietet `~=` in der Operator-Auswahl und
  zeigt bei `fuzzy` ein Zahlenfeld für den Schwellwert (0.05er-Schritte, leer = 0.8). `~=` erscheint nur mit Capability `fuzzy` (oder
  wenn das Attribut es schon nutzt, z. B. nach „Relink“); ein Wechsel auf einen anderen Operator entfernt den Schwellwert aus dem
  Modell. Halb getippte Werte („0.“) bleiben nur im Feld, ins Modell gehen nur gültige.
- **S12a:** Tokenizer kennt `:<relation>(…)` mit verschachteltem Anker-Selektor (nachsichtig wie bisher, Semantik nur vom Daemon).
  Umgesetzt: Relation als `pseudo`, Klammern als `paren`, der Anker wie ein Selektor, `,` und `maxDistance` als `comma`/`number`.
  Das Attribut-Panel zeigt Anker erst in S12b; ein Modell mit `anchors` übernimmt der Inspector unverändert (Build schickt sie mit).
- **S12b:** Attribut-Panel zeigt pro Segment die Anker (Checkbox, Relation, Anker-Text, `maxDistance`, Entfernen) und „Pick anchor“:
  Picker starten → `selector.anchor { elementId: Segment-Element, anchorElementId: gepickt, contextElementId: voriges verwendetes
  Segment }` → Anker ins Modell → `selector.build` → entprellte Validierung (wie AK7). Validate zeigt die Anker-Zählung pro Segment.
  Der Text entsteht weiter nur über `selector.build`.
- **Umsetzung (S12b):** Die Anker-Sektion steht unter den Attributen des gewählten Segments, wenn der Daemon `spatial` meldet oder das
  Segment schon Anker hat (z. B. nach „Relink“; ohne Capability ist „Pick anchor“ dann gesperrt). Pro Anker: Checkbox, Relation
  (`:right-of` … `:near`; eine unbekannte Relation eines neueren Daemons bleibt als Eintrag stehen), Anker-Text (freier Text, Fehler
  meldet `selector.build` mit Position im Gesamttext), `maxDistance` (ganze Pixel ≥ 1, leer = keine bzw. 100 px bei `:near`; halb getippte
  Werte bleiben im Feld) und Entfernen (ohne Anker entfällt `anchors`, v1-Form). Jede Änderung nimmt Anker und Segment in Gebrauch.
  „Pick anchor“ startet den normalen Picker mit Zweck „Anker“ (`PickController.start(anchorFor)`): Statusleiste „Picking anchor for …“ mit
  Akzentstreifen, Banner im Panel, eigener Abbrechen-Knopf; `Esc`, Abbrechen, Daemon-Ende und ein Klick ins Inspector-Fenster melden
  „… The selector is unchanged.“ und lassen Editor, Panel und Baum unverändert. Ein gepickter Anker ist **kein** neues Ziel (kein
  Laden, kein Aufklappen im Baum, keine Properties). `contextElementId` = das letzte verwendete Segment vor dem Anker-Segment (fehlt es,
  wählt der Daemon das Top-Level-Fenster). Die Antwort zählt nur, wenn noch dasselbe Modell, Segment und Element angezeigt wird;
  ein Edit im Text oder ein Relink bricht `selector.anchor` ab (`$/cancelRequest`). Der Anker wird sofort ins Modell übernommen
  (ein `selector.build` ohne Entprellung, AK-A2), Diagnosen von `selector.anchor` (z. B. `AmbiguousAnchor`, `:nth` ergänzt) und Fehler
  (z. B. „The anchor is the element itself.“) erscheinen in der Anker-Sektion; derselbe Anker wird nicht doppelt eingefügt (ein
  abgehakter wird wieder eingeschaltet). Am ersten Segment (Top-Level-Fenster, Kontext Desktop) gibt es kein „Pick anchor“. Validate
  listet unter jedem Segment `anchor n: <Text> → <Anzahl>` (0 = „not found“, > 1 = „ambiguous“); `AnchorNotFound`, `AmbiguousAnchor` und
  `MissingBounds` bekommen in der Diagnoseliste einen Handlungshinweis. Segmente ohne `name` heißen in der Segmentliste nach `labeledby`.

## 9. Python-Client `uix-client` (S13)
### 9.1 Paket
- Verzeichnis `python/` mit `pyproject.toml` (Build-Backend `setuptools`, nur zur Build-Zeit), Distributionsname **`uix-client`**,
  Import-Name **`uix`**, `requires-python = ">=3.11"`, **keine** Laufzeit-Abhängigkeiten, `py.typed`. Installierbar per
  `pip install ./python`. Keine Veröffentlichung auf PyPI in Phase 2.
- Layout: `src/uix/__init__.py` (öffentliche API), `_pipe.py` (Transport), `_client.py`, `_discovery.py`, `_autostart.py`,
  `errors.py`, `waiting.py`, `pytest.py` (opt-in Plugin), `_generated/protocol.py` und `_generated/methods.py` (generiert, eingecheckt,
  nie von Hand editieren); Tests unter `python/tests/`.

### 9.2 Transport
- Named Pipe per `ctypes` (`CreateFileW` mit `FILE_FLAG_OVERLAPPED`, `ReadFile`/`WriteFile` overlapped, `WaitForMultipleObjects`/
  `GetOverlappedResult`, `CancelIoEx`): Ein synchroner Handle würde Lesen und Schreiben serialisieren (ein blockierendes `ReadFile` im
  Leser-Thread blockiert jedes `WriteFile`), dann gingen weder Notifications noch `$/cancelRequest`. Kein privates `_winapi`, kein asyncio.
- Eine **persistente** Verbindung pro `Client`, ein Leser-Thread zerlegt NDJSON-Zeilen (UTF-8) und verteilt Antworten (per `id`) und
  Notifications. Gesendet wird kompakt (`separators=(",", ":")`, `ensure_ascii=False`), nie mit Zeilenumbrüchen.
- **Discovery** wie `tools/smoke.py`: `UIX_PIPE` vor `%LOCALAPPDATA%\Uix\daemon.json`; `ERROR_PIPE_BUSY` → kurz warten und erneut
  versuchen. Danach `system.hello` mit Versionsprüfung (`ProtocolVersionError`).
- **Autostart** (Default an): `uix.exe` aus `UIX_EXE`, sonst `PATH`, sonst `artifacts/bin/Uix.Cli/debug/uix.exe` relativ zu einem
  übergebenen Repo-Pfad; Start von `uix daemon --background` mit `DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW`,
  `close_fds=True` und stdio auf `DEVNULL` (keine geerbten Handles), danach Warten auf die Discovery (Budget 10 s).

### 9.3 API und Typen
- Synchrone API: `Client.connect(autostart=True, timeout=10.0, pipe=None, client_name="uix-python")`, Kontextmanager, `close()`.
  Generierte, typisierte Methoden pro Protokollmethode (`client.selector_validate(text, *, timeout_ms=None, max_results=None, …)` →
  `SelectorValidateResult`), dazu generisch `client.call(method, params, *, timeout=None, cancel=None)`.
- Notifications: `client.on_notification(callback)` bzw. `client.notifications()` (Queue); Callbacks laufen auf dem Leser-Thread und
  müssen kurz sein (dokumentiert).
- **Typen** generiert von `tools/SchemaExport` aus `protocol/schema/*.json` (C#-Generator, kein Node): `@dataclass(frozen=True, slots=True,
  kw_only=True)` mit snake_case-Feldern, `from_dict`/`to_dict` (camelCase auf dem Wire), optionale Felder `T | None = None` (beim Senden
  weggelassen). String-Enums als `StrEnum`; **unbekannte Enum-Werte** bleiben als `str` erhalten, unbekannte Felder werden ignoriert
  (§2). Kopfzeile mit dem SHA-256 der Schema-Dateien wie beim TS; `--check` und Contract-Test „generiert == eingecheckt“.
  `PROTOCOL_VERSION` und die Fehlercodes kommen aus `methods.json`.
- Helfer: `ElementScreenshotResult.png_bytes()` dekodiert `data`.

### 9.4 Fehler und Abbruch
- `UixError(code, message, data)` als Basis; generiert pro Fehlercode: `InvalidParamsError`, `SelectorSyntaxError` (`start`, `end`,
  `expected`), `ElementStaleError`, **`UixTimeoutError`** (kein Schatten von Pythons `TimeoutError`; `client_side: bool`),
  `AccessDeniedError`, `PickerBusyError`, `NotFoundError`, `UnsupportedTechError`, `NotCapturableError`. Dazu `RequestCancelledError`,
  `ConnectionLostError`, `DaemonNotFoundError`, `ProtocolVersionError`. Unbekannte Codes → `UixError`.
- **Abbruch:** `timeout=` (Sekunden) und `cancel=` (`threading.Event`) pro Aufruf. Läuft eines davon ab, schickt der Client
  `$/cancelRequest` und wirft **sofort** (`UixTimeoutError(client_side=True)` bzw. `RequestCancelledError`), ohne auf die Antwort zu
  warten (Lehre aus S9); eine spätere Antwort wird verworfen. Verbindungsende → alle offenen Aufrufe `ConnectionLostError`.

### 9.5 Warten (`wait_for`) und pytest
- `client.wait_for(selector, *, timeout=10.0, interval=0.1, max_interval=1.0, unique=False) -> NodeSummary` pollt `selector.validate`
  (UIA-Events sind verschoben) mit wachsendem Intervall, bis es mindestens einen (bei `unique=True` genau einen) Treffer gibt, und liefert
  den ersten. `client.wait_for_gone(selector, *, timeout=10.0, …)` wartet auf 0 Treffer. Bei Ablauf: `WaitTimeoutError`
  (Unterklasse von `UixTimeoutError`) mit dem letzten Ergebnis (Trefferzahl, Kandidaten pro Segment, Diagnosen) in der Meldung.
  Syntax- und semantische Fehler werden sofort geworfen, nicht gepollt.
- `uix.pytest` (opt-in per `pytest_plugins = ["uix.pytest"]`, kein `pytest11`-Entry-Point): Fixture `uix_client` (Session-Scope,
  Autostart) und Marker-freie Helfer. pytest ist reine Dev-Abhängigkeit (MIT).
- Tests: Kern-Tests mit `unittest` (Standardbibliothek) gegen den `TestDaemon` mit Fake-Plattform (von einem .NET-Test gestartet, Pipe per
  `UIX_PIPE`) und als Desktop-Test gegen die TestApp; die Tests von `uix.pytest` laufen nur, wenn pytest installiert ist.

### 9.6 Umsetzung (S13)
- **Layout** wie §9.1, zusätzlich `_errors_base.py` (Basis `UixError` und die Mixins für `start`/`end`/`expected` bzw. `client_side`)
  und ein dritter generierter Teil `_generated/errors.py` (eine Klasse pro Fehlercode, `ERROR_CLASSES`), damit `errors.py` die
  generierten Klassen ohne Import-Zyklus einbindet. `README.md` im Paket.
- **Generator** `PythonClientGenerator` in `tools/SchemaExport` (C#, liest den Schema-*Text*, also genau das, was in
  `protocol/schema` eingecheckt ist): Objekt → Dataclass (`frozen`, `slots`, `kw_only`; Pflichtfelder zuerst, optionale `T | None = None`),
  `integer`/`number`/`boolean`/`string` → `int`/`float` (immer per `float()`, JSON-`1` kommt als `int`)/`bool`/`str`, Arrays →
  `tuple[T, ...]` (Parameter der Methoden nehmen `Sequence[T]`), `$ref` auf ein Enum → `Enum | str` über `_enum()` (unbekannter Wert
  bleibt `str`), Keyword-Felder bekommen `_` (`class_`). Nur „Typ oder null“-Unions, keine verschachtelten Arrays; alles andere sowie
  ein Params-Feld `timeout`/`cancel` (Kollision mit den Aufrufoptionen) lässt den Generator scheitern. `ElementScreenshotResult.png_bytes()`
  ist eine im Generator hinterlegte Erweiterung. Kopfzeile `# schema-sha256: …` (derselbe Hash wie im TS); `SchemaExport --check`
  vergleicht auch die Python-Dateien, `PythonClientContractTests` (in `Uix.Protocol.Tests`, Generator per Datei-Link) prüft
  „generiert == eingecheckt“, Hash und Vollständigkeit (AK-P2).
- **API-Ergänzungen:** `Client.connect` zusätzlich mit `uix_exe=` und `repo=`; `uix.connect(...)` und `UixClient` als Alias von `Client`;
  `client.hello`, `capabilities`, `has_capability()`, `closed`, `daemon_started`, `pipe_name`; `on_notification()` liefert eine
  Abmelde-Funktion. `wait_for` hat zusätzlich `count=1` (Mindestzahl; `unique=True` = genau einer) und `cancel=`; `wait_for_gone`
  ebenso `cancel=`. `uix.describe_result()` formatiert ein Validate-Ergebnis wie die `WaitTimeoutError`-Meldung.
- **Discovery:** Argument `pipe` → `UIX_PIPE` → `daemon.json` → Sitzungs-Pipe `uix.v1.<sessionId>` (`ProcessIdToSessionId`), damit
  ein Client auch ohne Discovery-Datei die Pipe kennt, auf der ein gestarteter Daemon lauschen wird. `daemon.json` liegt pro User,
  Pipes gelten pro Sitzung und Protokollversion: Die Datei zählt nur mit `protocolVersion` = 1 und der Pipe dieser Sitzung (sonst
  z. B. der Daemon der Konsolen-Sitzung aus einer RDP-Sitzung heraus); andernfalls gilt die Sitzungs-Pipe. Eine **explizite** Pipe (Argument
  oder `UIX_PIPE`) startet nie einen Daemon (er lauschte auf der Sitzungs-Pipe) → sofort `DaemonNotFoundError`.
- **Autostart:** `uix_exe` → `UIX_EXE` → `uix.exe` in einem `PATH`-Verzeichnis (eigene Suche: nie das Arbeitsverzeichnis, nie
  `uix.cmd`/`.bat`) → `artifacts/bin/Uix.Cli/{debug,release}/uix.exe` im Repo (`repo=`, sonst das
  Repo, in dem das Paket liegt, oder eines über dem Arbeitsverzeichnis, erkannt an `Uix.slnx`). `UIX_EXE` auf eine fehlende Datei ist
  ein Fehler, kein stilles Weitersuchen. `system.hello` bekommt mindestens 2 s, auch wenn Discovery/Start das Budget fast verbraucht
  haben; ein Daemon, der `hello` nie beantwortet, endet damit spätestens nach `max(timeout, 2 s)`.
- **Transport:** Leser- und Schreiber-Thread auf demselben Overlapped-Handle, beide warten per `WaitForMultipleObjects` auf ihr
  I/O-Event und ein gemeinsames Stop-Event. `send()` reiht nur ein (ein Aufrufer blockiert nie an einer vollen Pipe, `timeout=` greift
  also auch dann). `close()` lässt bereits eingereihte Nachrichten (z. B. das `$/cancelRequest` eines gerade abgelaufenen Aufrufs)
  noch bis zu 200 ms hinaus, setzt dann das Stop-Event, ruft `CancelIoEx` und wartet höchstens 2 s auf die Threads (Daemon-Threads,
  blockieren also nie das Prozessende); Handles werden erst geschlossen, wenn beide Threads beendet sind (OVERLAPPED-Puffer).
  Wartende Aufrufe prüfen `cancel`, Frist und Strg+C alle 20 ms. Ein Aufruf aus einem Notification-Callback (Leser-Thread) wirft
  `RuntimeError` statt zu verklemmen; `close()` aus einem Callback übergibt Join und Freigabe an einen eigenen Thread.
  `notifications()`-Queues lassen sich per `remove_notifications(queue)` abmelden. `CreateFileW` mit `SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION`
  (der Daemon darf den Client nicht impersonieren).
- **`wait_for`:** pro Poll `selector.validate` mit `maxResults` 1 (bei `unique` 2), `timeoutMs` = Restzeit (50 ms … 5 s) und
  Client-Frist = Restzeit + 250 ms. Ein daemonseitiges `Timeout` zählt als „noch nicht“, Syntax-, `InvalidParams`- und
  `UnsupportedTech`-Fehler werden sofort geworfen; semantische Fehler (Diagnosen mit `severity: error`, z. B. ungültige Regex) als
  `SelectorSyntaxError` mit Code und Position der Diagnose.
- **pytest:** Fixtures `uix_client` (Session), `wait_for`, `wait_for_gone`; Optionen `--uix-pipe`, `--uix-no-autostart`,
  `--uix-connect-timeout`.
- **Tests:** `python/tests` (`unittest`): Typen/Fehler/Discovery/Autostart ohne Daemon; `test_fake_daemon` gegen einen `TestDaemon`
  mit zwei Test-Hooks (`tree.ancestors` von `e:104` hängt bis zum Abbruch und wird gezählt; `highlight.show` mit Label
  `test:children=N` ändert die Zahl der Fake-Buttons, damit `wait_for` etwas zum Warten hat); `test_mute_daemon` gegen einen Pipe-Server,
  der nur `hello` (bzw. gar nichts) beantwortet; `test_desktop` gegen den echten Daemon (Autostart über `UIX_EXE`) und die TestApp;
  `tests/pytest_suite` für das Plugin (inkl. „ohne Opt-in keine Fixture“ per `pytester`). Gestartet werden sie von
  `tests/Uix.Python.Tests` (kein Desktop) und `PythonClientDesktopTests` (`Uix.Cli.Tests`); ein .NET-Test baut zudem ein Wheel,
  installiert es per `pip install --no-index` in ein frisches venv (danach nur `pip` und `uix-client` installiert) und lässt die Tests
  dort gegen das installierte Paket laufen (AK-P1). `pip install ./python` selbst braucht in einem frischen venv `setuptools` aus dem
  Index (Build-Isolation) – nur zur Build-Zeit.

## 10. Akzeptanzkriterien Phase 2
- **AK-S1 Screenshot:** `uix screenshot` einer Farbfläche der WPF-TestApp liefert ein PNG mit den erwarteten Farben in allen vier
  Quadranten (Ausrichtung geprüft), auch mit aktivem Highlight genau darüber (Overlay nicht im Bild); `maxDimension` wird eingehalten;
  Verdeckung wird als `occluded` gemeldet. Manuell zusätzlich auf zwei Monitoren mit 100 %/150 % DPI.
- **AK-S2 MCP:** `uix_element_screenshot` liefert ein `ImageContent` (`image/png`) und einen Text; `structuredContent` enthält kein `data`.
  Manuell: Claude Code zeigt bzw. beschreibt das Bild.
- **AK-S3 Inspector:** Die Auswahl eines Elements zeigt die Vorschau; die Build-CSP ist unverändert.
- **AK-F1 Fuzzy:** `~=` findet Tippfehler- und Umlautvarianten der TestApp-Beschriftungen mit dem Default 0.8 und verfehlt deutlich
  andere Texte; Schwellwert und ` i` wirken wie spezifiziert; Panel und Tokenizer kennen `~=`.
- **AK-F2 Kompatibilität:** Alle bestehenden Parser-, Matcher-, Generator- und Contract-Tests bleiben unverändert grün (v1-Selektoren:
  gleiche Treffer, gleiche Reihenfolge, gleiche kanonische Form).
- **AK-A1 Anker:** `edit:right-of(text[name="…"])` und `edit:below(…)` treffen die namenlosen Felder des TestApp-Formulars eindeutig; der
  Generator erzeugt dafür `labeledby` (wo gesetzt) bzw. Anker statt reinem `:nth(n)`; AK3 (SPEC §4) bleibt erfüllt.
- **AK-A2 Anker-Pick:** Im Inspector fügt „Pick anchor“ einen Anker hinzu; der Text aktualisiert sich in ≤ 100 ms, die Validierung folgt.
- **AK-P1 Python:** In einem frischen venv installiert `pip install ./python` ohne weitere Pakete; ein Skript verbindet sich (mit
  Autostart), validiert, wartet per `wait_for`, nimmt einen Screenshot auf und erhält typisierte Exceptions (`SelectorSyntaxError` mit
  Position, `ElementStaleError`). Ein abgebrochener Aufruf kehrt in ≤ 100 ms zurück, auch wenn der Daemon nicht antwortet.
- **AK-P2 Typen:** Die generierten Python-Typen entsprechen dem Schema (Contract-Test, `--check`).

## 11. Nicht-funktionale Anforderungen (zusätzlich zu SPEC §8)
- `element.screenshot` für einen Full-HD-Bereich inklusive PNG ≤ 300 ms (Richtwert, gemessen in S10), kleine Elemente ≤ 50 ms.
- Fuzzy: 10 000 Vergleiche von Werten mit 64 Zeichen ≤ 100 ms (Core-Test).
- Anker: höchstens ein zusätzlicher Treiberaufruf pro Kontext und Anker-Pseudo; Generator-Budgets unverändert.
- Python: `Client.connect` gegen einen laufenden Daemon ≤ 200 ms.

## 12. Definition of Done Phase 2
Alle Slices S10, S11, S12a, S12b, S13 umgesetzt; AK-S1…AK-P2 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-,
Desktop- und CLI-Tests grün; rein visuelle Prüfungen in `docs/manual-tests.md` gesammelt (manueller Endtest am Ende, zusammen mit dem
offenen Endtest von Phase 1); `SPEC.md`, `docs/ARCHITECTURE.md` und `CLAUDE.md` entsprechen dem Code.

## 13. Offene Fragen
- ~~Ob `WDA_EXCLUDEFROMCAPTURE` mit Color-Key-Layered-Windows zuverlässig wirkt~~ – in S10 geklärt: ja, für Rahmen (Color-Key) und Label
  (Alpha), abgesichert durch `ScreenshotDesktopTests` mit Gegenprobe; der Hide/`DwmFlush`-Fallback war nicht nötig. Scheitert
  `SetWindowDisplayAffinity` doch einmal, schreibt der Daemon eine Warnung ins Log.
- Ob Claude Code `ImageContent` aus MCP-Tools an das Modell gibt, wird im manuellen Endtest bestätigt (S10-Eintrag in `manual-tests.md`).
- Kosten von `labeledby` in großen Formularen (zusätzlicher Roundtrip pro Element mit `LabeledBy`) – gemessen in S12a.
