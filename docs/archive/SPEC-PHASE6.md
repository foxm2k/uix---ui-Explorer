# SPEC – Uix Phase 6 (Browser-Extension `web::` und SAP GUI Scripting `sap::`)

> **Archiviert – konsolidiert in [`SPEC.md`](../../SPEC.md)** (v1.0, S31, 2026-12-09). Dieses Dokument bleibt unverändert als historischer Stand erhalten; maßgeblich ist allein `SPEC.md`. Die Abschnittsnummern hier sind die alten – `SPEC.md` Anhang A nennt zu jedem Abschnitt den neuen Ort.

Status: v0.5 · 2026-12-09 · Planung mit dem User abgestimmt (Entscheidungen E1–E12, §17), Probes P-W1…P-W5 ausgewertet
(`docs/ARCHITECTURE.md` §17.1: Frame-Verknüpfung per `postMessage`, Tab-Zuordnung über Render-Widgets, AK-W4 präzisiert), S28 umgesetzt
(ARCHITECTURE §17.2), S29a/S29b umgesetzt (§17.3/§17.4), P-S1 ausgewertet (§17.1), S30a (SAP lesend) und S30b (SAP-Aktionen) umgesetzt (§17.5/§17.6) · verbindlich für Phase 6, ergänzt `SPEC.md` und `docs/SPEC-PHASE2.md` …
`docs/SPEC-PHASE5.md`. Bei Widerspruch gilt für Phase-6-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt
unverändert aus den anderen.

## 1. Umfang
| ID | Feature | Slice |
|----|---------|-------|
| F27 | **Browser-Extension lesend:** Native-Messaging-Host `Uix.NativeHost` (Alias `uix native-host`), Verwaltung `uix ext install/uninstall/status` (nur HKCU, nur ausdrücklich), Manifest-V3-Extension `src/browser-extension` (Service Worker, Content-Scripts in allen Frames, offenes und geschlossenes Shadow-DOM, OOPIF), Treiber `Uix.Driver.Web` (`web::`) am Router: Baum, Properties, `attr.*`, Hit-Test, Selektoren, Generator, `driverStatus`, Koordinaten | S28 |
| F28a | **`web::`-Aktionen:** click/type/sendKeys/invoke/select/focus über die Extension hinter dem `ActionGuard`, `allowedOrigins` Pflicht, Schutz sensibler Felder, Hardware-Weg über die bestehende Pipeline | S29a |
| F28b | **`web::`-Integration:** `page.snapshot`, `page.annotatedScreenshot`, Recorder (`preferTech: "web"`, `data-testid` zuerst), Inspector (Status, Badges, „Inspect with web“, „Test action“), CLI, Python, MCP (Baseline unverändert) | S29b |
| F29 | **SAP GUI Scripting (`Uix.Driver.Sap`, `sap::`):** Clean-Room-Treiber über spät gebundenes `IDispatch` hinter `ISapGuiApi`, ROT-Einstieg, STA-Lane mit Watchdog, Vokabular, Generator, Snapshot, Aktionen hinter dem Guard, Diagnosen | S30 (ggf. S30a Lesen / S30b Aktionen) |

**Out of scope Phase 6:** Firefox und Safari; Veröffentlichung im Chrome Web Store / bei Edge Add-ons; `chrome.debugger`; Navigation,
Reload, Tabs öffnen/schließen; Datei-Dialoge, Downloads, Zwischenablage; ein Daemon-Autostart durch den Native Host; Extensions in
WebView2; SAP Web GUI (das ist Web-Inhalt, also `web::`/`cdp::`); SAPs eigener Recorder, `StartTransaction`/`SendCommand`;
Verbindungsaufbau zu SAP-Systemen; ein 32-Bit-Helper-Prozess.

## 2. Versionierung und Kompatibilität
- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  Es gibt **keine neue Client-Methode** und keinen neuen Fehlercode.
- Für Clients neu sind nur die Tech-Werte `web` und `sap` (offene Strings seit v1) in `drivers`/`driverStatus`, `NodeSummary.tech`,
  `element.fromPoint { tech }`, `picker.start { tech }`, `recorder.start { preferTech }` und `ActionPolicy.techs`.
- Das Protokoll zwischen Daemon und Extension („Bridge“, §4) ist **intern**: eigene Versionsnummer `bridgeVersion` (Start: 1), eigene
  Pipe, DTOs in `Uix.Protocol/Bridge`, exportiert nach `protocol/schema/bridge.schema.json` und
  `src/browser-extension/src/generated/bridge.ts`; nicht in der Protokoll-Tabelle von `SPEC.md` §6, nicht im Python-Client, nicht in MCP.
- **MCP (E8):** `tools/list` und `instructions` bleiben byte-gleich zu `*.phase5.json` (14 Lese-Tools). Die Texte sind treiberneutral;
  die Zeile `Drivers: …` von `uix_tree_roots` nennt `web`/`sap` dynamisch aus `system.hello`.
- Eine bestehende Policy ohne `techs` („alle“) erlaubt ab Phase 6 auch `web` und `sap`; der Daemon schreibt dann beim Start eine
  Warnzeile ins Log. `web`-Aktionen brauchen zusätzlich ein nicht leeres `allowedOrigins` (§8.3), `sap` eine `!`-Freigabe (§11.8).

## 3. Architektur Extension ↔ Native Host ↔ Daemon
```
 Seite (Hauptwelt) ✗ kein Zugriff
   Content-Script (isolierte Welt, pro Frame, bei Bedarf injiziert) ⇄ chrome.runtime-Port (nur extension-intern)
     Service Worker (MV3) ⇄ chrome.runtime.connectNative("uix.bridge")
       Uix.NativeHost (stdin/stdout, 4-Byte-Längenpräfix, vom Browser gestartet)
         ⇄ \\.\pipe\uix.v1.<sessionId>.web   (NDJSON, CurrentUserOnly, nur Bridge-Methoden)
           WebBridgeServer (Uix.Driver.Web, im Daemon gestartet) ⇄ WebDriver ⇄ RoutedElementService
```
- **Rollen:** Der Daemon ist auf der Bridge der **Aufrufer**, die Extension das **Treiber-Backend**: Befehle gehen Daemon → Extension
  (`dom.*`, `tabs.*`, ab S29a `act.*`), Ergebnisse und wenige Meldungen (`ext.hello`, `tabs.changed`) zurück. Die Extension ruft nie
  Client-Methoden des Daemons auf.
- **Getrennte Pipe (E1):** `uix.v1.<sessionId>.web` bzw. bei `--pipe NAME` `NAME.web`, ACL nur für den aktuellen Benutzer. Dort gibt es
  ausschließlich die Bridge-Methoden; die Client-Pipe kennt sie nicht. Ein Contract-Test prüft beide Richtungen.
- **Sitzung:** Ein Native-Host-Prozess = eine Bridge-Verbindung = eine **Web-Sitzung** `(browserPid, browserKind, profileId,
  extensionId, extensionVersion)`. Mehrere Browser und Profile ergeben mehrere Sitzungen. Endet die Verbindung, sind alle Elemente der
  Sitzung veraltet (`ElementStale`).
- **Host-Hello:** Vor dem ersten weitergeleiteten Frame schickt der Host selbst `host.hello { hostVersion, origin, browserPid,
  browserExe, parentWindow }`; diese Angaben ermittelt nur der Host (Elternkette, Aufrufargumente), die Extension kann sie nicht fälschen.
  Danach folgt `ext.hello { bridgeVersion, extensionVersion, profileId, browserName, browserVersion }` von der Extension.
- **Kein Autostart (E3):** Der Host startet nie einen Daemon. Ohne Daemon wartet er sparsam (Discovery alle 2 s: `UIX_PIPE` aus der
  geerbten Umgebung, sonst `daemon.json`) und hält den Port offen; erscheint ein Daemon, verbindet er sich. Ohne Sitzung meldet
  `driverStatus` für `web` `unavailable` mit Hinweis (`uix ext status`).
- **Daemon-Hello und Daemon-Ende (ab S29a/S29b):** Der Daemon meldet sich mit `daemon.hello { bridgeVersion, actions }` bei der
  Extension (`act.*` nur nach `actions: true`). Endet die Daemon-Pipe, schickt der Host selbst `host.daemonClosed {}` an die
  Extension: Sie verwirft das Daemon-Hello (Popup „wartet auf Daemon“, `act.*` wieder gesperrt) und beantwortet Anfragen des
  gegangenen Daemons nicht mehr. `host.*`-Nachrichten kommen nur vom Host; der Host verwirft `host.*` vom Daemon.
- **Knoten (ab S29b):** `BridgeNode` trägt neben Rechteck, Name und Attributen die Zustände `checked`/`selected` (über `:checked`,
  ohne Formularwerte zu lesen). Der eigene Text eines `textarea` und seine Textknoten (= Vorgabewert) werden nie gesendet.

## 4. Native Messaging
### 4.1 Host und Framing
- `Uix.NativeHost.exe` (eigenes schlankes Projekt, nur `Uix.Protocol` + Pipe; kein UIA, kein Treiber) und der Debug-Alias
  `uix native-host` mit identischem Verhalten.
- Aufruf durch den Browser: `<pfad> chrome-extension://<id>/ [--parent-window=<hwnd>]`. Ein Origin, der nicht in der eingebauten bzw.
  installierten Liste steht, beendet den Host sofort (Exit 2, Log-Zeile ohne Inhalt).
- **Framing:** 4 Byte Länge (Little Endian, wie die native Byte-Reihenfolge unter Windows x64/ARM64) + UTF-8-JSON. Grenzen:
  Browser → Host höchstens 64 MiB pro Nachricht (Chromium), Host → Browser höchstens **1 MB** (Chromium). Der Host
  - parst jede Nachricht (System.Text.Json, `MaxDepth` 256) und schreibt sie kompakt als **eine** NDJSON-Zeile weiter (Invariante 9),
  - lehnt Daemon-Nachrichten > 1 MB mit einer Bridge-Fehlerantwort an den Daemon ab, statt sie zu senden,
  - setzt Ergebnisse der Extension, die in Stücken kommen (`chunk { id, seq, last, data }`, Stückgröße ≤ 8 MB), bis höchstens 32 MB
    zusammen; darüber → Fehlerantwort an den Daemon, die Verbindung bleibt.
- stdout gehört allein dem Framing (wie stdout bei `uix mcp`); Logs nach `%LOCALAPPDATA%\Uix\logs\native-host.log` – nur Methodennamen,
  Größen und Fehlercodes, **nie** Nachrichteninhalte (Invariante 19).
- stdin-EOF (Port geschlossen, Service Worker beendet, Browser zu) beendet den Host sofort (Pipe zu, Exit 0).
- Der Host prüft, dass der Pipe-Server ein Uix-Daemon desselben Benutzers ist (`GetNamedPipeServerProcessId`, Image-Name); der Daemon
  prüft umgekehrt, dass der Client der Web-Pipe ein Native Host ist und seine Elternkette zu einem Chromium-Browser führt (die
  gemeldete `browserPid` muss ein Vorfahr mit Chromium-Image sein; nur In-Process-Tests schalten das ab, weil der Host dort nicht unter
  dem Browser läuft).

### 4.2 Installation (`uix ext`)
```
uix ext install   [--browser edge|chrome|chromium|all] [--extension-id ID]…   (Default: edge, chrome)
uix ext uninstall [--browser …]
uix ext status    [--json]
```
- `install` kopiert den Host versioniert nach `%LOCALAPPDATA%\Uix\native-host\<version>\` (der Host läuft so lange wie der Browser und
  würde sonst `artifacts/bin` bzw. `artifacts/mcp` sperren), schreibt das Host-Manifest `uix.bridge.json` daneben (`name`, `description`,
  `path`, `type: "stdio"`, `allowed_origins` = die gepinnte Extension-ID plus ausdrücklich angegebene IDs) und setzt **nur** unter HKCU
  `Software\<Browser>\NativeMessagingHosts\uix.bridge` (Standardwert = Manifestpfad). Nie HKLM, nie andere Namen.
- `uninstall` entfernt nur die eigenen Schlüssel und Kopien (alte Versionen, die kein Prozess mehr nutzt). Beides ist idempotent.
- `status` liest nur: Registry-Einträge und Manifeste pro Browser (gültig, Pfad existiert, Origins), installierte Host-Version, und –
  falls ein Daemon läuft – die verbundenen Sitzungen aus `driverStatus`.
- Kein anderer Weg schreibt diese Registry-Schlüssel (Invariante 25): weder der Daemon noch der Autostart noch die Extension.

### 4.3 Extension-ID und Pinning
- Das Produktions-Manifest trägt einen festen öffentlichen Schlüssel (`key`) → feste ID; `allowed_origins` enthält nur sie (plus IDs,
  die der User bei `install` ausdrücklich angibt, z. B. für einen eigenen Build). Der Host vergleicht das Origin-Argument zusätzlich.
- Der Test-Build (§13) hat einen **anderen** Schlüssel, damit Test- und Produktions-ID nie verwechselt werden.
- Kein `externally_connectable`, kein `onMessageExternal`, keine `web_accessible_resources`: Webseiten und andere Extensions erreichen
  weder Service Worker noch Native Port.

## 5. Extension (Manifest V3)
### 5.1 Manifest und Berechtigungen
- `manifest_version: 3`, `minimum_chrome_version` 120 (P-W1: Playwright-Chromium 149/153, Edge 139), Service Worker als ES-Modul.
- `permissions`: `nativeMessaging`, `scripting`, `tabs`, `webNavigation`, `storage`, `alarms`. **Nicht:** `debugger`, `management`,
  `cookies`, `downloads`, `webRequest`, `history`, `clipboard*`, `<all_urls>` als feste Host-Berechtigung.
- **Host-Berechtigungen (E5):** `optional_host_permissions: ["<all_urls>"]`. Der User gewährt im Popup der Extension „diese Site“ oder
  „alle Sites“ (Widerruf jederzeit). Ohne Freigabe liest die Extension eine Seite nicht; das Ergebnis nennt den Grund als Hinweis
  `PartialResult` („no site access granted to the Uix extension“, §5.3).
- Popup: Verbindungsstatus (Daemon verbunden/nicht), Freigaben, Version. Keine Konfiguration von Uix-Funktionen.

### 5.2 Service Worker und Lebensdauer
- Beim Start (`onStartup`, `onInstalled`, jedem Aufwachen) und bei einem Disconnect: `connectNative` mit Backoff (0,5 s … 30 s);
  `chrome.alarms` (0,5 min, die kleinste Periode) als Sicherheitsnetz. Ein offener Native-Port hält den Service Worker am Leben
  (P-W3: 6 min ohne Aktivität). Ein gestoppter Service Worker startet nur durch ein Ereignis neu; deshalb registriert er Listener für
  `tabs.onCreated/onUpdated/onActivated/onRemoved` und `webNavigation.onCommitted` (Aufwachen nach ~60 ms), sonst weckt ihn der Alarm.
- Der Service Worker hält keinen Zustand, der einen Neustart nicht übersteht, außer `profileId` (zufällig, `storage.local`).
  Element-Tabellen liegen in den Content-Scripts; nach einem Neustart des Service Workers bleiben sie gültig, solange das Dokument lebt.

### 5.3 Content-Scripts
- **Bei Bedarf injiziert** (`scripting.executeScript({ files, allFrames: true })`, isolierte Welt, idempotent über eine Marke), nicht
  statisch in jede Seite; Frames, die später erscheinen, werden beim nächsten Befehl nachinjiziert (`webNavigation.getAllFrames`).
- DOM-Zugriff nur lesend (S28): Baum, Attribute, Texte, Rechtecke (`getBoundingClientRect`, Client-Rects), Viewport-Metriken
  (`devicePixelRatio`, `visualViewport`, Scroll), `elementFromPoint`. Shadow-DOM über `chrome.dom.openOrClosedShadowRoot` (offen und
  geschlossen gleich; User-Agent-Shadow ausgeblendet wie bei CDP). Frames: `runtime.getFrameId` gibt es in Chromium nicht (P-W1); das
  `iframe`-Element wird per Handshake mit dem Frame des Kind-Dokuments verbunden: Der Service Worker schickt dem Eltern-Frame eine Nonce,
  der Kind-Frame `parent.postMessage({ nonce, frameId })`, das Eltern-Content-Script nimmt das `iframe` mit `contentWindow ===
  event.source` (auch OOPIF und `iframe`s im Shadow-DOM). Eine Seite kann die Nachricht sehen, aber weder `event.source` fälschen noch
  mehr als die Geometrie ihrer eigenen Frames verfälschen.
- **Identität:** `(sessionId, tabId, frameId, documentId, nodeIndex)`; `nodeIndex` aus einer `WeakRef`-Tabelle pro Dokument. Ein neues
  Dokument (Navigation, `documentId` aus `webNavigation`) macht alle Elemente des alten veraltet (`ElementStale`), ebenso ein
  verworfener Tab.
- Werte sensibler Felder (`input[type=password]`, `autocomplete` mit `current-password`/`new-password`/`one-time-code`) liest das
  Content-Script **nie** (Invariante 19, Contract-Test über den Quelltext und Laufzeit-Test).
- Tabs ohne Site-Freigabe und nicht skriptbare Seiten (`edge://`, `chrome://`, Store-Seiten, PDF-Viewer, `file://` ohne Freigabe,
  Seiten anderer Extensions): Einstiegswurzel ohne Kinder; Selektoren nennen den Grund im Hinweis **`PartialResult`** (z. B. „no site
  access granted to the Uix extension“, „the page cannot be scripted by extensions“), nicht als `NoForeignContent` – den meldet der
  Core-Matcher nur, wenn es gar keine Einstiegswurzel gibt (Abgleich nach S28, mit dem User bestätigt 2026-12-08).

### 5.4 Build
- `src/browser-extension`: TypeScript `strict`, kein `any`, gebaut mit Vite (Service Worker als ES-Modul, Content-Script als IIFE).
  Dev-Abhängigkeit `@types/chrome` (MIT, freigegeben). Ausgabe `artifacts/browser-extension/prod` und `…/test`.
- `dotnet build` baut die Extension mit (inkrementell, `-p:SkipBrowserExtension=true` überspringt). Bridge-Typen nur aus
  `src/generated/` (generiert, nie von Hand editieren).
- **Test-Build** (`npm run build:test`): eigene ID, Host-Berechtigung für die Origins des `WebTestServer` und statt `connectNative` ein
  WebSocket zu einer Loopback-Test-Bridge (§13). Das Produktions-Bundle enthält **kein** WebSocket und keine feste Host-Berechtigung
  (Contract-Test über das gebaute Bundle).

## 6. Treiber `web::` (`Uix.Driver.Web`)
### 6.1 Name, Vokabular, Bäume (E2)
- Tech `web`, **Vokabular identisch zu `cdp::`** (SPEC-PHASE3 §6): Rolle = Tag-Name klein, `shadow-root`, Einstiegswurzel `#document`
  (Rolle `document`, Identität = Tab), Frame-Dokumente `document`; Keys `name`, `text`, `axrole`, `frame`, Namensraum `attr`;
  `NodeSummary`: `aid` = `attr.id`, `class` = `attr.class`, `fw` = `dom`. Gleiche Bäume (`control`/`content` ohne `head`, `script`,
  `style`, `template`; `raw` mit Text- und Kommentarknoten). Ein Selektor unterscheidet sich von seiner CDP-Fassung nur im Präfix.
- **`name`:** Die Extension hat keine Accessibility-API. `name` ist eine dokumentierte Näherung von accname-1.2 (in dieser Reihenfolge:
  `aria-labelledby`, `aria-label`, eingebettete Steuerelemente nicht, `label[for]`/umschließendes `label`, `alt`, `title` bei Bildern,
  Textinhalt für Rollen mit Namen aus dem Inhalt, `placeholder`, `title`); `axrole` = implizite ARIA-Rolle nach html-aam (Teilmenge) bzw.
  `role`. Paritätstest gegen die echten CDP-AX-Werte auf der Web-TestApp (AK-W3).
- Generator-Profil wie CDP: `attr.data-testid`, `attr.data-test`, `attr.data-qa`, `attr.id`, `name`, `attr.name`, `attr.aria-label`,
  `text`, `attr.href`; flüchtige Werte meiden.

### 6.2 Claims, Vorrang und Koexistenz mit CDP
- `web` beansprucht das äußerste Fenster eines Browser-Prozesses über einem Render-Widget (wie CDP, SPEC-PHASE3 §3.2), wenn eine
  Web-Sitzung dieses Prozesses besteht: `supplement` mit Stitching, Picker ohne `tech` zeigt weiter UIA.
- **Stitching-Reihenfolge `java → cdp → web` (E2):** Beanspruchen `cdp` und `web` dasselbe Fenster, stitcht nur `cdp`; `web` steht in
  `alternateTechs` und bleibt über `web::`, `element.fromPoint { tech: "web" }`, „Inspect with web“ und `picker.start { tech }` erreichbar.
- Invariante 12 gilt unverändert: Selektoren ohne Präfix sind reines UIA. Erlaubter Wechsel: `uia → web` (`CanAttachTo("uia")`).
- Generator-Alternative (SPEC-PHASE3 §5.2, S18) wird verallgemeinert: Für UIA-Elemente in Chromium-Inhalt bietet `selector.generate`
  die Variante des stitchenden Web-Treibers (`cdp` oder sonst `web`) an erster Stelle der Alternativen an.

### 6.3 Thread-Modell und Fehler
- Async I/O ohne eigenen Thread (wie CDP): ein Kanal pro Sitzung, Frist 2 s pro Bridge-Kommando (Hit-Test 250 ms). Läuft ein Kommando
  ab, gilt nur die betroffene **Seite** als hängend (weitere Kommandos an sie → sofort `Timeout`, bis sie wieder antwortet); andere
  Seiten, Sitzungen und Treiber sind nicht betroffen. In Suchen → übersprungen, `PartialResult`.
- DOM-Aufnahmen pro Dokument mit Höchstalter 300 ms und Refresh-ahead für Hit-Tests (wie CDP, SPEC-PHASE3 §13).

## 7. Koordinaten (E4)
- Die Extension meldet Rechtecke in **CSS-Pixeln relativ zum Viewport ihres Frames** plus Metriken (`devicePixelRatio`,
  `visualViewport.offsetLeft/Top/scale`, `innerWidth/Height`). Den **Viewport-Ursprung** liefert nie die Extension (`screenX`/
  `outerHeight` kennen Sidebars, vertikale Tabs und Split Screen nicht), sondern der Daemon: Client-Bereich des Render-Widgets bzw.
  UIA-Dokument (`aid=RootWebArea`), wiederverwendet aus S15.
- `physisch = Viewport-Ursprung + (CSS-Rechteck + Frame-Versatz − visualViewport-Offset) · visualViewport.scale · devicePixelRatio`,
  nach außen gerundet; `devicePixelRatio` (DPI × Zoom) pro Aufnahme frisch. Frame-Versatz: Content-Box des besitzenden `iframe` im
  Eltern-Frame, rekursiv (auch OOPIF, Verknüpfung per Handshake, §5.3).
- **Tab ↔ Viewport (P-W4):** wie bei CDP über die Render-Widgets des Browser-Prozesses (`PageWindowMapper`, S15): Die Skalierung eines
  Chromium-Fensters ist physische Breite des Fensters / `chrome.windows`-Breite (DIP), der Viewport eines aktiven Tabs
  `Tab.width/height · Skalierung`; Gleichstände über die Fenster-Bounds. Kein UIA-Aufruf im Web-Treiber (UIA-Dokument `Name` = Titel,
  `Value` = URL bleibt eine dokumentierte Alternative). Nicht sichtbare Tabs docken am Fenster an, sind `isOffscreen` ohne Rechteck.
- CSS-Transforms an iFrames und Pinch-Zoom: best effort (wie CDP).

## 8. Sicherheitsmodell
### 8.1 Bedrohungen (zusätzlich zu SPEC-PHASE4 §3.1)
1. **Webseiten** versuchen, die Extension zu steuern (Nachrichten, DOM-Köder) → isolierte Welt, keine externen Kanäle, Befehle nur
   vom Native Port, keine Ausführung von Strings.
2. **Fremde Extensions oder Programme** geben sich als Uix aus → Pinning der ID, Origin-Prüfung im Host, Pipe nur für den Benutzer,
   gegenseitige Prozessprüfung Host ↔ Daemon.
3. **Datenschutz im echten Profil** → Lesen nur mit Host-Freigabe des Users, keine sensiblen Werte, keine Inhalte in Logs.
4. **Agenten handeln im eingeloggten Browser** → `web`-Aktionen nur mit nicht leerem `allowedOrigins` (§8.3).

### 8.2 Extension (Invariante 24)
- Die Extension führt **nie** freies JavaScript aus (kein `eval`, `new Function`, kein `scripting.executeScript` mit `func` außer aus
  dem festen Katalog, keine Strings vom Daemon als Code), nutzt **nie** `chrome.debugger`, `tabs.update/reload/remove/create`,
  `windows.create/remove`, `history`, `downloads`. Befehle nimmt sie nur über den Native Port an; ihre Befehlsliste ist fest
  (`dom.*`, `tabs.*`, ab S29a `act.*`), alles andere → Bridge-Fehler `unknownMethod`. Contract-Test über Quelltext und Bundle.
- **Lesemodus:** Ein Daemon ohne `--allow-actions` schickt nie `act.*` (Contract-Test gegen eine Fake-Extension); zusätzlich lehnt die
  Extension `act.*` ab, wenn das Daemon-Hello der Sitzung `actions: false` meldet (Verteidigung in der Tiefe).

### 8.3 Aktionen über `web` (S29a, E4)
- Zusätzlich zu SPEC-PHASE4 §3.4: Für Tech `web` verlangt ein freigeschalteter Daemon ein **nicht leeres `allowedOrigins`** (sonst
  `ActionDenied originNotAllowed` mit Hinweis; die Policy darf es leer lassen, wenn `web` nicht in `techs` steht). Geprüft werden die
  Top-Level- und die Frame-URL aus Sicht des Browsers (`webNavigation.getFrame`), nie `location` aus der Seite; Vergleich wie
  `OriginPrefix` (S21a).
- Zielprozess für den Guard: der Browser-Prozess des Fensters (wie CDP).

## 9. `web::`-Aktionen (S29a)
| Aktion | semantisch (Content-Script, isolierte Welt) | Hardware |
|---|---|---|
| click / invoke | Pointer- und Maus-Sequenz (`pointerdown`, `mousedown`, Fokus, `pointerup`, `mouseup`, `click`; `composed: true`) an der Elementmitte bzw. `offset` | `SendInput` (SPEC-PHASE4 §5.9) |
| type | Fokus → Auswahl → `insertText`-Editierbefehl, Fallback nativer Value-Setter + `input`/`change` (P-W5) | Fokus-Klick + Tippen |
| sendKeys | – (synthetische Tasten tippen nicht und lösen keine Default-Aktionen aus) → `auto` = Hardware, `semantic` = `noSemanticEquivalent` | ✔ |
| select | Katalogfunktion `selectOption` (wie CDP: `selected`, `input`/`change`) | – (natives Dropdown nie per Hardware) |
| focus | `focus({ preventScroll: true })` | – |
- Synthetische Events sind `isTrusted: false` und erzeugen keine User-Aktivierung (Popups, Datei-Dialog, Zwischenablage, Vollbild
  scheitern): jedes semantische Ergebnis trägt die Warnung `SyntheticEvents`; `mode: hardware` ist der Weg für echte Events.
- Prüfungen wie CDP (`visible`, `enabled`, `editable`, `receivesEvents` über `elementsFromPoint` mit Shadow- und Frame-Abstieg,
  `sensitive`); Frist 1 s pro Kommando → `dispatched` + `TargetBusy`; kein Retry (Invariante 17).

## 10. Integration (S29b)
- `page.snapshot`/`page.annotatedScreenshot`: `web` wie `cdp` im gestitchten Teilbaum (bzw. ab einer `web`-Wurzel); interaktive Rollen
  wie CDP; Werte sensibler Felder nie.
- Recorder: Ziel über den Router; für Web-Inhalt wird die eindeutige Variante des stitchenden Web-Treibers bevorzugt (`data-testid`
  zuerst), `preferTech: "web"` möglich; Feldwerte nur nicht sensibler Felder.
- Inspector: Treiberstatus (`web – ready (Edge 139, Profil …)`), Badge `web`, „Inspect with web“, „Pick driver“, „Test action“
  (tech-neutral). CLI: `uix status` mit Sitzungen, `uix at … --tech web`, `uix ext …`. Python: keine API-Änderung (offene Strings).
  MCP: Baseline unverändert (§2).

## 11. SAP-Treiber `sap::` (S30)
### 11.1 COM-Anbindung (Clean-Room, E9)
- Grundlage ist ausschließlich die **öffentliche** Dokumentation der SAP-GUI-Scripting-API als Schnittstellenreferenz (Objekt-, Methoden-
  und Property-Namen); keine SAP-Binaries, Typelibs oder fremden Hosts im Build oder in Tests.
- Einstieg: Running Object Table (Eintrag mit Anzeigename `SAPGUI`, per Enumeration) → `GetScriptingEngine` → `GuiApplication` →
  `Connections` → `Sessions` → `GuiMainWindow`/`GuiModalWindow` → `Children`-Baum. Ob der ROT-Eintrag so gefunden wird, klärt erst eine
  SAP-Workstation (manueller Prüfplan); als dokumentierter Rückfall dient ein **installiertes** `SapROTWr.SapROTWrapper`.
- **Testprofil** (nur Tests, S30a): Umgebungsvariable `UIX_SAP_TEST_ROT` = ROT-Name der Test-COM-App; dann gelten deren Fensterklasse
  `UixSapTestSession` und Prozess `Uix.TestApp.Sap.exe` als SAP, die Registry-Diagnose entfällt, der Daemon loggt eine Warnung.
  Explizit-Regel und Allowlists bleiben unverändert.
- **Spät gebundenes `IDispatch`** über rohe Vtbl-Aufrufe (`GetIDsOfNames`/`Invoke`, `ComVariant`, DISPID-Cache pro `Type`) hinter
  `ISapGuiApi`; keine fremde SDK-Abhängigkeit.
- **Member-Allowlist (Invariante 26):** Lesend nur Properties und Such-Methoden aus einer festen Liste (`Id`, `Type`, `TypeAsNumber`,
  `Name`, `Text`, `Tooltip`, `DefaultTooltip`, `Changeable`, `ScreenLeft`, `ScreenTop`, `Width`, `Height`, `Children`, `Count`,
  `ElementAt`, `Handle`, `Info`, `Busy`, `DisabledByServer`, `SubType`, `RowCount`, `ColumnCount`, `GetCellValue`, `ColumnOrder`,
  `VisibleRowCount`, `FirstVisibleRow`, `FindById`, …). Aktionen (S30b) nur aus einem eigenen Katalog. **Immer verboten:**
  `StartTransaction`, `EndTransaction`, `SendCommand`, `CreateSession`, `CloseSession`, `CloseConnection`, `OpenConnection*`,
  `LockSessionUI`, `UnlockSessionUI`, `TestToolMode`, alles zum Aufzeichnen (`Record*`), `Utils`. Contract-Test über alle Member-Namen
  im Code.

### 11.2 Nur explizit
- Das erste Anbinden kann in SAP GUI einen Hinweis-Dialog auslösen („ein Skript greift zu“). Deshalb läuft COM **nur** für
  `sap::`-Segmente, `element.fromPoint { tech: "sap" }`, `picker.start { tech: "sap" }` und „Inspect with sap“ (wie OCR, Invariante 22).
- Claims nur über Fensterklasse und Prozess (`saplogon.exe`, `saplgpad.exe`), **ohne COM**: `supplement` **ohne Stitching**, `sap` in
  `alternateTechs`. Zähler-Test: ohne explizite Nutzung kein einziger COM-Aufruf.

### 11.3 Threading
- `WorkerPool<SapContext>` mit einer STA-Lane pro SAP-Prozess und Message-Pump (wie MSAA); vor jedem Aufruf `WM_NULL`-Probe des
  Fensters und `session.Busy` (busy → sofort `Timeout` bzw. in Suchen übersprungen, `PartialResult`: „SAP session busy (server round
  trip)“). Watchdog 5 s (Suchen 15 s, Hit-Test 1 s); ein hängender SAP-Prozess blockiert keinen anderen Treiber.
- COM-Referenzen gehören der Lane und werden nur dort freigegeben (Invariante 15).

### 11.4 Vokabular und Identität
- Rolle = `Type` ohne `Gui`, klein mit Bindestrich: `main-window`, `modal-window`, `user-area`, `text-field`, `ctext-field`,
  `password-field`, `button`, `label`, `check-box`, `radio-button`, `combo-box`, `tab-strip`, `tab`, `table-control`, `grid-view`
  (Shell mit `SubType` `GridView`), `tree`, `toolbar`, `menubar`, `menu`, `statusbar`, `okcode-field`, `titlebar`, Container
  (`simple-container`, `scroll-container`, `custom-control`, `container-shell`, …); unbekannte `type-<TypeAsNumber>`.
- Keys: `id` (relativ zur Sitzung, z. B. `wnd[0]/usr/txtRSYST-BNAME`), `name`, `text`, `tooltip`, `type` (roh, `GuiTextField`),
  `subtype`, `iconname`, `process`. `NodeSummary`: `aid` = `name`, `fw` = `sap`.
- Einstiegswurzel: das Fenster-Objekt (`wnd[n]`), dessen `Handle` das andockende HWND ist (transparent in Selektoren:
  `window >> sap::text-field[name="…"]`, `window > sap::user-area`; `sap::main-window` selbst trifft nicht).
- Identität: Sitzungspfad + `id` + `(Info.Program, Info.ScreenNumber)`; ein anderer Bildschirm → `ElementStale`.
- Koordinaten: `ScreenLeft/Top/Width/Height`, kalibriert pro Fenster gegen `GetWindowRect` (wie Java/MSAA).
- Generator: `name` (DDIC-Feldnamen) + Rolle → `id` → `text` → `tooltip` → `:nth`/Anker.

### 11.5 Tabellen und Grids
- `table-control` und `grid-view` haben virtuelle Kinder `row` (Key `row`) und `cell` (Keys `row`, `column` = technischer
  Spaltenname, `text` = Zellwert). Gelesen werden nur geladene bzw. sichtbare Zeilen; Scrollen wäre eine Zustandsänderung und ist im
  Lesemodus tabu. Nicht geladene Zeilen sind `offscreen` mit Diagnose.

### 11.6 Sensible Felder
- `password-field` (`GuiPasswordField`) ist sensibel: `Text` wird nie gelesen (Snapshot, Properties, Recorder, Verifikation).

### 11.7 Diagnosen (`driverStatus`, ohne COM)
| Lage | Erkennung | `driverStatus` |
|---|---|---|
| SAP GUI nicht installiert | keine ProgID/App Paths | `unavailable` „SAP GUI for Windows is not installed“ |
| installiert, nicht gestartet | kein `saplogon`/`saplgpad`-Prozess | `unavailable` „SAP Logon is not running“ |
| Client-Scripting aus | `HKCU\Software\SAP\SAPGUI Front\SAP Frontend Server\Security` `UserScripting = 0` | `unavailable` mit Hinweis auf die SAP-GUI-Optionen |
| Warnungen an | `WarnOnAttach`/`WarnOnConnection` | `ready` + Hinweis „SAP GUI asks the user on first access“ |
| Server-Scripting aus | erst beim Anbinden: `GuiConnection.DisabledByServer` | pro Verbindung übersprungen: `PartialResult` mit Hinweis auf `sapgui/user_scripting` (vorhandener, nicht lesbarer Inhalt wie bei `web` §5.3; `NoForeignContent` nur ohne jeden SAP-Inhalt) |
| Sitzung busy | `session.Busy` | `Timeout`/`PartialResult` |

### 11.8 Aktionen (S30b)
- `sap` steht in `ActionPolicy.techs` (Default „alle Treiber“ enthält es). `saplogon.exe`, `saplgpad.exe` und `sapgui.exe` (per
  Verknüpfung/Kommandozeile gestartete Sitzungen) sind **`guarded`** (nur mit `!` in der Allowlist, SPEC-PHASE4 §3.5). `type`/`sendKeys` in ein `okcode-field` (eine Kommandozeile für Transaktionen) zusätzlich
  nur mit dem Policy-Flag `actions.sap.allowOkCode: true`, sonst `ActionDenied okCodeNotAllowed` (Guard-Schritt 7, auch im `dryRun`).
  Treiberneutral meldet der Zustand das als `ActionTargetState.IsCommandField`; `focus` auf das Feld bleibt erlaubt. Damit auch von
  anderen Elementen nichts ins Feld gelangt, erlaubt der Guard für `sap` ohne das Flag nur **eine** Taste pro `sendKeys` (eine Folge
  könnte per Ctrl+/ ins OK-Code-Feld springen) und keinen Text mit Tab/Zeilenumbruch (sonst ebenfalls `okCodeNotAllowed`). Hinweis:
  Enter (`SendVKey(0)`) führt aus, was bereits im OK-Code-Feld steht – das kann ohne Flag nur der User selbst eingetragen haben.
- Nur semantisch über die Aktions-Allowlist (`SapMembers.Action`), jeweils unter einer `SapActionGrant` für genau diese Aktion, auf der
  STA-Lane des SAP-Prozesses (`WorkerPool.InvokeActionAsync`); vor dem einen verändernden Aufruf wird nur gelesen (`WM_NULL`, `Busy`,
  Bildschirm, Element). Methoden:

  | Aktion | Ziel | Aufruf (`method` im Ergebnis) |
  |---|---|---|
  | click/invoke | Button | `Press()` (`sap.press`) |
  | click/invoke/select | Tab, Radiobutton, Menüeintrag | `Select()` (`sap.select`) |
  | click/invoke (umschalten), select (setzen) | Checkbox (auch in einer Table-Control-Zelle) | `Selected` (`sap.setSelected`) |
  | click/focus | Textfeld, Combobox, Table-Control-Zelle | `SetFocus()` (`sap.setFocus`) |
  | type | änderbares Feld bzw. Table-Control-Zelle | `Text` (`sap.setText`; Anhängen liest den alten Text, nie bei Passwort) |
  | select `itemText`/`itemNth` | Combobox | `Key` über `Entries` (`sap.setKey`; `itemText` zuerst als Text, sonst als Schlüssel) |
  | click/focus/select | Grid-Zelle | `SetCurrentCell(row, column)` (`sap.setCurrentCell`) |
  | select (`additive`) | Grid-Zeile | `SelectedRows` (`sap.selectRows`) |
  | sendKeys | jedes SAP-Element | `SendVKey(n)` auf dessen Fenster `wnd[n]` (`sap.sendVKey`), nur eine benannte Taste: Enter = 0, F1–F12 = 1–12, Shift+F = 13–24, Ctrl+F = 25–36, Ctrl+Shift+F = 37–48; SAPs Fokus bleibt (für F4 o. Ä. erst `focus`) |

  Table-Control-Zellen sind echte Komponenten (`GetCell` einer geladenen Zeile); Zeilen eines Table-Controls haben keine semantische
  Auswahl. Grid-Zeilen/-Zellen haben im Scripting-API kein eigenes Rechteck: Geladene gelten über das Rechteck des Grids als sichtbar,
  Hardware-Eingaben auf sie gibt es nicht (der Punkt träfe eine andere Zelle). Schreibgeschützte Felder nehmen den Fokus (click/focus),
  `type` verlangt ein änderbares Feld. Nichts wird gescrollt (`scrollIntoView` immer nein); nicht geladene Zeilen sind `offscreen` und haben keine Zellen. Andere Tasten, Doppel-/Rechts-
  klicks und Offsets gibt es nur per Hardware, wenn die Policy sie erlaubt (sonst `modeNotAllowed` bzw. `noSemanticEquivalent`).
- Verifikation durch erneutes Lesen (`Text`, `Selected`, `Key`); scheitert das Lesen (die Aktion hat den Bildschirm gewechselt), bleibt
  das Ergebnis ohne `verified`. Ein Fehler des verändernden Aufrufs selbst ergibt `ActionFailed driverError` mit `partial: true` (nie
  `ElementStale`/„nicht ausgeführt“); Abbruch und Grant werden vor dem Dispatch geprüft. Ein Aufruf, der nicht binnen 1 s zurückkehrt (Server-Roundtrip,
  `session.Busy`), ergibt `dispatched` + `TargetBusy` ohne Retry (Invariante 17); bis zum Ende des Roundtrips ruft Uix auf der
  busy Sitzung nichts auf (Lesen scheitert mit `Timeout`, Aktionen warten bzw. enden ohne Aufruf).
- Passwortfelder: `type` nur mit `sensitiveInput: allow`, Text immer redigiert, nie zurückgelesen (kein `verified`); ist ein Feld nach
  den Prüfungen sensibel geworden, wird nichts getippt (`ElementStale`). `ReadValueAsync` liefert für sie `Secret`.
- Der Recorder zeichnet SAP nicht über `sap::` auf (nur explizit, Invariante 26): Er nutzt wie bisher UIA-Treffer ohne COM.

## 12. Protokoll-Delta
| Änderung | Slice |
|---|---|
| Tech `web` in `drivers`/`driverStatus` und `tech`-Parametern; `driverStatus.detail` nennt die Sitzungen | S28 |
| Bridge-DTOs `Uix.Protocol/Bridge` → `bridge.schema.json`, `bridge.ts` (intern, `bridgeVersion` 1) | S28 |
| Tech `web` in `ActionPolicy.techs` (erst zusammen mit der `allowedOrigins`-Pflicht und `act.*`; in S28 → `techNotAllowed`, Abgleich mit dem User 2026-12-08) | S29a |
| `allowedOrigins` gilt auch für `web` und ist dort Pflicht; Warnung `SyntheticEvents`; Bridge `dom.state` (lesend) und `act.*` | S29a |
| Tech `sap` (S30a); `sap` in `ActionPolicy.techs`, Policy `actions.sap.allowOkCode`, `ActionDenied okCodeNotAllowed`, `guarded` `saplogon.exe`/`saplgpad.exe`, Aktions-`method`s `sap.*` (S30b) | S30a/S30b |
| Konfiguration `drivers.web { enabled }`, `drivers.sap { enabled }` in `config.json` | S28/S30 |

Jede Änderung folgt Invariante 11; die Bridge-DTOs folgen denselben DTO-Regeln (Invariante 10) und `SchemaExport --check`.

## 13. Teststrategie
- **Host:** Tests starten `Uix.NativeHost.exe` selbst mit Pipes und spielen den Browser (Framing, Fuzzing, > 1 MB, Stücke, falscher
  Origin, EOF, stdout nur Frames). **Keine Registry.**
- **`uix ext`:** Code gegen ein übergebenes Registry-Wurzelhandle; Tests nutzen einen privaten Hive per `RegLoadAppKey` (Temp-Datei,
  ohne Admin, global unsichtbar). Echte HKCU-Schreibvorgänge nur im Opt-in-Test (`UIX_TEST_REGISTRY=1`, nach Ankündigung, eindeutiger
  Name `uix.test.<guid>`, nur `HKCU\Software\Chromium`, Löschen im `finally` und Aufräumen verwaister Einträge beim Start).
  Ausgeführt am 2026-12-08 (nach S29b): grün, `HKCU\Software\Chromium` danach unverändert (kein `uix.test.*`, kein leerer
  `NativeMessagingHosts`-Schlüssel).
- **Extension:** Vitest mit Fake-`chrome.*`; DOM-Logik gegen einen echten Browser in Desktop-Tests.
- **E2E:** Test-Build der Extension in **Playwright-Chromium** (Temp-Profil, `--load-extension`; ohne Chromium `Assert.Skip`) mit
  der Loopback-Test-Bridge, die den echten Host startet; Web-TestApp über `WebTestServer`. Vergleichswerte aus CDP (Debug-Port desselben
  Test-Browsers) und UIA.
- **SAP:** `FakeSapGuiApi` (Logik) und eine prozessübergreifende SAP-ähnliche Test-COM-App (eigene Fensterklasse, eigener ROT-Name,
  selbst implementiertes `IDispatch`, keine Registry); manueller Prüfplan für eine SAP-Workstation in `docs/manual-tests.md`.
- Tests verbinden sich nie mit dem Browser des Users und schreiben nie in seine Profile.

## 14. Akzeptanzkriterien
- **AK-W1 (S28):** Auf der Web-TestApp liefert der Generator über `web::` `count == 1` für 100 % der Elemente mit `data-testid` oder
  `id`, auch in offenem/geschlossenem Shadow-DOM, im same-origin-iFrame und im cross-site-OOPIF.
- **AK-W2 (S28):** `web`-Rechtecke weichen ≤ 2 px von UIA bzw. CDP ab, bei Skalierung 1.0 und 1.5 und 125 % Zoom.
- **AK-W3 (S28):** Selektoren aus dem CDP-Korpus liefern mit `web::` statt `cdp::` dieselben Treffer; `name` stimmt bei ≥ 95 % der
  benannten Elemente der Web-TestApp mit dem CDP-AX-Namen überein (Abweichungen dokumentiert).
- **AK-W4 (S28):** Service Worker gestoppt → Reconnect ≤ 5 s nach dem nächsten Tab-/Navigations-Ereignis (ohne Ereignis ≤ 35 s über den
  Alarm, P-W3); Browser beendet → `ElementStale`/`driverStatus unavailable`;
  Navigation → `ElementStale`; Daemon-Neustart → der Host verbindet sich neu; ein hängender Renderer → `Timeout` nur für diese Seite.
- **AK-W5 (S28):** Host-Fuzzing und Framing-Grenzen; falscher Origin → Exit; stdout nur Frames; `uix ext install/uninstall/status`
  idempotent im App-Hive; das Produktions-Bundle enthält keine verbotenen APIs, kein WebSocket, keine feste Host-Berechtigung.
- **AK-W6 (S29a):** click/type/select/focus/invoke über `web::` inklusive Shadow-DOM und OOPIF; `sendKeys` per Hardware
  (`Category=Input`); `allowedOrigins` Pflicht; sensible Felder geschützt; ein read-only-Daemon schickt kein `act.*`.
- **AK-W7 (S29b):** Snapshot und Set-of-Mark über `web`; Recorder bevorzugt `web`-Selektoren mit `data-testid`; Inspector-Badges,
  „Inspect with web“, „Test action“; MCP `tools/list`/`instructions` byte-gleich zu Phase 5.
- **AK-S1 (S30a):** Gegen `FakeSapGuiApi`: Vokabular, Identität, Stale bei Bildschirmwechsel, Generator eindeutig für 100 % der
  benannten Komponenten, Grids, Passwort nie gelesen (Volltextsuche).
- **AK-S2 (S30a):** Gegen die Test-COM-App: ROT-Einstieg, STA-Lane, Hänger → `Timeout` nur für SAP, Busy, modales Fenster; keine
  Registry-Änderung.
- **AK-S3 (S30a):** Diagnosen §11.7; ohne `sap::`/`tech: "sap"` kein COM-Aufruf; Member-Allowlist (Contract-Test).
- **AK-S4 (S30b):** Aktionen gegen die Test-COM-App hinter dem Guard (`guarded`, OK-Code-Flag, Redaction, `dispatched`).
- **AK-S5:** manueller Prüfplan auf einer SAP-Workstation (`docs/manual-tests.md`).
- **AK-T5:** alle Tests aus Phase 1–5 unverändert grün, NFRs unverändert.

## 15. Nicht-funktionale Anforderungen
- Ohne Extension bzw. SAP keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB, Overlay-Update p95 ≤ 50 ms.
- `web`: Hit-Test p95 ≤ 50 ms, `tree.children` ≤ 200 ms bei ≤ 500 Kindern; Native Host im Leerlauf ≤ 30 MB, ohne CPU-Last.
- SAP: Hit-Test p95 ≤ 100 ms gegen die Test-COM-App.

## 16. Definition of Done Phase 6
Alle Slices S28–S30 umgesetzt, AK-W1 … AK-T5 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-, Extension-, Desktop- und
CLI-Tests grün; Opt-in-Tests (`UIX_TEST_INPUT`, `UIX_TEST_REGISTRY`) einmal nach Ankündigung; manuelle Prüfungen (SAP-Workstation,
Split Screen/Sidebar, echtes Profil) in `docs/manual-tests.md`; SPEC-PHASE6, ARCHITECTURE und CLAUDE.md entsprechen dem Code.

## 17. Entscheidungen (mit dem User abgestimmt, 2026-12-05)
- **E1** Getrennte Web-Bridge-Pipe, Daemon = Aufrufer, Extension = Treiber-Backend.
- **E2** Tech `web::` mit dem Vokabular von `cdp::`; Stitching `java → cdp → web`, der andere Treiber über `alternateTechs`.
- **E3** `Uix.NativeHost` als eigenes Projekt (Alias `uix native-host`), versionierte Kopie durch `uix ext install`, kein Autostart.
- **E4** Viewport-Ursprung vom Daemon (Render-Widget/UIA-Dokument), nie aus der Extension; `web`-Aktionen nur mit nicht leerem
  `allowedOrigins`, geprüft gegen browserseitige URLs.
- **E5** `optional_host_permissions` mit Freigabe durch den User; `@types/chrome` als Dev-Abhängigkeit.
- **E6** Semantische `web`-Aktionen im Content-Script, `sendKeys` nur per Hardware, Warnung `SyntheticEvents`.
- **E7** Registry nur über `uix ext install`, Tests im App-Hive; HKCU nur opt-in (`UIX_TEST_REGISTRY`) bzw. einmalig in P-W2.
- **E8** MCP-Baseline unverändert (`*.phase5.json`).
- **E9** SAP clean-room über die öffentliche Scripting-Doku, `IDispatch` hinter `ISapGuiApi`, nur explizit, ohne Stitching.
- **E10** `saplogon.exe`/`saplgpad.exe` `guarded`, OK-Code nur mit Policy-Flag.
- **E11** Playwright-Chromium als Test-Browser (`Assert.Skip` ohne ihn), Test-Build der Extension mit Loopback-Bridge.
- **E12** Slices S28 → S29a → S29b → S30 (ggf. S30a/S30b); Probes P-W1…P-W5 vor S28, P-S1 vor S30.

## 18. Offene Fragen
- P-W1…P-W5 sind beantwortet (`docs/ARCHITECTURE.md` §17.1).
- Wie meldet sich SAP GUI in der ROT, und meldet `ScreenLeft/Top` physisch oder logisch (nur auf einer SAP-Workstation klärbar)?
