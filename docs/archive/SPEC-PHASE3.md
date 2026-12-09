# SPEC – Uix Phase 3 (Multi-Tech: Driver-Router, CDP, MSAA/IA2, Java Access Bridge)

> **Archiviert – konsolidiert in [`SPEC.md`](../../SPEC.md)** (v1.0, S31, 2026-12-09). Dieses Dokument bleibt unverändert als historischer Stand erhalten; maßgeblich ist allein `SPEC.md`. Die Abschnittsnummern hier sind die alten – `SPEC.md` Anhang A nennt zu jedem Abschnitt den neuen Ort.

Status: v0.5 · 2026-12-03 · S14–S18 umgesetzt, Phase 3 automatisiert fertig (S15 präzisiert §3.2 und §6 nach Befunden in Edge 139, S16 präzisiert §7, S17 präzisiert §8, S18 präzisiert §5.2, §9–§11 und §13) · verbindlich für Phase 3, ergänzt `SPEC.md` (v0.7) und `docs/SPEC-PHASE2.md`
(v0.6). Bei Widerspruch gilt für Phase-3-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den beiden
anderen. Die Übernahme von Phase 2 und 3 in `SPEC.md` folgt nach dem gesammelten manuellen Endtest.

## 1. Umfang
| ID | Feature | Slice |
|----|---------|-------|
| F13 | **Driver-Router und Multi-Tech-Selektoren:** mehrere Treiber im Daemon, Handle-Registry `(tech, identity)`, Claims pro Fenster, Baum über Treibergrenzen (Stitching), Übergabe im Picker, aktiver Technologie-Wechsel `tech::` und Punkt-Namensräume (`attr.*`) in `Uix.Core`, Präsenzfilter `[key]` | S14 |
| F14 | **Chromium/CDP-Treiber** (`Uix.Driver.Cdp`): eigener schlanker CDP-Client (`ClientWebSocket` + `System.Text.Json`), DOM inkl. Shadow-DOM und iFrames/OOPIF, `attr.*`, CSS-Pixel → physische Pixel | S15 |
| F15 | **MSAA/IAccessible2-Treiber** (`Uix.Driver.Msaa`): `oleacc.dll` (`IAccessible` inkl. `ChildId`) und IA2 über `IServiceProvider` | S16 |
| F16 | **Java-Access-Bridge-Treiber** (`Uix.Driver.Java`): Swing/AWT über `WindowsAccessBridge-64.dll` auf eigenem Message-Loop-Thread, Diagnose für 32-Bit-JVMs und abgeschaltete Bridge | S17 |
| F17 | **Multi-Tech-Inspector und Abschluss:** Tech-Badges, „Inspect with …“, `attr.*`/`[key]` im Attribut-Panel, Cross-Tech-Generator im Inspector, MCP-Syntaxhilfe, Python-Client, Akzeptanz Phase 3 | S18 |

**Out of scope Phase 3:** SAP GUI Scripting, Browser-Extension (nur direktes CDP), UIA-Events/Auto-Refresh, Aktions-API (Phase 4),
32-Bit-Helper-Prozess für 32-Bit-JVMs, Starten/Beenden/Konfigurieren von Browsern oder JVMs durch Uix, JavaFX über die Access Bridge
(JavaFX stellt unter Windows UIA bereit und ist damit über den UIA-Treiber abgedeckt).

## 2. Versionierung und Kompatibilität
- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  `NodeSummary.tech`, `ModelSegment.tech`, `system.hello.drivers` und der Fehlercode `UnsupportedTech` (-32007) gibt es seit v1.
- **Kompatibilitätsgarantie:** Jeder Selektor ohne `tech::`-Präfix ist reines UIA und liefert dieselben Treffer in derselben
  Reihenfolge wie in Phase 2 – es gibt keine automatische Umleitung auf andere Treiber.
- Für v1-Clients sichtbar sind nur: zusätzliche Kinder mit `tech ≠ "uia"` in `tree.children` eines Andockpunkts (§3.4) und Treffer
  anderer Treiber bei `element.fromPoint`/Picker in Fenstern, die ein Treiber als `primary` beansprucht (Java, §3.2). Beides decken die
  Forward-Compat-Regeln aus SPEC-PHASE2 §2 ab (unbekannte Felder, Enum-Werte und Diagnose-Codes tolerieren).
- Neue Capability `multitech` (S14): Tech-Wechsel, Namensräume, Präsenzfilter, Stitching. Welche Treiber bereit sind, meldet
  `system.hello` in `drivers` (nur bereite) und `driverStatus` (alle konfigurierten, mit Zustand).
- Ein Versionssprung auf 2 wäre nur nötig, wenn sich die Bedeutung eines bestehenden Felds ändert (z. B. mehrere Wurzeln in
  `tree.roots`, anderer Typ von `drivers`). Phase 3 vermeidet beides.

## 3. Treiber-Modell und Router
### 3.1 Treiber
- Ein Treiber hat einen `tech` (`uia`, `cdp`, `msaa`, `java`), ein Vokabular (Rollen, Keys, Namensräume), ein Generator-Profil und eine
  **Treiber-Wurzel** (UIA: der Desktop; Fremdtreiber: eine virtuelle Wurzel, deren Kinder die **Einstiegswurzeln** sind – CDP: das
  `#document` jeder Seite, Java: jedes Java-Top-Level-Fenster, MSAA: `OBJID_CLIENT` eines Fensters).
- `uia` ist der Host-Treiber (Default-Tech des ersten Segments, Wurzel von `tree.roots`). Alle anderen sind **Fremdtreiber**: Sie docken
  an ein Fenster (HWND) an, das UIA ebenfalls kennt.
- Treiber werden erst bei Bedarf geladen (CDP beim ersten Chromium-Fenster bzw. `cdp::`, Java beim ersten `SunAwt*`-Fenster bzw.
  `java::`, MSAA bei `msaa::`/„Inspect with MSAA“). Fehlt eine Voraussetzung (keine `WindowsAccessBridge-64.dll`, kein CDP-Endpoint),
  meldet `driverStatus` `unavailable` mit Grund; der Daemon startet trotzdem.

### 3.2 Claims und Vorrang
Jeder Fremdtreiber beantwortet für ein HWND einen **Claim**: `none`, `supplement` (der Treiber sieht den Inhalt zusätzlich zu UIA)
oder `primary` (UIA sieht den Inhalt nicht sinnvoll). Claims sind billig (Fensterklasse und Prozess, höchstens ein schneller Aufruf)
und werden pro HWND gecacht (gültig solange `IsWindow`, PID und Klasse gleich bleiben; negative Claims höchstens 5 s, weil Endpoints
und JVMs später erscheinen können).

| Paar | Claim | Picker/`fromPoint` ohne `tech` | Baum (Stitching) | Selektoren | Fallback |
|---|---|---|---|---|---|
| UIA vs. Java (`SunAwt*`-Fenster, `isJavaWindow`) | `primary` | **Java** | Java-Einstiegswurzel als Kind des Fensters | `java::` | Bridge fehlt/aus/32 Bit → UIA plus Hinweis (`driverStatus`, Log) |
| UIA vs. CDP (äußerstes Fenster des Browser-Prozesses, das ein Render-Widget `Chrome_RenderWidgetHostHWND` enthält: Edge/Chrome das Top-Level-Fenster, WebView2 dessen `Chrome_WidgetWin_*`-Kind)¹ | `supplement`, nur mit Endpoint | **UIA** (unverändert) | `#document` jeder Seite als Kind dieses Fensters | `cdp::` | Endpoint weg → UIA, `PartialResult` |
| UIA vs. MSAA | `supplement`, ohne Stitching | **UIA** | kein automatisches Stitching (der UIA-MSAA-Proxy zeigt dasselbe) | `msaa::` | – |

¹ S15: Das Render-Widget hat in Chromium (Edge 139) **kein eigenes UIA-Element** – Chromium hängt sein UIA-Fragment (`document`,
`aid=RootWebArea`, ohne HWND) in den Views-Baum des Top-Level-Fensters. Andockpunkt ist deshalb das nächste Fenster mit eigenem
UIA-Element: das äußerste Fenster desselben Prozesses über dem Render-Widget. Das Render-Widget bleibt die Quelle des Viewport-Ursprungs.

- Mit `tech` (`picker.start { tech }`, `element.fromPoint { tech }`, „Inspect with …“) wird ausdrücklich ein Treiber gewählt (§3.5).
- Scheitert ein Fremdtreiber beim Hit-Test (Fehler, Timeout), nimmt der Picker still das UIA-Ergebnis (Log-Warnung einmal pro Fenster).

### 3.3 Registry
- `elementId`s bleiben opak (`e:<n>`); ein Eintrag gehört zu `(tech, identity)`. `identity` ist pro Treiber eindeutig und für die
  Lebensdauer des Elements stabil (UIA: RuntimeId; CDP: `endpoint/targetId/backendNodeId`; MSAA: IA2-`uniqueID`, sonst HWND + `ChildId`,
  sonst Strukturpfad ab dem nächsten HWND; Java: kanonisiert per `isSameObject`).
- Obergrenze 4096 Einträge über alle Treiber, LRU. Verdrängte oder als veraltet erkannte Einträge geben ihr natives Handle frei –
  auf dem Thread, dem es gehört (Java: `releaseJavaObject`; COM: `Release` auf der STA-Lane).

### 3.4 Baum über Treibergrenzen (Stitching)
- **Andockpunkt** eines Fremdtreibers für ein HWND `H` ist das UIA-Element von `H` (`ElementFromHandle(H)`, dessen
  `NativeWindowHandle == H`).
- `tree.children` eines Andockpunkts: zuerst seine UIA-Kinder, danach die Einstiegswurzeln aller Treiber, die `H` beanspruchen und
  Stitching erlauben (§3.2), in der Reihenfolge `java`, `cdp`. `total` zählt alle; Paging läuft über die zusammengesetzte Liste.
- `tree.children` eines Fremdknotens: die Kinder im Fremdtreiber (`view`-Abbildung pro Treiber, §6–§8).
- `tree.ancestors` eines Fremdknotens: der UIA-Pfad bis zum Andockpunkt, dann der Fremdpfad ab der Einstiegswurzel bis zum Element.
- `NodeSummary.alternateTechs` (neu, optional) nennt am Andockpunkt die Treiber, die sein HWND beanspruchen (auch ohne Stitching,
  z. B. `msaa`), damit Clients „Inspect with …“ anbieten können.
- `tree.roots` bleibt **eine** Wurzel: der UIA-Desktop.

### 3.5 Picker und `element.fromPoint`
1. `WindowFromPoint` liefert das HWND unter dem Punkt (nur ein Routing-Hinweis), der Claim-Cache die Claims für es und seine
   Vorfahren-Fenster.
2. Ohne `tech`: Ein `primary`-Claim gewinnt, sonst UIA (wie bisher). Mit `tech`:
   - `element.fromPoint { tech }` ist **streng**: das Element dieses Treibers oder `NotFound`; ein unbekannter oder nicht bereiter Treiber
     ergibt `UnsupportedTech` (-32007) mit Hinweis.
   - `picker.start { tech }` ist eine **Vorliebe**: Wo der Treiber nichts liefert, zeigt der Picker das UIA-Element (der Picker soll immer
     etwas zeigen).
3. Die 150-ms-Verwerfregel, das 3-s-Pick-Budget, das Schlucken von Klick und `Esc` und die Sicherheitsregel bei Verbindungsende gelten
   unverändert. Das Overlay-Label nennt den Tech, wenn er nicht `uia` ist (`java · button · OK`).
4. `picker.picked.ancestors` ist der gestitchte Pfad (§3.4), `selector`/`model` kommen aus dem Cross-Tech-Generator (§5).

## 4. Selektor-Sprache v3
### 4.1 Grammatik (Änderungen gegenüber SPEC-PHASE2 §4.1 fett)
```
segment     := [tech '::'] (role | '*') filters? spatial* nth?
filter      := key op string [threshold] [' i']
             | **key**                                                ; neu: Präsenzfilter
key         := ident ('.' ident)*                                     ; Namensraum = erster Teil, z. B. attr.data-testid
tech, role, op, threshold, spatial, anchor, nth, ident, string        wie Phase 2
```
- `[key]` ohne Operator ist neu (vorher Syntaxfehler „expected operator“). ` i` und ein Schwellwert sind beim Präsenzfilter nicht
  erlaubt. Kanonisch steht er ohne Leerzeichen: `[attr.disabled]`, in der normalen Key-Reihenfolge zwischen den anderen Filtern.
- Attributnamen, die kein `ident` sind (`xlink:href`, `@click`, `:prop`), sind nicht adressierbar (dokumentierte Grenze).

### 4.2 Technologie-Wechsel `tech::`
- Vererbung wie SPEC §5.3: Ein Präfix gilt für sein Segment und alle folgenden; ohne Präfix erbt ein Segment den Tech des vorigen, das
  erste Segment hat `uia`. Der Formatter schreibt ein Präfix nur, wo sich der Tech ändert.
- **Erlaubte Wechsel:** Ein Wechsel von A nach B ist erlaubt, wenn der Treiber B an A andocken kann (`CanAttachTo(A)`). In Phase 3:
  `uia → cdp`, `uia → msaa`, `uia → java`. Alle anderen Wechsel (auch Rückwechsel `cdp::… >> uia::…`) sind ein Fehler
  `UnsupportedTech` am Präfix. Ein unbekannter Tech ebenfalls; ein bekannter, aber nicht bereiter Treiber ergibt den Fehler
  `TechUnavailable` (Meldung mit dem Grund aus `driverStatus`). Mit Fehlern wird nichts ausgewertet (`count: 0`).
- **Auswertung über die Grenze:** Die Kontexte des Segments nach dem Wechsel sind wie immer die Treffer des vorigen Segments (Hosts).
  Für jeden Host liefert B die **Einstiegswurzeln** unter ihm, und das Segment wird relativ zu ihnen ausgewertet:
  - `host >> B::x` – `x` unter **allen** Einstiegswurzeln, deren Andockpunkt im HWND-Teilbaum des Hosts liegt (Host = Fenster: alle
    Seiten/Java-Fenster darin), jeweils alle Nachfahren.
  - `host > B::x` – `x` unter den Einstiegswurzeln, deren Andockpunkt **der Host selbst** ist, jeweils nur deren Kinder.
  - Die Einstiegswurzeln selbst sind in Selektoren **transparent** (nicht matchbar, wie der Desktop); im Baum erscheinen sie (§3.4).
  - Die Einstiegswurzeln eines Hosts sind disjunkt; ihre Treffer stehen in der Reihenfolge der Wurzeln (Treiber-Reihenfolge, dann
    Dokumentreihenfolge). `:nth(n)` zählt **pro Host**, über alle seine Einstiegswurzeln. Treffer, die über zwei Hosts erreicht werden,
    zählen einmal (Deduplizierung per `(tech, identity)`).
  - Findet B unter keinem Host eine Einstiegswurzel, hat das Segment keine Treffer, und es gibt die Warnung `NoForeignContent` am
    Präfix (z. B. „No cdp content below the matches of the previous segment – is the browser started with a remote debugging port?“).
- **Erstes Segment mit Präfix** (`java::frame[name="Kunden"] >> button`, `>> cdp::input[attr.id="q"]`): Kontext ist die Treiber-Wurzel
  von B. Ohne führendes `>>` trifft es die Einstiegswurzeln selbst (wie Top-Level-Fenster bei UIA), mit `>>` alle Nachfahren aller
  Einstiegswurzeln.
- Treiber, deren Fremdinhalt nicht erreichbar ist (Endpoint weg, JVM hängt), liefern für den betroffenen Host keine Kandidaten und eine
  Warnung `PartialResult` (wie hängende Fenster in Phase 1).

### 4.3 Namensräume und `attr.*`
- Ein Key mit Punkt gehört zu einem Namensraum (erster Teil). Treiber deklarieren ihre Namensräume im Vokabular; jeder Key
  `ns.<rest>` eines deklarierten Namensraums ist bekannt (kein `UnknownKey`), wenn `<rest>` nicht leer ist.
- **`attr`** = freie Attribute des Elements: CDP – die HTML-Attribute (`attr.id`, `attr.class`, `attr.data-testid`, `attr.href`, …);
  MSAA – die IA2-Objektattribute (`IAccessible2::attributes`). UIA und Java haben keinen Namensraum `attr` (`UnknownKey`).
- Vergleich der Key-Namen nach dem Vokabular des Treibers (CDP: case-insensitiv, kanonisch klein). Werte vergleichen wie alle Filter
  (ordinal, ` i` für case-insensitiv). Ein fehlendes Attribut gilt wie in v1 als leerer String.
- **Kanonische Reihenfolge:** feste Keys des Treibers in Vokabular-Reihenfolge, danach alle anderen (Namensraum-Keys) alphabetisch.
- Das Modell (§5.2) listet neben den festen Keys die Namensraum-Attribute, die das Element hat (alphabetisch, höchstens 32, Werte bis
  1024 Zeichen; der Treiber kann einzelne ausnehmen, CDP z. B. `attr.style`).

### 4.4 Präsenzfilter `[key]`
- Trifft, wenn das Element das Attribut **hat**, auch mit leerem Wert (boolesche HTML-Attribute wie `disabled`, `hidden`,
  `aria-checked=""`). Grundlage ist die Unterscheidung „fehlt“ (`INode.GetAttribute` = `null`) vs. „leer“ (`""`); bei Treibern ohne
  diese Unterscheidung (UIA) heißt `[aid]` „AutomationId nicht leer“.
- `!` davor gibt es nicht; „fehlt“ schreibt man wie bisher als `[key=""]` (trifft fehlende und leere Werte).
- Neuer Operator im Modell: `FilterOp.exists` mit `value: ""`.

### 4.5 Räumliche Anker und Tech
- Ein Anker-Selektor erbt den Tech seines Trägersegments. Ein Präfix im Anker ist nur erlaubt, wenn es diesem Tech entspricht
  (redundant, der Formatter lässt es weg); sonst `UnsupportedTech` am Anker-Präfix.
- Anker werden wie in Phase 2 pro Kontext des Segments ausgewertet. Ist das Segment das erste nach einem Wechsel, ist der Kontext der
  UIA-Host, und der Anker sucht – weil er den Fremd-Tech erbt – über die Einstiegswurzeln **im Fremdinhalt unter dem Host**
  (`window >> cdp::input:right-of(label[attr.for="email"])` sucht das Label im DOM des Fensters, nicht in UIA).
- Die Geometrie ist unverändert (physische Pixel). Fremdtreiber liefern Rechtecke in physischen Pixeln; nicht sichtbare Elemente
  (Hintergrund-Tab, außerhalb des Viewports, `display:none`, Java `!showing`) sind `isOffscreen` und gehen unter `MissingBounds`.
- `selector.anchor`: Ziel und Anker müssen denselben Tech haben, sonst `InvalidParams`.

### 4.6 Beispiele
```
window[process="msedge.exe"] >> cdp::button[attr.data-testid="save"]
window[process="msedge.exe"] >> cdp::input[attr.type="checkbox", attr.disabled]
window[process="Uix.TestApp.Swing.exe"] >> java::push-button[name="OK"]
window[class="TFormMain"] >> msaa::list-item[name="Rechnung 2024"]
>> cdp::a[attr.href$="/impressum"]
window[process="msedge.exe"] >> cdp::input:right-of(label[attr.for="email"])
```

## 5. Generator und SelectorModel über Tech-Grenzen
### 5.1 Kette
- Die Kette eines Fremdelements ist der UIA-Pfad vom Top-Level-Fenster bis zum **Andockpunkt**, gefolgt vom Fremdpfad **ohne**
  Einstiegswurzel bis zum Element. Zwischen Andockpunkt und erstem Fremdsegment gilt damit genau die `>`-Semantik von §4.2.
- Eine Einstiegswurzel selbst ist nicht adressierbar (`selector.generate` → `InvalidParams` mit Hinweis), ebenso die Treiber-Wurzel.

### 5.2 Generator
- Anker (Fenster) wie SPEC §5.5 mit dem Profil des Host-Treibers (UWP-Regel inklusive). Zielsegment mit dem Profil des Treibers des
  Ziels (CDP z. B. `attr.data-testid` → `attr.id` → `name` → …; Details in §6). Zwischenanker dürfen aus beiden Teilen der Kette kommen
  (Profil des jeweiligen Treibers).
- Über die Grenze verwendet der Generator `>>`, außer das Fremdsegment ist direktes Kind einer Einstiegswurzel und der Andockpunkt ist
  im Selektor enthalten (dann `>`). Gezählt und positioniert wird wie in Phase 2 mit genau dem Kombinator des fertigen Selektors.
- Liegen mehrere Andockpunkte desselben Treibers im Fenster (zwei WebView2) und ist das Ziel deshalb nicht eindeutig, wird der
  Andockpunkt (UIA-Segment) wie ein Zwischenanker aufgenommen.
- Schritt 4b (räumliche Anker) nutzt die Label-Rollen des Ziel-Treibers im Fremdinhalt unter dem Fenster.
- S18: Für UIA-Elemente in Chromium-Inhalt mit erreichbarem Endpoint liefert der Generator zusätzlich eine CDP-Variante als
  Alternative (`alternatives`), ohne den UIA-Selektor zu ersetzen. Umsetzung: nur in `selector.generate` (nicht im Picker-Budget);
  Bedingungen: Element des Host-Treibers mit `fw = "Chrome"`, sichtbares Rechteck, Treiber `cdp` bereit; strenger Hit-Test
  `cdp` auf die Elementmitte, das CDP-Element muss das UIA-Rechteck auf ≤ 3 px treffen und einen **eindeutigen** Selektor ergeben.
  Die CDP-Variante steht dann an erster Stelle der Alternativen (höchstens drei). Eigenes Budget 1,5 s; Fehler oder Zeitablauf
  lassen nur die Variante weg, nie den UIA-Selektor.

### 5.3 SelectorModel
- `ModelSegment.tech` trägt pro Segment den Tech; `selector.build` schreibt Präfixe nur bei Wechseln. Die Zuordnung Text → Panel
  (`selector.model { text }`) verlangt für ein Segment denselben Tech wie das Kettenelement.
- `ModelAttribute.op` kann `exists` sein (dann `value: ""`).

## 6. CDP-Treiber (S15)
- **Discovery** (nur Loopback): (1) `%LOCALAPPDATA%\Uix\config.json` (`drivers.cdp.endpoints: ["http://127.0.0.1:9222"]`) und
  `UIX_CDP_ENDPOINTS` (Liste, `;`/`,` getrennt); (2) automatisch: Prozess des Chromium-Fensters → lauschende Loopback-Ports dieses Prozesses
  (`GetExtendedTcpTable`) → `GET /json/version` (300 ms; akzeptiert nur `ws://<loopback>:<derselbe Port>/devtools/browser/…`), Ergebnis
  pro Port und Prozess gecacht (positiv, solange der Port lauscht; negativ 5 s); (3) `DevToolsActivePort` der Profilordner aus
  `drivers.cdp.userDataDirs`. Weitere Schlüssel: `drivers.cdp.enabled` (`false` → `driverStatus` `disabled`), `drivers.cdp.autoDiscover`
  (`false` → nur (1) und (3)). Nicht-Loopback-Einträge werden verworfen und im Daemon-Log gemeldet. Uix startet, beendet oder konfiguriert
  nie einen Browser. Ohne Endpoint ist der Treiber `unavailable`, `driverStatus.detail` nennt den Weg: Start mit
  `--remote-debugging-port=0 --user-data-dir=…` (Chrome/Edge ab 136 ignorieren den Port mit dem Standardprofil); WebView2 über
  `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`; bereit nennt es die Endpoints. Ein **konfigurierter** Endpoint, der nicht antwortet, erscheint
  im `detail` und bei Suchen ab der Treiber-Wurzel als `PartialResult`.
- **Nur lesend:** Allowlist der CDP-Methoden (u. a. `Target.*` für Ziele und Sessions, `DOM.getDocument/describeNode/getBoxModel/
  getContentQuads/getNodeForLocation/getFrameOwner`, `DOMSnapshot.captureSnapshot`, `Accessibility.getPartialAXTree/queryAXTree`,
  `Page.getLayoutMetrics/getFrameTree`, `Browser.getVersion/getWindowForTarget`, `DOM.disable` nach jedem Snapshot);
  `Runtime.evaluate` nur mit festen Ausdrücken und `throwOnSideEffect: true`, `Target.setAutoAttach` nur mit
  `waitForDebuggerOnStart: false`, `Target.attachToTarget` nur flach. Nie `Input.*`, `Page.navigate`, `Overlay.*`, `Emulation.*`. Highlights macht das eigene Overlay.
- **Vokabular:** Rolle = Tag-Name klein (`div`, `input`, `my-widget`; unbekannte Rollen mit Bindestrich – Custom Elements – ohne
  Warnung); `#shadow-root` als Pseudo-Knoten mit Rolle `shadow-root` (offene und geschlossene gleich, User-Agent-Shadow-DOM ausgeblendet);
  Einstiegswurzel `#document` (Rolle `document`, Identität = die Seite, bleibt über Navigationen gleich); Dokumente von Frames ebenfalls
  `document`. Keys: `name` (berechneter Accessible Name, `Accessibility.getPartialAXTree`, nur gelesen, wenn ein Filter oder der
  Generator ihn braucht), `text` (die direkten Textknoten, Leerraum zusammengefasst, höchstens 200 Zeichen), `axrole` (berechnete
  ARIA-Rolle, bei Bedarf), `frame` (URL des Dokuments), Namensraum `attr`. In `NodeSummary`: `name` = kurzes Label (`aria-label`, Text,
  `title`, `alt`, `placeholder`; Einstiegswurzel: Seitentitel), `aid` = `attr.id`, `class` = `attr.class`, `fw` = `dom`. Generator-Profil: `attr.data-testid`, `attr.data-test`,
  `attr.data-qa`, `attr.id`, `name`, `attr.name`, `attr.aria-label`, `text`, `attr.href`; flüchtige Werte (React `:r1:`, `ember123`,
  CSS-Module-Hashes) meidet er.
- **Bäume:** `control` (auch `content`) = Elemente, Dokumente und Shadow-Roots, ohne `head`, `script`, `style`, `template` samt Inhalt
  (Text steht im Key `text`); `raw` = alle Knoten aus `DOM.getDocument` (Doctype, Textknoten, Kommentare; Chromium lässt reine
  Leerraum-Texte schon weg). Selektoren nutzen `control`. `>>` durchquert Shadow-Roots und iFrames (same-origin und OOPIF); in der Kette
  liegt das Frame-Dokument zwischen `iframe` und `html`.
- **Ziele ↔ Fenster:** Seiten einer Browser-Instanz werden ihren Fenstern über mehrere Signale zugeordnet (ohne UIA): eine sichtbare
  Seite (`document.visibilityState`) dem sichtbaren Render-Widget des Prozesses, dessen Client-Größe ihrem Viewport (`innerWidth ·
  devicePixelRatio`) entspricht; Gleichstände entscheidet das Fenster der Seite (`Browser.getWindowForTarget`, Bounds gegen
  `GetWindowRect`). Nicht sichtbare Seiten (Hintergrund-Tabs; Chromium hält für sie ein unsichtbares Render-Widget, das UIA nicht zeigt)
  docken am Fenster ihres Chromium-Fensters an und sind Einstiegswurzeln mit `isOffscreen` ohne Rechteck; eine Seite, die nicht antwortet,
  bekommt das freie sichtbare Widget ihres Fensters.
- **Koordinaten:** `physisch = Viewport-Ursprung (Client-Bereich des Render-Widgets, = UIA-Rechteck des Chromium-Dokuments) + (CSS-Quad − Offset des Visual Viewports) ·
  Visual-Scale · devicePixelRatio`; `devicePixelRatio` (DPI × Browser-Zoom) wird pro Auswertung frisch gelesen. Ein PerMonitorV2-Fenster
  hat eine DPI, die Abbildung ist linear – auch über zwei Monitore. Gerundet wird nach außen (links/oben abrunden, rechts/unten
  aufrunden), wie UIA. Same-origin-iFrames liefern schon Hauptframe-Koordinaten; OOPIF: Quads relativ zum eigenen Frame plus Versatz der
  Content-Box des besitzenden `iframe` (`DOM.getBoxModel` des Owners, dessen `frameId` die Target-Id des OOPIF ist; rekursiv).
  CSS-Transforms an iFrames und Pinch-Zoom: best effort. Die Rechtecke kommen gebündelt aus einem `DOMSnapshot.captureSnapshot` pro
  Session: Sie sind **Geräte-Pixel** (CSS · devicePixelRatio) relativ zum eigenen Dokument, inklusive innerer Scroll-Container; der Scroll
  des Dokuments kommt aus demselben Snapshot. `isOffscreen`: Seite verborgen, kein Layout-Kasten (`display:none`) oder nichts sichtbar im
  Ausschnitt aus Viewport, umgebenden Frames und Scroll-Containern (`overflow` ≠ `visible`). UIA meldet für ein `iframe`-Element die
  Content-Box (es setzt das iFrame mit seinem Dokument gleich), CDP die Border-Box des Elements.
  (Bestätigt durch die Probe vor S14, `docs/ARCHITECTURE.md` §14.3, und AK-C2 in S15: ≤ 2 px Abweichung zu UIA bei Skalierung 1/1,5 und
  Zoom 100/125 %.)
- Fehler: Seite navigiert/geschlossen oder Browser beendet → `ElementStale` (ein Handle ist an die `loaderId` des Dokuments gebunden, weil
  Chromium die `backendNodeId`s nach einer Cross-Site-Navigation neu vergibt); Kommando > 2 s → `Timeout` nur für diese Seite, weitere
  Kommandos an sie schlagen danach sofort fehl, bis sie wieder antwortet; in Suchen werden hängende Seiten/Frames und nicht erreichbare
  Endpoints übersprungen (`PartialResult`).

## 7. MSAA/IA2-Treiber (S16)
- `oleacc.dll` über CsWin32 (`AccessibleObjectFromWindow`, `AccessibleChildren`, `WindowFromAccessibleObject`; Hit-Test über
  `WindowFromPoint` und `accHitTest`); IA2 über `IServiceProvider::QueryService(IID_IAccessible)` → `IAccessible2`/`IAccessible2_2`. Die
  IA2-Interfaces werden aus der öffentlichen IA2-IDL (BSD-3-Clause) als `[GeneratedComInterface]` deklariert; der prozessübergreifende
  Proxy (`ia2comproxy.dll`) gehört zu Windows. Fehlt IA2 (`E_NOINTERFACE`, `REGDB_E_IIDNOTREG`, kein `IServiceProvider`), arbeitet der
  Treiber still mit reinem MSAA; `driverStatus.detail` nennt, ob der IA2-Proxy registriert ist.
- **Nur lesend:** ausschließlich `get_*`-Getter, `accHitTest`, `accLocation`, `AccessibleChildren` und die IA2-Getter (`role`,
  `uniqueID`, `states`, `attributes`, `windowHandle`); nie `accDoDefaultAction`, `accSelect`, `put_*` oder `scrollTo` (Vertragstest).
- Vokabular: Rollen aus den `ROLE_SYSTEM_*`-Namen (nicht dem lokalisierten `GetRoleText`), klein mit Bindestrich (`push-button`,
  `list-item`, `outline-item`, `client`, `window`, …); eine reine IA2-Rolle (`IA2_ROLE_*` ab `0x401`, z. B. `heading`, `paragraph`)
  ersetzt die MSAA-Rolle, unbekannte Werte heißen `role-<n>`. Keys `name`, `value`, `description`, `class` (Fensterklasse des HWND),
  `childid` (nur bei einfachen Elementen), `process`, Namensraum `attr` (IA2-Objektattribute; Namen ohne Groß-/Kleinschreibung, Escapes
  `\\` `\:` `\;` `\,` `\=` aufgelöst; ein leerer Wert gilt als vorhanden, `[attr.x]` trifft).
- **Einstiegswurzeln und Anbindung:** Einstiegswurzel eines Fensters ist sein `OBJID_CLIENT`-Objekt (Rolle `client`, im Selektor
  transparent wie die anderen Einstiegswurzeln). `X > msaa::…` sucht unter dem Client des Fensters von `X`, `X >> msaa::…` ebenso; am
  Desktop (`>> msaa::…` ohne Fenster) sind es die Clients aller sichtbaren Top-Level-Fenster anderer Prozesse (je Fenster parallel, ein
  nicht antwortendes Fenster → `PartialResult`). MSAA bindet nur an UIA an (`CanAttachTo("uia")`).
- **Claims:** MSAA beansprucht jedes Fenster eines anderen Prozesses als `supplement` **ohne** Stitching: Der Baum und der Picker
  zeigen ohne Anfrage UIA, das Fenster nennt `msaa` in `alternateTechs`; MSAA-Inhalt gibt es über `msaa::`, `element.fromPoint
  { tech: "msaa" }` (streng) und `picker.start { tech: "msaa" }` (Vorliebe mit UIA-Ersatz).
- Einfache Elemente (`ChildId ≠ CHILDID_SELF`) sind eigene Knoten; ihre Kinder gibt es nicht.
- **Kindfenster:** Ein Objekt eines anderen HWND (z. B. das Fensterobjekt eines Win32-Kindfensters unter einem eigenen Client) beginnt
  einen neuen Strukturpfad an diesem HWND; dessen Client-Objekt wird wieder zur Pfadwurzel. Der Elementpfad (`tree.ancestors`) führt
  über die Fensterkette (Client → Fensterobjekt → Client …) bis zum Client des Top-Level-Fensters, damit Selektor, Generator und
  Hit-Test dasselbe Element meinen.
- **Identität:** IA2 `uniqueID` (pro Fenster) → bei einfachen Elementen Identität des Elternobjekts + `ChildId` → Strukturpfad
  (Fenster, Wurzel, Kindindizes, `ChildId`). Ein Handle trägt immer auch den Strukturpfad; ein ungebundener Handle wird darüber neu
  aufgelöst und gegen Rolle und `uniqueID` geprüft (sonst `ElementStale`). Gebunden (COM-Referenz gehalten) werden nur Elemente mit
  Objektidentität (`uniqueID`); Elemente mit Pfad- oder `ChildId`-Identität werden bei jedem Aufruf neu über den Pfad aufgelöst – eine
  gehaltene Referenz zeigte sonst weiter das alte Objekt, nachdem ein anderes seinen Platz übernommen hat.
- Generator: `attr.id` (IA2), `name`, `description`, dann `childid` (Position, aber stabil innerhalb einer Liste und auch für einfache
  Elemente), danach `:nth`/Anker wie bei UIA; Kette ab dem UIA-Fenster mit einem einzigen `msaa::`-Wechsel.
- `NodeSummary`: `aid` leer, `class` = Fensterklasse, `fw` = `msaa`; `element.properties` liefert die MSAA-Getter, Zustände,
  `ChildId`, Strukturpfad und bei IA2 `Ia2Role`, `Ia2UniqueId`, `Ia2States`, `Ia2Attributes` sowie jedes Attribut als `attr.*`.
- **Koordinaten:** `accLocation` liefert bei nicht per-Monitor-DPI-aware Servern logische Koordinaten; der Treiber rechnet sie über das
  Fenster des Elements in physische Pixel um (Hit-Tests umgekehrt). Ob ein Server logisch meldet, kalibriert der Treiber pro Fenster
  und Wurzel einmal: Weicht das `accLocation` der Wurzel um mehr als 2 px vom physischen Rechteck (`GetClientRect`/`GetWindowRect`) ab,
  wird umgerechnet (In-Process-Proxys und DPI-aware Server melden physisch). Per-Monitor-aware Fenster werden nie umgerechnet.
- Thread-Modell: STA-Lanes pro Prozess mit Message-Pump (MSAA-Objekte sind an ihr STA gebunden); Watchdog wie UIA, vor jedem Aufruf
  eine `WM_NULL`-Probe des Fensters (nicht antwortend → sofort `Timeout` bzw. übersprungen). Wird eine Lane aufgegeben, sind ihre
  Elemente veraltet und werden über den Strukturpfad neu aufgelöst. Kein Idle-Cleanup einer Lane, solange die Registry gebundene Elemente
  von ihr hält und der Zielprozess lebt (die Lane eines beendeten Prozesses schließt trotzdem und gibt ihre Referenzen dabei frei). Jede COM-Referenz wird auf ihrer eigenen Lane freigegeben (Verdrängung, Stale, Ende); Suchen der Selektor-Engine binden
  keine Referenzen, nur Inspektionsaufrufe (`tree.*`, `element.*`) auf registrierte Elemente.

## 8. Java-Access-Bridge-Treiber (S17)
- `WindowsAccessBridge-64.dll` wird zur Laufzeit geladen (System32, sonst die `bin`-Ordner registrierter JDKs) und nicht mitgeliefert;
  Aufrufe über `NativeLibrary` + Funktionszeiger (kein CsWin32: nicht in den Win32-Metadaten). `Windows_run()` läuft auf einem eigenen
  Thread mit dauerhafter Win32-Message-Loop (nie auf dem Overlay-/Hook-Thread). Erst beim ersten `SunAwt*`-Fenster bzw. `java::`.
- Eine abgeschaltete Bridge (kein `assistive_technologies=…AccessBridge` in der JVM) und 32-Bit-JVMs (`IsWow64Process2`) ergeben eine
  klare Diagnose (`driverStatus.detail`, Hinweis auf `jabswitch -enable` bzw. „32-Bit-Java wird in Phase 3 nicht unterstützt“); Uix
  ruft `jabswitch` nie selbst auf.
- Vokabular: Rolle aus `role_en_US`, klein mit Bindestrich (`push-button`, `text`, `page-tab`, `frame`, …); Keys `name`, `description`,
  `vname` (`getVirtualAccessibleName`, berechneter Name z. B. aus einem Label), `process`. Kein Namensraum `attr`.
- Referenzen (`JOBJECT64` + `vmID`) werden immer mit `releaseJavaObject` freigegeben; Identität per Kanonisierungstabelle mit
  `isSameObject`.
- Koordinaten: Kalibrierung pro Fenster (Bounds des Wurzel-Contexts gegen `GetWindowRect` des HWND ergeben Skalierung und Versatz).
- **Thread-Modell (Probe vor S14, `docs/ARCHITECTURE.md` §14.3):** Die DLL serialisiert alle Aufrufe global, und ein blockierter EDT
  einer JVM blockiert jeden Aufruf – auch an andere JVMs – ohne Timeout. Deshalb: ein Pump-Thread für `Windows_run`, ein einziger
  Aufruf-Thread mit Watchdog (1 s). Hängt ein Aufruf, schlagen alle weiteren Java-Aufrufe sofort mit `Timeout` fehl („Java Access Bridge
  busy: <Fenster> does not respond“), bis er zurückkehrt; andere Treiber sind nie betroffen. JDK 23 liefert bereits physische Pixel.
- **Präzisierungen aus S17:** Freigegeben wird ausschließlich auf dem Aufruf-Thread zwischen zwei Aufträgen; registrierte Elemente
  pinnen ihr Java-Objekt (die Registry meldet Speichern und Verwerfen, `IReleasableHandle.Retain`/`Release`). Swing erzeugt für
  Listen-, Combo- und Tabellenzellen bei jedem Aufruf ein neues Objekt; schlägt `isSameObject` fehl, gilt ein bekanntes Objekt mit
  gleichem Pfad, gleicher Rolle und gleichem Namen, das noch an derselben Stelle hängt, als dasselbe Element. Direkt nach dem Start der
  Bridge wird bis zu 1 s auf den Handshake der laufenden JVMs gewartet. `getAccessibleContextAt` kennt bei Swing nur Punkte, an denen
  die Maus war; der Hit-Test steigt deshalb zusätzlich selbst über die Rechtecke sichtbarer Kinder ab (mit einer Ebene Vorausschau für
  Reiter). `vname` wird nur gelesen, wenn ein Filter oder der Generator es braucht, und in `element.properties`. Ein `java::`-Selektor
  auf eine JVM ohne Bridge setzt dieselbe Diagnose wie ein Hover. Konfiguration: `drivers.java.enabled` in `config.json`.

## 9. Protokoll-Delta
| Änderung | Slice |
|---|---|
| Capability `multitech`; `drivers` listet nur bereite Treiber; neu `HelloResult.driverStatus?: DriverStatus[]` mit `DriverStatus { tech, state: DriverState, detail? }`, `DriverState = "ready" \| "unavailable" \| "disabled"` | S14 |
| `FilterOp.exists` (Präsenzfilter, `value: ""`) | S14 |
| `ElementFromPointParams.tech?` (streng), `PickerStartParams.tech?` (Vorliebe) | S14 |
| `NodeSummary.alternateTechs?: string[]` (am Andockpunkt) | S14 |
| Diagnosen `TechUnavailable` (error), `NoForeignContent` (warning); `UnsupportedTech` jetzt auch für unerlaubte Wechsel und Anker-Präfixe | S14 |
| Gestitchte Kinder in `tree.children` (in `total`), `tree.ancestors` über die Grenze | S14 |
| `aid`/`class`/`fw` pro Treiber belegt (CDP: `attr.id`, `attr.class`, `fw: "dom"`; MSAA: –, Fensterklasse, `fw: "msaa"`; Java: –, –, `fw: "java"`), keine neuen Felder | S15–S17 |
| ~~Optional `element.alternatives { elementId }`~~ – nicht nötig: „Inspect with …“ nutzt `fromPoint { tech }` auf die Elementmitte (S18) | – |

Jede Änderung folgt Invariante 11 (DTO → `tools/SchemaExport` → TS und Python → Protokoll-Tabelle → Contract-Snapshots). MCP: neues
Argument `tech` bei `uix_pick` und `uix_element_from_point` (mit `ToolArgument`-Beschreibung), Textzeile mit Tech-Präfix bei
`tech ≠ uia` (`e:42 cdp:input "E-Mail" …`), Kurzreferenz mit `tech::`, `attr.*` und `[key]`; die `instructions` bleiben < 4096 Zeichen.

## 10. CLI, MCP, Python
- CLI: `uix pick --tech T`, `uix at x y --tech T`, `uix tree` zeigt `tech` bei Fremdknoten, `uix status` zeigt `driverStatus`.
- MCP und Python: nur regenerierte Typen und die neuen optionalen Argumente; Python-Enums sind tolerant (`exists`).
- MCP (S18): Die `instructions` nennen die Fremdtreiber, den Tech-Präfix im Text (`e:42 cdp:button …`), `also:` am Andockpunkt,
  `uix_element_from_point { tech }` und `tech::` in Selektoren (weiterhin < 4096 Zeichen). `uix_tree_roots` hängt eine Zeile
  `Drivers: uia ready, cdp unavailable (…), …` aus `system.hello` an; die Beschreibungen von `uix_tree_children`,
  `uix_tree_ancestors`, `uix_element_properties` und `uix_selector_generate` sind treiberneutral bzw. erklären Fremdinhalt.

## 11. Inspector (S18)
- Tech-Badge an jedem Fremdknoten im Baum und an jedem Segment im Attribut-Panel; „Inspect with …“ an Knoten mit `alternateTechs`
  (über `element.fromPoint { tech }` auf die Elementmitte) und als Auswahl des Pickers.
- Attribut-Panel: `attr.*`-Attribute, Operator „exists“, Tech-Wechsel im Text nur über `selector.build`.
- Umsetzung:
  - Treiberstatus in der Fußzeile und im Status-Panel: bereite Treiber als Chips, andere mit Zustand (`cdp – unavailable`) und dem
    `detail` als Hinweis.
  - Baum: Badge `cdp`/`msaa`/`java` vor der Rolle, `+tech` für `alternateTechs`.
  - Ein Fremdelement, das `tree.children` nicht listet (MSAA ohne Stitching), wird beim Aufdecken unter seinem Fenster
    angehängt; Lücken desselben Treibers werden nie überbrückt.
  - Toolbar mit „Pick driver“ (Auto + Treiber; nicht bereite deaktiviert; nur mit Capability `multitech`) und je einem Knopf
    „Inspect with T“. Angeboten wird er für den Knoten und für Nachfahren desselben Treibers, deren Vorfahr `T` als `alternateTechs`
    trägt, und nur für bereite Treiber. Das Ergebnis wird aufgedeckt und bekommt einen generierten Selektor.
  - Ein Treffer in einem anderen Top-Level-Fenster (z. B. wenn der Inspector die Mitte verdeckt) wird mit einem Hinweis abgelehnt.
    Eine Antwort nach einer neuen Auswahl wird verworfen.
  - Kein Treffer an der Mitte → Hinweis statt Fehlerzustand.
  - Ein Anker-Pick bevorzugt den Tech seines Segments.
  - Tokenizer: Namensraum (`attr.`) eigens hervorgehoben.
  - „exists“ nur mit `multitech` (oder wenn schon gesetzt): kein Wertfeld, „Ignore case“ deaktiviert. Ein Wechsel merkt sich den
    alten Wert und stellt ihn beim Zurückwechseln wieder her.
  - Alternativen des Generators als Liste mit Tech-Badge und „Use“.

## 12. Akzeptanzkriterien Phase 3
- **AK-T1 (S14):** Ein Korpus aus Phase-1/2-Selektoren liefert mit aktivem Router dieselben Treffer in derselben Reihenfolge;
  `tree.children` nicht beanspruchter Fenster ist unverändert; Overlay-Update p95 ≤ 50 ms wie bisher.
- **AK-T2 (S14):** Mit einem deterministischen `FakeForeignDriver`, der ein HWND einer echten TestApp beansprucht: Tech-Wechsel in
  Selektoren (`>`/`>>`, `:nth`, Anker, `attr.*`, `[key]`), Stitching in `tree.children`/`tree.ancestors`, Übergabe im Picker (Fake-
  Plattform) und ein eindeutiger, validierter Cross-Tech-Selektor aus dem Generator.
- **AK-C1 (S15):** Auf der lokalen Testseite in Edge liefert der Generator `count == 1` für 100 % der Elemente mit `data-testid` oder
  `id`, auch in offenem/geschlossenem Shadow-DOM, im same-origin-iFrame und im cross-site-OOPIF.
- **AK-C2 (S15):** CDP-Rechtecke weichen höchstens 2 px vom UIA-Rechteck desselben Elements ab, bei Skalierung 1.0 und 1.5 und 125 %
  Browser-Zoom.
- **AK-C3 (S15):** Beendeter Browser → `ElementStale`/`PartialResult`; hängender Renderer → `Timeout` nur für diese Seite; der Daemon
  bleibt benutzbar.
- **AK-M1 (S16):** Das Custom-Control der MSAA-TestApp ist inkl. `ChildId` adressierbar, der Generator eindeutig, IA2-Attribute als
  `attr.*` lesbar, die Rechtecke stimmen mit dem UIA-MSAA-Proxy überein (≤ 2 px).
- **AK-J1 (S17):** In der Swing-TestApp liefert der Picker Java-Knoten; der Generator ist für 100 % der benannten Elemente eindeutig;
  Rechtecke ≤ 2 px bei `uiScale` 1.0 und 1.5.
- **AK-J2 (S17):** Bridge aus, 32-Bit-JVM oder fehlende DLL ergeben eine klare Diagnose; der Daemon bleibt benutzbar.
- **AK-X1 (S18):** Cross-Tech-Selektoren funktionieren aus dem Inspector, über MCP (echte `uix.exe mcp`) und aus Python.
  Abgesichert durch:
  - `InspectorDesktopTests.Multi_tech_inspect_with_badges_and_exists_against_the_MSAA_TestApp`: echte `Uix.Inspector.exe`,
    echter Daemon, MSAA-TestApp;
  - `McpMultiTechDesktopTests`: echte `uix.exe mcp` gegen MSAA und Java;
  - `PythonMultiTechDesktopTests` mit `python/tests/test_multitech.py`: UIA → MSAA und UIA → Java in einer Sitzung;
  - `CdpDesktopTests.Generator_offers_the_cdp_selector_as_alternative_for_a_uia_web_element` für die CDP-Alternative.

## 13. Nicht-funktionale Anforderungen (zusätzlich zu SPEC §8 und SPEC-PHASE2 §11)
- Ohne Fremdinhalt keine messbare Mehrlast: Overlay-Update p95 ≤ 50 ms, Daemon-Start ≤ 1 s, RAM im Leerlauf < 150 MB (Treiber laden
  erst bei Bedarf).
- CDP: `tree.children` ≤ 200 ms bei ≤ 500 Kindern; Hit-Test im Picker p95 ≤ 50 ms. Java: Hit-Test p95 ≤ 50 ms.
  - Befund S18: Das p95 schwankte zwischen 44 und 66 ms. Ursache waren die Hit-Tests, die auf eine neue DOM-Aufnahme warten mussten
    (Cache 300 ms, Aufnahme ~40–80 ms bei 500 Elementen).
  - Lösung: Hit-Tests starten ab halbem Alter des Snapshots die nächste Aufnahme im Hintergrund („refresh ahead“). Das Höchstalter
    von 300 ms bleibt gleich; Selektor-Suchen bleiben unverändert.
  - Danach liegt das p95 bei 20–28 ms (drei Läufe).
- Ein hängender Fremdinhalt (Renderer, EDT, MSAA-Server) blockiert weder UIA noch andere Fremdinhalte.

## 14. Definition of Done Phase 3
Alle Slices S14–S18 umgesetzt, AK-T1…AK-X1 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Desktop- und CLI-Tests grün;
rein visuelle bzw. umgebungsabhängige Prüfungen in `docs/manual-tests.md`; SPEC, SPEC-PHASE3 und ARCHITECTURE entsprechen dem Code.

**Stand 2026-12-03: automatisiert erfüllt.**
- S14–S18 umgesetzt; AK-T1…AK-X1 durch Tests abgesichert.
- Build ohne Warnungen; `SchemaExport --check` grün.
- Web: Lint, Vitest und Build grün.
- .NET: alle Unit-, Contract-, Python-, Desktop- und CLI-Tests grün.

Offen sind:
- der gesammelte manuelle Endtest von Phase 1–3 (`docs/manual-tests.md`);
- danach die Übernahme von `docs/SPEC-PHASE2.md` und dieser Spezifikation in `SPEC.md`.

## 15. Offene Fragen
- ~~Thread-Modell der Access Bridge und Verhalten bei hängendem EDT~~ – geklärt durch die Probe vor S14 (§8).
- ~~Koordinaten in same-process-iFrames~~ – geklärt: Hauptframe-Koordinaten; OOPIF lokal plus Owner-Versatz (§6).
- Echte Isolation einer dauerhaft hängenden JVM bräuchte einen Helper-Prozess (später, zusammen mit 32-Bit-Unterstützung).
- Ob `WindowsAccessBridge-64.dll` 32-Bit-JVMs erreicht, ist lokal nicht prüfbar (kein 32-Bit-JRE); Phase 3 behandelt 32 Bit als nicht
  unterstützt.
