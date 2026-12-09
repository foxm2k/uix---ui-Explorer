# SPEC – Uix 1.0
Status: v1.0 · 2026-12-09 · **maßgebliche Spezifikation** von Uix (Release `1.0.0-rc.1`). Konsolidiert im Abschluss-Slice S31 aus
`SPEC.md` v0.8 (Phase 1 und 1.5) und den Teil-Spezifikationen der Phasen 2–6, die unverändert unter `docs/archive/` liegen
(`SPEC-PHASE2.md` … `SPEC-PHASE6.md`). Die Inhalte sind wörtlich übernommen und nur neu gegliedert; Abschnittsverweise wurden auf die
neue Nummerierung umgeschrieben. **Anhang A** ordnet jedem alten Abschnitt seinen neuen zu – auch für Verweise in Code-Kommentaren
(z. B. `SPEC-PHASE4 §5.4`), die sich weiter auf die archivierten Dateien mit ihrer alten Nummerierung beziehen. Die meistzitierten
Nummern von `SPEC.md` v0.8 sind gleich geblieben: §3 (Umfang Phase 1), §5.1–§5.6 (Selektor-Sprache), §6.1–§6.4 (Protokoll),
§7.1–§7.3 (MCP).

**Lesehinweise**
- Slice-Kennungen und „ab Sx“ nennen, wann eine Funktion entstanden ist; sie schränken nichts ein. Phase 1 = S1–S8, Phase 1.5 = S9,
  Phase 2 = S10–S13, Phase 3 = S14–S18, Phase 4 = S19–S23, Phase 5 = S24–S27, Phase 6 = S28–S30, Abschluss = S31.
- Abschnitte, die den Stand einer Phase beschreiben („Out of scope Phase 2“, „Stand 2026-12-03“, „Umsetzung (S13)“), sind Historie;
  spätere Abschnitte ergänzen sie. Bei Widerspruch gilt die Regel der Teil-Spezifikationen weiter: Der Text der späteren Phase gilt.
- „Invariante N“ meint die Architektur-Invarianten in `CLAUDE.md`; wie etwas gebaut ist, beschreibt `docs/ARCHITECTURE.md`, manuelle
  Prüfungen stehen in `docs/manual-tests.md`.
- Koordinaten sind immer physische Bildschirmpixel (Invariante 7). Elemente heißen nach außen nur `elementId` (`e:<n>`).

**Inhalt**
1. Vision, Abgrenzung und Zielgruppen · 2. Versionierung und Kompatibilität · 3. Funktionsumfang · 4. Treiber-Modell und Router ·
5. Selektor-Sprache und Generator · 6. Protokoll v1 · 7. Clients und Oberflächen (MCP, CLI, Python, C#, Inspector) · 8. Treiber
(`uia`, `cdp`, `msaa`, `java`, `ocr`, `web`, `sap`) · 9. Element-Screenshots · 10. Aktionen und Auto-Waiting · 11. Sicherheitsmodell ·
12. Tree-Events · 13. KI-Vision (Snapshot, Set-of-Mark) · 14. Aktions-Recorder und Code-Export · 15. Nicht-funktionale Anforderungen ·
16. Abnahmekriterien · 17. Teststrategie · 18. Definition of Done · 19. Entscheidungen · 20. Roadmap und offene Fragen ·
Anhang A: Herkunft der Abschnitte · Anhang B: Status-Zeilen der Teil-Spezifikationen

## 1. Vision, Abgrenzung und Zielgruppen

### 1.1 Vision & Abgrenzung

Uix ist ein moderner UI-Explorer und Selector-Daemon. Er macht UI-Elemente beliebiger Desktop-Technologien
inspizierbar und über robuste, textuelle Selektoren adressierbar – für Menschen (Inspector-GUI),
Skripte (JSON-RPC) und KI-Agenten (MCP).

**Dauerhaft out of scope:** Test-Runner, RPA-Orchestrator, Workflow-Designer, Recorder als Ablaufformat (eigenes Ablauf-/Makroformat,
Persistenz von Aufnahmen, Replay im Daemon). Ab Phase 5 gibt es einen Aktions-Recorder nur als **Aufnahme + Code-Export** (Python,
C#, CLI; §14): Ausgeführt wird der exportierte Code vom Nutzer selbst.

Die Abgrenzung des Recorders (D0) steht ausführlich in §3.5 und §14: Aufnahme und **zustandsloser Code-Export** (`code.export`), kein
Ablaufformat, keine Persistenz, kein Replay im Daemon.

### 1.2 Zielgruppen

- Automatisierungs- und Testentwickler, die stabile Selektoren brauchen
- Skript-Clients (Python u. a.) über das offene Protokoll
- KI-Agenten über MCP (ab Phase 1.5) – inklusive Claude Code bei der Weiterentwicklung von Uix selbst

### 1.3 Out of scope (Stand 1.0)

Zusammengefasst aus den Abgrenzungen aller Phasen (§3.1–§3.6). Mögliche Erweiterungen nach 1.0 stehen in der Roadmap (§20.1); alles
andere hier ist bewusst nicht Teil von Uix.
- Test-Runner, RPA-Orchestrator, Workflow-Designer; ein eigenes Ablauf-/Makroformat, Persistenz von Aufnahmen und Replay im Daemon.
- Remote-Zugriff: Der Daemon spricht nur über lokale Named Pipes mit Clients desselben Benutzers (§6.1); Persistenz von
  Selektor-Bibliotheken.
- Uix startet, beendet oder konfiguriert nie Browser, JVMs oder SAP-Verbindungen; keine Browser-Navigation (`Page.navigate`, Reload,
  Tabs öffnen/schließen), keine Datei-Dialoge, Downloads oder Zwischenablage über die Extension.
- Mausrad/Scrollen und Hover im Recorder, globale Hotkey-Trigger, Aktionen ohne Ziel. (Drag-and-Drop, `force`, eine Ablaufzeit der
  Freischaltung und benannte Java-/MSAA-Aktionen fehlen in 1.0, stehen aber als mögliche Erweiterung in §20.1.)
- Cloud-OCR oder fremde OCR-Engines; Konfidenzwerte von OCR.
- Firefox und Safari, Extensions in WebView2, `chrome.debugger`; SAP Web GUI über `sap::` (das ist Web-Inhalt: `web::`/`cdp::`), SAPs
  eigener Recorder, `StartTransaction`/`SendCommand`.
- JavaFX über die Access Bridge (JavaFX ist über UIA abgedeckt). 32-Bit-JVMs werden in 1.0 nicht unterstützt (Helper-Prozess: §20.1).
- Recorder und `tree.watch` über MCP; ein Recorder-Befehl in der CLI.
- Für 1.0 keine Veröffentlichung in Paketregistern und Stores (PyPI, NuGet, Chrome Web Store, Edge Add-ons): Release 1.0 liefert
  ZIPs, Wheel und sdist als Release-Artefakte (§2.1); eine spätere Veröffentlichung steht in §20.1.

## 2. Versionierung und Kompatibilität

### 2.1 Produktversion und Release-Artefakte (S31)

- **Produktversion** nach SemVer, aktuell `1.0.0-rc.1`. Einzige Quelle ist `<Version>` in `Directory.Build.props` (alle .NET-Assemblies,
  `system.hello.serverVersion`, `uix --version`, MCP-`serverInfo`, `host.hello.hostVersion`). Gespiegelt und per `tools/version.ps1`
  geprüft (`-Check`, in CI und in `tools/package.ps1`) bzw. gesetzt (`-Set <version>`):
  - `python/pyproject.toml` und `uix.__version__` in der PEP-440-Schreibweise (`1.0.0rc1`),
  - `src/inspector-web/package.json` und `src/browser-extension/package.json` (samt `package-lock.json`) wörtlich,
  - das Extension-Manifest: `version` rein numerisch (`1.0.0`, wie Chromium es verlangt), `version_name` = die volle Version
    (`1.0.0-rc.1`; erzeugt von `scripts/manifest.mjs` aus `package.json`).
- **Unabhängig davon:** `protocolVersion` bleibt **1** (§2.2), die Bridge hat ihre eigene `bridgeVersion` 1 (§8.6.1). Die Produktversion
  ändert nie das Wire-Format.
- **Release-Artefakte** (`tools/package.ps1 [-Version V] [-OutDir D] [-SelfContained] [-SkipSmoke]`, Ausgabe `artifacts/release/`, nie
  eingecheckt; Lizenzinventur `python tools/third_party.py --check`):
  - `uix-<version>-win-x64.zip`: ein gemeinsamer Ordner mit `uix.exe`, `Uix.Inspector.exe` (samt `wwwroot/`), `Uix.NativeHost.exe` und
    ihren Abhängigkeiten, `extension/` (Produktions-Bundle der Extension), `LICENSE`, `THIRD-PARTY-NOTICES.md`, `README.md`.
    Standard ist framework-abhängig (.NET 10 Desktop Runtime x64), `-SelfContained` bündelt die Laufzeit.
  - `uix-extension-<version>.zip`: nur das Produktions-Bundle der Extension (geprüft: kein WebSocket-/Test-Code, keine feste
    Host-Berechtigung, `optional_host_permissions`).
  - `uix_client-<pep440>-py3-none-any.whl` und `uix_client-<pep440>.tar.gz` (Python-Client, §7.7).
  - `SHA256SUMS.txt` über alle Artefakte.
- Ein `v*`-Tag baut über `.github/workflows/release.yml` dieselben Artefakte und legt ein **Entwurfs**-Release an (nie automatisch
  veröffentlicht). Der Tag `v1.0.0` folgt erst nach dem manuellen Gesamt-Endtest gegen das Release-Paket (§18.7).

### 2.2 Protokollversion, Capabilities und Forward-Compatibility (ab Phase 2)

- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, die Pipe bleibt `uix.v1.<sessionId>`, `daemon.json` bleibt unverändert.
- Neue Fähigkeiten meldet `system.hello` als Capabilities: `screenshot` (S10), `fuzzy` (S11), `spatial` (S12a; schließt `labeledby` ein).
  Clients prüfen die Capability, bevor sie eine Funktion anbieten.
- **Neue Regel zu §6.2 (Forward-Compatibility):** Clients müssen unbekannte Felder, unbekannte Werte von String-Enums in
  *Ergebnissen* (z. B. `FilterOp`) und unbekannte Diagnose-Codes tolerieren (anzeigen oder ignorieren, nicht abstürzen). Die eigenen
  Clients (Inspector, `uix mcp`, Python) halten sich daran; der Python-Generator erzeugt tolerante Enums (§7.7.3).
- Jeder v1-Selektor bleibt gültig und liefert dieselben Treffer in derselben Reihenfolge. Neue Werte in Ergebnis-Enums (`FilterOp.fuzzy`,
  `ModelSegment.anchors`) entstehen nur, wenn der Client die neue Syntax benutzt.
- Ein v1-Daemon lehnt v2-Syntax mit `SelectorSyntax` ab; Clients erkennen das vorab an der fehlenden Capability.

### 2.3 Multi-Tech (ab Phase 3)

- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  `NodeSummary.tech`, `ModelSegment.tech`, `system.hello.drivers` und der Fehlercode `UnsupportedTech` (-32007) gibt es seit v1.
- **Kompatibilitätsgarantie:** Jeder Selektor ohne `tech::`-Präfix ist reines UIA und liefert dieselben Treffer in derselben
  Reihenfolge wie in Phase 2 – es gibt keine automatische Umleitung auf andere Treiber.
- Für v1-Clients sichtbar sind nur: zusätzliche Kinder mit `tech ≠ "uia"` in `tree.children` eines Andockpunkts (§4.4) und Treffer
  anderer Treiber bei `element.fromPoint`/Picker in Fenstern, die ein Treiber als `primary` beansprucht (Java, §4.2). Beides decken die
  Forward-Compat-Regeln aus §2.2 ab (unbekannte Felder, Enum-Werte und Diagnose-Codes tolerieren).
- Neue Capability `multitech` (S14): Tech-Wechsel, Namensräume, Präsenzfilter, Stitching. Welche Treiber bereit sind, meldet
  `system.hello` in `drivers` (nur bereite) und `driverStatus` (alle konfigurierten, mit Zustand).
- Ein Versionssprung auf 2 wäre nur nötig, wenn sich die Bedeutung eines bestehenden Felds ändert (z. B. mehrere Wurzeln in
  `tree.roots`, anderer Typ von `drivers`). Phase 3 vermeidet beides.

### 2.4 Aktionen (ab Phase 4)

- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  Ein Sprung auf 2 hieße eine neue Pipe, die bestehende Clients (Inspector, `uix mcp`, installierte Python-Pakete, `tools/smoke.py`)
  nicht fänden – ohne dass sich die Bedeutung eines bestehenden Felds ändert.
- Neue Capability **`actions`**: Der Daemon kennt die `action.*`-Methoden (`dryRun` ist immer nutzbar). Ob er ausführen **darf**,
  steht in `HelloResult.actionPolicy.enabled` (§10.3).
- Die neuen Fehlercodes -32009 … -32012 (§10.1.4) kommen nur von `action.*`; ältere Clients rufen diese Methoden nie auf.
- Ein Daemon ohne Freischaltung verhält sich für jeden Client exakt wie in Phase 3 (außer der zusätzlichen Capability und dem
  optionalen Feld `actionPolicy`, die die Forward-Compat-Regeln aus §2.2 abdecken). `uix mcp` ohne `--allow-actions` liefert
  ein byte-gleiches `tools/list` wie in Phase 3.

### 2.5 Tree-Events, OCR, KI-Vision, Recorder (ab Phase 5)

- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert
  (ein Sprung auf 2 hieße eine neue Pipe, die installierte Clients nicht fänden).
- Neue Capabilities: `treeWatch` (S24), `snapshot` (S26), `recorder` (S27). Der OCR-Treiber erscheint über `drivers`/`driverStatus`
  (`ocr`) und braucht `multitech`.
- Neue Notifications gehen nur an den Client, der sie abonniert hat (`tree.watch`) bzw. die Aufnahme gestartet hat
  (`recorder.start`). Ein Client, der nichts davon aufruft, sieht exakt das Verhalten von Phase 4 (plus Capabilities und den Treiber
  `ocr` in `driverStatus`, abgedeckt durch die Forward-Compat-Regeln aus §2.2).
- Kein neuer Fehlercode. Konflikte um die Eingabe-Hooks (Picker, Recorder, ausgeführte Aktionen) ergeben `-32005 PickerBusy` mit
  einer Meldung, die den Grund nennt.
- MCP: Ohne `--allow-actions` liefert `tools/list` 14 Tools; die ersten 12 sind **byte-gleich** zu Phase 3, die zwei neuen folgen
  (§13.6). Mit `--allow-actions` folgen danach die sechs Aktions-Tools wie in Phase 4.

### 2.6 Browser-Extension und SAP (ab Phase 6)

- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  Es gibt **keine neue Client-Methode** und keinen neuen Fehlercode.
- Für Clients neu sind nur die Tech-Werte `web` und `sap` (offene Strings seit v1) in `drivers`/`driverStatus`, `NodeSummary.tech`,
  `element.fromPoint { tech }`, `picker.start { tech }`, `recorder.start { preferTech }` und `ActionPolicy.techs`.
- Das Protokoll zwischen Daemon und Extension („Bridge“, §8.6.2) ist **intern**: eigene Versionsnummer `bridgeVersion` (Start: 1), eigene
  Pipe, DTOs in `Uix.Protocol/Bridge`, exportiert nach `protocol/schema/bridge.schema.json` und
  `src/browser-extension/src/generated/bridge.ts`; nicht in der Protokoll-Tabelle von §6, nicht im Python-Client, nicht in MCP.
- **MCP (E8):** `tools/list` und `instructions` bleiben byte-gleich zu `*.phase5.json` (14 Lese-Tools). Die Texte sind treiberneutral;
  die Zeile `Drivers: …` von `uix_tree_roots` nennt `web`/`sap` dynamisch aus `system.hello`.
- Eine bestehende Policy ohne `techs` („alle“) erlaubt ab Phase 6 auch `web` und `sap`; der Daemon schreibt dann beim Start eine
  Warnzeile ins Log. `web`-Aktionen brauchen zusätzlich ein nicht leeres `allowedOrigins` (§11.9.3), `sap` eine `!`-Freigabe (§8.7.8).

## 3. Funktionsumfang

Die Feature-IDs F1–F29 sind über alle Phasen eindeutig. Die Out-of-scope-Listen der Unterabschnitte geben den Stand ihrer Phase wieder
(viele Punkte kamen später, z. B. Aktionen in Phase 4); was für 1.0 dauerhaft draußen bleibt, steht in §1.3.

### 3.1 Phase 1 (MVP) und Phase 1.5 (MCP)

#### Must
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

#### Should (beide in S8 umgesetzt)
- UIA2 als Alternative zu UIA3 (Daemon-Option `uix daemon --automation uia2`; derselbe Treiber über FlaUI.UIA2, `system.hello`
  meldet dann zusätzlich die Capability `uia2`)
- `F2`-Pause im Picker (3 s) für Hover-, Kontext- und Klickmenüs: Der Picker folgt der Maus 3 s lang nicht, das Overlay bleibt mit
  Countdown auf dem letzten Element, und Klicks erreichen die Ziel-App (z. B. um ein Menü zu öffnen). Danach geht das Picken an der
  aktuellen Mausposition weiter. `F2` und sein Key-Up werden geschluckt; erneutes `F2` startet die 3 s neu, `Esc` bricht auch während
  der Pause ab. Der startende Client bekommt `picker.paused`.

#### Out of Scope Phase 1
Python-Paket, Aktionen (click/type/invoke), Treiber außer UIA, Remote-Zugriff,
UIA-Events/Auto-Refresh, Screenshots, elevated Ziele (nur Erkennung und Fehlermeldung), Persistenz von Selektor-Bibliotheken.
MCP folgt unmittelbar als Phase 1.5 (§7).

### 3.2 Phase 2 (Screenshots, Fuzzy, Anker, Python-Client)

| ID | Feature | Slice |
|----|---------|-------|
| F9 | **Element-Screenshots:** Ausschnitt eines Elements oder Rechtecks als PNG (Protokoll, CLI, MCP mit `ImageContent`, Vorschau im Inspector) | S10 |
| F10 | **Unscharfe Treffer:** Operator `~=` mit Ähnlichkeits-Score 0.0–1.0, Schwellwert optional (Default 0.8), kombinierbar mit ` i` | S11 |
| F11 | **Räumliche Anker:** `:right-of(…)`, `:left-of(…)`, `:above(…)`, `:below(…)`, `:near(…)`; UIA-Key `labeledby`; Generator nutzt `labeledby` und Anker vor `:nth` | S12a (Engine, Protokoll, CLI, Generator), S12b (Inspector) |
| F12 | **Python-Client `uix-client`:** reines Python ≥ 3.11 ohne Laufzeit-Abhängigkeiten, generierte Typen, Autostart, typisierte Exceptions, Abbruch, `wait_for` | S13 |

**Verschoben (spätere Roadmap):** UIA-Events / Auto-Refresh. **Weiter out of scope:** Aktionen (click/type/invoke), weitere Treiber,
Remote-Zugriff, Persistenz von Selektor-Bibliotheken, Veröffentlichung auf PyPI.

### 3.3 Phase 3 (Multi-Tech: Router, CDP, MSAA/IA2, Java)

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

### 3.4 Phase 4 (Aktionen, Auto-Waiting, Sicherheitsmodell)

| ID | Feature | Slice |
|----|---------|-------|
| F18 | **Sicherheitsmodell, Auto-Waiting und Protokoll:** `ActionGuard` mit Default-Deny, Policy, geschützten Prozessen, Integritätsregeln, Audit-Log mit Redaction, `dryRun`; treiberneutrale Auto-Waiting-Engine in `Uix.Core`; `action.*`-Methoden, `IActionableDriver`, `FakeActionDriver`; `dryRun` gegen echtes UIA | S19 |
| F19 | **UIA-Aktionen und Win32-Hardware-Input:** semantische UIA-Patterns ohne Mausbewegung, `SendInput` für Klick, Text und Tastenkombinationen, Moduswahl, UIPI-Erkennung, interaktive TestApps | S20 |
| F20a | **CDP-Aktionen:** zweistufige Allowlist mit `CdpActionGrant` und Funktionskatalog, Zustände, `Input.*`, `insertText`, `selectOption` | S21a |
| F20b | **MSAA/IA2- und Java-Aktionen:** `accDoDefaultAction`/`accSelect`/`put_accValue`, JAB-Aktionen hinter `IJabApi` | S21b |
| F21 | **CLI, Python, MCP:** `uix click/type/send-keys/invoke/select/focus`, ergonomische Python-Methoden und Exceptions, MCP-Action-Tools nur mit Opt-in | S22 |
| F22 | **Inspector-Sandbox und Abschluss:** „Test Action“ mit Dry-Run-Vorschau, Cross-Tech-Akzeptanz, Review, Doku-Abgleich | S23 |

**Out of scope Phase 4:** Makro-Recorder (ab Phase 5 nur als Aufnahme + Code-Export, ohne Ablaufformat und Replay im Daemon:
§14), Drag-and-Drop, globale Hotkey-Trigger, Browser-Navigation (`Page.navigate`), UIA-Events/
Auto-Refresh, Starten von Prozessen durch Uix, benannte Java-/MSAA-Aktionen außer der Default-Aktion, eine Option `force` (Prüfungen
überspringen), Locator-Objekte im Python-Client, eine Ablaufzeit der Freischaltung (`--actions-ttl`), Aktionen ohne Ziel (z. B.
`sendKeys` an „das, was gerade fokussiert ist“).

### 3.5 Phase 5 (Tree-Events, OCR, KI-Vision, Recorder)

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

### 3.6 Phase 6 (Browser-Extension `web::`, SAP `sap::`)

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

## 4. Treiber-Modell und Router

### 4.1 Treiber
- Ein Treiber hat einen `tech` (`uia`, `cdp`, `msaa`, `java`), ein Vokabular (Rollen, Keys, Namensräume), ein Generator-Profil und eine
  **Treiber-Wurzel** (UIA: der Desktop; Fremdtreiber: eine virtuelle Wurzel, deren Kinder die **Einstiegswurzeln** sind – CDP: das
  `#document` jeder Seite, Java: jedes Java-Top-Level-Fenster, MSAA: `OBJID_CLIENT` eines Fensters).
- `uia` ist der Host-Treiber (Default-Tech des ersten Segments, Wurzel von `tree.roots`). Alle anderen sind **Fremdtreiber**: Sie docken
  an ein Fenster (HWND) an, das UIA ebenfalls kennt.
- Treiber werden erst bei Bedarf geladen (CDP beim ersten Chromium-Fenster bzw. `cdp::`, Java beim ersten `SunAwt*`-Fenster bzw.
  `java::`, MSAA bei `msaa::`/„Inspect with MSAA“). Fehlt eine Voraussetzung (keine `WindowsAccessBridge-64.dll`, kein CDP-Endpoint),
  meldet `driverStatus` `unavailable` mit Grund; der Daemon startet trotzdem.

### 4.2 Claims und Vorrang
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

- Mit `tech` (`picker.start { tech }`, `element.fromPoint { tech }`, „Inspect with …“) wird ausdrücklich ein Treiber gewählt (§4.5).
- Scheitert ein Fremdtreiber beim Hit-Test (Fehler, Timeout), nimmt der Picker still das UIA-Ergebnis (Log-Warnung einmal pro Fenster).

### 4.3 Registry
- `elementId`s bleiben opak (`e:<n>`); ein Eintrag gehört zu `(tech, identity)`. `identity` ist pro Treiber eindeutig und für die
  Lebensdauer des Elements stabil (UIA: RuntimeId; CDP: `endpoint/targetId/backendNodeId`; MSAA: IA2-`uniqueID`, sonst HWND + `ChildId`,
  sonst Strukturpfad ab dem nächsten HWND; Java: kanonisiert per `isSameObject`).
- Obergrenze 4096 Einträge über alle Treiber, LRU. Verdrängte oder als veraltet erkannte Einträge geben ihr natives Handle frei –
  auf dem Thread, dem es gehört (Java: `releaseJavaObject`; COM: `Release` auf der STA-Lane).

### 4.4 Baum über Treibergrenzen (Stitching)
- **Andockpunkt** eines Fremdtreibers für ein HWND `H` ist das UIA-Element von `H` (`ElementFromHandle(H)`, dessen
  `NativeWindowHandle == H`).
- `tree.children` eines Andockpunkts: zuerst seine UIA-Kinder, danach die Einstiegswurzeln aller Treiber, die `H` beanspruchen und
  Stitching erlauben (§4.2), in der Reihenfolge `java`, `cdp`. `total` zählt alle; Paging läuft über die zusammengesetzte Liste.
- `tree.children` eines Fremdknotens: die Kinder im Fremdtreiber (`view`-Abbildung pro Treiber, §8.2–§8.4).
- `tree.ancestors` eines Fremdknotens: der UIA-Pfad bis zum Andockpunkt, dann der Fremdpfad ab der Einstiegswurzel bis zum Element.
- `NodeSummary.alternateTechs` (neu, optional) nennt am Andockpunkt die Treiber, die sein HWND beanspruchen (auch ohne Stitching,
  z. B. `msaa`), damit Clients „Inspect with …“ anbieten können.
- `tree.roots` bleibt **eine** Wurzel: der UIA-Desktop.

### 4.5 Picker und `element.fromPoint`
1. `WindowFromPoint` liefert das HWND unter dem Punkt (nur ein Routing-Hinweis), der Claim-Cache die Claims für es und seine
   Vorfahren-Fenster.
2. Ohne `tech`: Ein `primary`-Claim gewinnt, sonst UIA (wie bisher). Mit `tech`:
   - `element.fromPoint { tech }` ist **streng**: das Element dieses Treibers oder `NotFound`; ein unbekannter oder nicht bereiter Treiber
     ergibt `UnsupportedTech` (-32007) mit Hinweis.
   - `picker.start { tech }` ist eine **Vorliebe**: Wo der Treiber nichts liefert, zeigt der Picker das UIA-Element (der Picker soll immer
     etwas zeigen).
3. Die 150-ms-Verwerfregel, das 3-s-Pick-Budget, das Schlucken von Klick und `Esc` und die Sicherheitsregel bei Verbindungsende gelten
   unverändert. Das Overlay-Label nennt den Tech, wenn er nicht `uia` ist (`java · button · OK`).
4. `picker.picked.ancestors` ist der gestitchte Pfad (§4.4), `selector`/`model` kommen aus dem Cross-Tech-Generator (§5.14).

### 4.6 Die sieben Treiber im Überblick

| Tech | Technologie | Projekt | Anbindung | Claim / Stitching | Lesen | Aktionen | Voraussetzung (`driverStatus`) | Details |
|---|---|---|---|---|---|---|---|---|
| `uia` | UI Automation (UIA3 über FlaUI; optional UIA2) | `Uix.Driver.Uia` | Host-Treiber, Wurzel = Desktop | – (Host, Default-Tech) | immer | semantisch (Patterns) und Hardware | immer `ready` | §8.1 |
| `cdp` | Chromium DevTools Protocol | `Uix.Driver.Cdp` | `#document` jeder Seite am äußersten Browserfenster | `supplement`, Stitching | Lese-Allowlist, nur Loopback | Seiten-Events (`Input.*`) und Hardware, zweistufige Allowlist | Browser mit `--remote-debugging-port=0` und eigenem Profil | §8.2 |
| `msaa` | MSAA / IAccessible2 (`oleacc.dll`) | `Uix.Driver.Msaa` | `OBJID_CLIENT` eines Fensters | `supplement`, **ohne** Stitching | `msaa::`, `tech: "msaa"` | `accDoDefaultAction`/`accSelect`/`put_accValue` und Hardware | immer (IA2 optional) | §8.3 |
| `java` | Java Access Bridge | `Uix.Driver.Java` | Java-Top-Level-Fenster | **`primary`**, Stitching | Swing/AWT | JAB-Aktionen; Klick per Hardware (D2) | `WindowsAccessBridge-64.dll`, Bridge in der JVM aktiv, 64-Bit-JVM | §8.4 |
| `ocr` | `Windows.Media.Ocr` (lokal) | `Uix.Driver.Ocr` | jedes UIA-Element mit Rechteck (`region`) | **kein Claim**, nur explizit | `ocr::`, `tech: "ocr"`, `includeOcr` | nur Hardware-Klick/-Fokus | installierte OCR-Sprache | §8.5 |
| `web` | Browser-Extension (MV3) + Native Messaging | `Uix.Driver.Web`, `Uix.NativeHost`, `src/browser-extension` | wie `cdp` | `supplement`, Stitching nur ohne `cdp` | nach Site-Freigabe im Popup | Content-Script (`SyntheticEvents`) und Hardware; `allowedOrigins` Pflicht | `uix ext install`, Extension geladen | §8.6 |
| `sap` | SAP GUI Scripting (`IDispatch`) | `Uix.Driver.Sap` | Fenster-Objekt `wnd[n]` | `supplement`, **ohne** Stitching, nur explizit | `sap::`, `tech: "sap"` | semantisch über die Aktions-Allowlist; `guarded`, OK-Code-Flag | SAP GUI mit Client- und Server-Scripting | §8.7 |

- Alle Fremdtreiber docken nur an UIA an (`CanAttachTo("uia")`); erlaubte Wechsel sind damit `uia → cdp|msaa|java|ocr|web|sap`
  (§5.3.1). Stitching-Reihenfolge am Andockpunkt: `java → cdp → web` (§4.4, §8.6.4.2).
- Fehlende Voraussetzungen verhindern nie den Start des Daemons (Invariante 14); jeder Treiber lässt sich in `config.json` mit
  `drivers.<tech>.enabled: false` abschalten (`disabled`, §6.5).
- Thread-Modell pro Treiber (Invariante 3): UIA MTA-Lanes pro Prozess, CDP und `web` asynchron mit Frist pro Kommando, MSAA und SAP
  STA-Lanes mit Pump, Java ein Pump- und ein Aufruf-Thread, OCR ein eigener Worker.

## 5. Selektor-Sprache und Generator

§5.1–§5.6 sind der Kern aus Phase 1 (Nummern unverändert), §5.7 ff. die Erweiterungen der späteren Phasen.

### 5.1 Grammatik

**Gesamtstand (Grammatik v3).** Zusammengesetzt aus §5.1.1 (v1), §5.1.2 (v2) und §5.1.3 (v3); verbindlich sind die Einzelregeln dort.
```
selector    := ['>>'] segment (combinator segment)*
combinator  := '>' | '>>'                                ; direktes Kind | beliebiger Nachfahre
segment     := [tech '::'] (role | '*') filters? spatial* nth?
tech        := ident                                     ; uia (Default), cdp, msaa, java, ocr, web, sap
filters     := '[' filter (',' filter)* ']'
filter      := key op string [threshold] [' i']
             | key                                       ; Präsenzfilter (§5.11)
key         := ident ('.' ident)*                        ; Namensraum = erster Teil, z. B. attr.data-testid (§5.10)
op          := '=' | '!=' | '=~' | '*=' | '^=' | '$=' | '~='
threshold   := digit ['.' digit{1,3}]                    ; nur nach '~=', 0 < t ≤ 1, Default 0.8 (§5.7)
spatial     := ':' relation '(' anchor [',' int] ')'     ; räumliche Anker (§5.8)
relation    := 'right-of' | 'left-of' | 'above' | 'below' | 'near'
anchor      := ['>' | '>>'] aseg (combinator aseg)*
aseg        := [tech '::'] (role | '*') filters? nth?
nth         := ':nth(' int ')'
ident       := [A-Za-z_][A-Za-z0-9_-]*
string      := '"' … '"'                                 ; Escapes \" \\ (jeder andere Backslash bleibt wörtlich)
```

#### 5.1.1 Grammatik v1 und Lexik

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
                                       ; ab S11 zusätzlich '~=' (unscharf) mit optionalem Schwellwert: §5.1.2/§5.7
                                       ; ab S12a räumliche Anker vor :nth, z. B. edit:right-of(text[name="Name:"]): §5.8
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

#### 5.1.2 Erweiterungen v2 (Phase 2): Schwellwert und räumliche Anker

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

#### 5.1.3 Erweiterungen v3 (Phase 3): Präsenzfilter und Namensräume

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

### 5.2 Offene Bezeichner (Treiber-Neutralität)

- Der Parser in `Uix.Core` ist rein syntaktisch. `tech`, `role` und `key` landen als **Strings** im AST; es gibt dort keine UIA-Enums.
- Die Bedeutung liefert der zuständige Treiber: Er bildet `role` auf seine Rollen ab (UIA: ControlType) und kennt seine Keys.
- Semantische Prüfung (unbekannte Rolle → Warnung, unbekannter Key → Fehler, unbekannter `tech` → Fehler `UnsupportedTech`) erfolgt im Treiber und erscheint als Diagnose in `selector.parse`/`selector.validate`, nicht als Syntaxfehler.
- **UIA-Vokabular v1:**
  - Rollen = ControlType in Kleinbuchstaben: `window, pane, button, edit, document, text, list, listitem, tree, treeitem, menu, menuitem, tab, tabitem, checkbox, radiobutton, combobox, …`
  - Keys: `aid` (AutomationId), `name`, `class` (ClassName), `fw` (FrameworkId), `process` (Prozessname des Elements);
    ab S12a `labeledby` (Name des UIA-`LabeledBy`-Labels, nur bei Bedarf gelesen; Reihenfolge `aid, name, labeledby, class, fw, process`)
  - Rollen und Keys vergleicht der UIA-Treiber case-insensitiv; die kanonische Form ist kleingeschrieben.

### 5.3 Technologie-Präfix

- `tech::segment` wählt den Treiber für dieses Segment **und alle folgenden**, bis zum nächsten Präfix.
- Fehlt das Präfix, erbt das Segment den `tech` des vorherigen Segments; das erste Segment hat implizit `uia`.
- v1 akzeptiert ausschließlich `uia::` (gleichbedeutend mit „kein Präfix“). Der kanonische Formatter lässt redundante Präfixe weg.
- Damit bleiben alle v1-Selektoren in späteren Versionen gültig. Ausblick Phase 3: `window[process="chrome.exe"] >> cdp::button[name="OK"]` – die Treffer des letzten `uia`-Segments dienen dem `cdp`-Treiber als Host-Kontext. Diese Übergabe-Semantik wird erst in Phase 3 spezifiziert.

#### 5.3.1 Technologie-Wechsel `tech::` (ab S14)

- Vererbung wie §5.3: Ein Präfix gilt für sein Segment und alle folgenden; ohne Präfix erbt ein Segment den Tech des vorigen, das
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
  - Die Einstiegswurzeln selbst sind in Selektoren **transparent** (nicht matchbar, wie der Desktop); im Baum erscheinen sie (§4.4).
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

### 5.4 Beispiele

```
window[process="Uix.TestApp.Wpf.exe"] >> button[aid="SaveButton"]
window[process="notepad.exe", name$=" - Editor"] >> document
window[aid="MainForm"] > pane >> listitem[name=~"^Rechnung \d+$"]:nth(1)
uia::window[class="CabinetWClass"] >> treeitem[name="Dieser PC" i]
```

#### 5.4.1 Beispiele mit Fremdtreibern (Phase 3)

```
window[process="msedge.exe"] >> cdp::button[attr.data-testid="save"]
window[process="msedge.exe"] >> cdp::input[attr.type="checkbox", attr.disabled]
window[process="Uix.TestApp.Swing.exe"] >> java::push-button[name="OK"]
window[class="TFormMain"] >> msaa::list-item[name="Rechnung 2024"]
>> cdp::a[attr.href$="/impressum"]
window[process="msedge.exe"] >> cdp::input:right-of(label[attr.for="email"])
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

### 5.7 Unscharfer Vergleich `~=` (S11)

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

### 5.8 Räumliche Anker (S12a)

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
  (§5.5) wird für Segmente mit Anker jeder Kontext einzeln ausgewertet (keine Zusammenlegung).
- **Ergebnis:** `SegmentResult.anchors` meldet pro Anker-Pseudo die gefundenen Anker (Summe über die Kontexte).
- `INode` bekommt ein Snapshot-Rechteck und `isOffscreen` (Core-eigener Rechtecktyp, keine Windows-Typen; Invariante 1). Der UIA-Treiber
  liest `BoundingRectangle`/`IsOffscreen` im selben CacheRequest wie die übrigen Attribute.
- **Umsetzung (S12a):** `NodeBounds`/`INode.Bounds`/`INode.IsOffscreen` und `SpatialGeometry` in `Uix.Core`; der Matcher wertet
  Segmente mit Ankern pro Kontext aus (`StepRun.AnchoredAsync`), die Anker-Selektoren laufen über dieselbe Auswertung wie Selektoren
  (relativ zum Kontext). Mehrdeutige Anker zählen mit dem kleinsten Abstand; `AmbiguousAnchor` nennt die größte Anzahl pro Kontext.
  Elemente ohne verwendbares Rechteck zählen für `MissingBounds` (eine Warnung pro Segment), ein Anker ohne Rechteck zählt trotzdem
  als „gefunden“ (kein `AnchorNotFound`). Tippfehler-Schutz: `rolle:bezeichner(` gilt als Pseudo-Versuch (Meldung mit den Relationen),
  `rolle:bezeichner` ohne Klammer weiter als Tippfehler für `tech::`.

#### 5.8.1 Räumliche Anker und Tech (Phase 3)

- Ein Anker-Selektor erbt den Tech seines Trägersegments. Ein Präfix im Anker ist nur erlaubt, wenn es diesem Tech entspricht
  (redundant, der Formatter lässt es weg); sonst `UnsupportedTech` am Anker-Präfix.
- Anker werden wie in Phase 2 pro Kontext des Segments ausgewertet. Ist das Segment das erste nach einem Wechsel, ist der Kontext der
  UIA-Host, und der Anker sucht – weil er den Fremd-Tech erbt – über die Einstiegswurzeln **im Fremdinhalt unter dem Host**
  (`window >> cdp::input:right-of(label[attr.for="email"])` sucht das Label im DOM des Fensters, nicht in UIA).
- Die Geometrie ist unverändert (physische Pixel). Fremdtreiber liefern Rechtecke in physischen Pixeln; nicht sichtbare Elemente
  (Hintergrund-Tab, außerhalb des Viewports, `display:none`, Java `!showing`) sind `isOffscreen` und gehen unter `MissingBounds`.
- `selector.anchor`: Ziel und Anker müssen denselben Tech haben, sonst `InvalidParams`.

### 5.9 UIA-Key `labeledby` (S12a)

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

### 5.10 Namensräume und `attr.*`

- Ein Key mit Punkt gehört zu einem Namensraum (erster Teil). Treiber deklarieren ihre Namensräume im Vokabular; jeder Key
  `ns.<rest>` eines deklarierten Namensraums ist bekannt (kein `UnknownKey`), wenn `<rest>` nicht leer ist.
- **`attr`** = freie Attribute des Elements: CDP – die HTML-Attribute (`attr.id`, `attr.class`, `attr.data-testid`, `attr.href`, …);
  MSAA – die IA2-Objektattribute (`IAccessible2::attributes`). UIA und Java haben keinen Namensraum `attr` (`UnknownKey`).
- Vergleich der Key-Namen nach dem Vokabular des Treibers (CDP: case-insensitiv, kanonisch klein). Werte vergleichen wie alle Filter
  (ordinal, ` i` für case-insensitiv). Ein fehlendes Attribut gilt wie in v1 als leerer String.
- **Kanonische Reihenfolge:** feste Keys des Treibers in Vokabular-Reihenfolge, danach alle anderen (Namensraum-Keys) alphabetisch.
- Das Modell (§5.14.2) listet neben den festen Keys die Namensraum-Attribute, die das Element hat (alphabetisch, höchstens 32, Werte bis
  1024 Zeichen; der Treiber kann einzelne ausnehmen, CDP z. B. `attr.style`).

### 5.11 Präsenzfilter `[key]`

- Trifft, wenn das Element das Attribut **hat**, auch mit leerem Wert (boolesche HTML-Attribute wie `disabled`, `hidden`,
  `aria-checked=""`). Grundlage ist die Unterscheidung „fehlt“ (`INode.GetAttribute` = `null`) vs. „leer“ (`""`); bei Treibern ohne
  diese Unterscheidung (UIA) heißt `[aid]` „AutomationId nicht leer“.
- `!` davor gibt es nicht; „fehlt“ schreibt man wie bisher als `[key=""]` (trifft fehlende und leere Werte).
- Neuer Operator im Modell: `FilterOp.exists` mit `value: ""`.

### 5.12 Generator: `labeledby` und räumliche Anker (S12a, Änderungen gegenüber §5.5)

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

### 5.13 SelectorModel: Fuzzy und Anker (Phase 2)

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
- Der Generator setzt Anker nur, wenn er Schritt 4b nutzt; das Panel kann weitere per Anker-Pick hinzufügen (§7.9.2).

### 5.14 Generator und SelectorModel über Tech-Grenzen (Phase 3)

#### 5.14.1 Kette
- Die Kette eines Fremdelements ist der UIA-Pfad vom Top-Level-Fenster bis zum **Andockpunkt**, gefolgt vom Fremdpfad **ohne**
  Einstiegswurzel bis zum Element. Zwischen Andockpunkt und erstem Fremdsegment gilt damit genau die `>`-Semantik von §5.3.1.
- Eine Einstiegswurzel selbst ist nicht adressierbar (`selector.generate` → `InvalidParams` mit Hinweis), ebenso die Treiber-Wurzel.

#### 5.14.2 Generator
- Anker (Fenster) wie §5.5 mit dem Profil des Host-Treibers (UWP-Regel inklusive). Zielsegment mit dem Profil des Treibers des
  Ziels (CDP z. B. `attr.data-testid` → `attr.id` → `name` → …; Details in §8.2). Zwischenanker dürfen aus beiden Teilen der Kette kommen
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

#### 5.14.3 SelectorModel
- `ModelSegment.tech` trägt pro Segment den Tech; `selector.build` schreibt Präfixe nur bei Wechseln. Die Zuordnung Text → Panel
  (`selector.model { text }`) verlangt für ein Segment denselben Tech wie das Kettenelement.
- `ModelAttribute.op` kann `exists` sein (dann `value: ""`).

### 5.15 Generator-Profile der Treiber (Überblick)

Der Generator ist treiberneutral (`Uix.Core`); welche Keys er für das Zielsegment in welcher Reihenfolge probiert und welche Rollen als
Label für räumliche Anker dienen, liefert jeder Treiber als `GeneratorProfile`. Fenster-Anker kommen immer aus dem UIA-Profil (§5.5).

| Tech | Ziel-Keys (Reihenfolge) | Label-Rollen für Anker | Details |
|---|---|---|---|
| `uia` | `aid` → `name` → `labeledby` → `class` | `text` (Keys `aid`, `name`) | §5.5, §5.12 |
| `cdp`, `web` | `attr.data-testid`, `attr.data-test`, `attr.data-qa`, `attr.id`, `name`, `attr.name`, `attr.aria-label`, `text`, `attr.href` | `label` (Keys `attr.id`, `text`) | §8.2, §8.6.4.1 |
| `msaa` | `attr.id` (IA2), `name`, `description`, `childid` | `static-text`, `label` | §8.3 |
| `java` | `name`, `vname`, `description` | `label` | §8.4 |
| `ocr` | `word`/`line` mit `name~="…"` (Schwellwert 0.8) | benachbartes eindeutiges Wort | §8.5.5 |
| `sap` | `name` (DDIC-Feldname) + Rolle → `id` → `text` → `tooltip` (Zellen: `row`, `column`) | `label` | §8.7.4 |

Flüchtige Werte (GUIDs, Hashes, React-`:r1:`, `ember123`, CSS-Module-Hashes) meidet jedes Profil; Alternativen und die CDP-/Web-Variante
für UIA-Elemente in Chromium-Inhalt beschreiben §5.14.2 und §8.6.4.2.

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
                  alternateTechs?: string[] }                                   // ab S14: weitere Treiber am Andockpunkt (§4.4)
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
                //       | TechUnavailable (error) | NoForeignContent (warning) (ab S14, §5.3.1)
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
| `element.fromPoint` | `{ x, y, tech? }` (physische Pixel; `tech` ab S14: nur Elemente dieses Treibers, unbekannt/nicht bereit → `UnsupportedTech`) | `{ node: NodeSummary }` (Control View wie beim Picker; kein Element → `NotFound`; ohne `tech` gewinnt ein `primary`-Claim, sonst UIA, §4.5) |
| `element.screenshot` (ab S10) | `{ elementId?, rect?, padding? = 0 (0–500), maxDimension? (16–8192) }` (genau eins von `elementId`/`rect`) | `{ mimeType: "image/png", data (base64), width, height, rect (aufgenommen), scale, occluded? }` (Details: §9) |
| `picker.start` | `{ tech? }` (ab S14: bevorzugter Treiber mit UIA-Fallback; unbekannt/nicht bereit → `UnsupportedTech`) | `{}` |
| `picker.cancel` | `{}` | `{}` |
| `highlight.show` | `{ targets: HighlightTarget[] (1–50), color? = "#0091FF", label?, durationMs? = 3000 (1–60000) }` | `{ highlightId }` (`"h:<n>"`) |
| `highlight.clear` | `{ highlightId? }` | `{}` (ohne Id: alles; mit veralteter Id: nichts) |
| `selector.parse` | `{ text }` (≤ 8192 Zeichen) | `{ ok: bool, canonical?, diagnostics: Diagnostic[] }` (Syntaxfehler als Diagnose, kein RPC-Fehler) |
| `selector.validate` | `{ text, timeoutMs? = 5000 (1–60000), maxResults? = 100 (1–1000), highlight? = false }` | `{ count, truncated, durationMs, segments: SegmentResult[], matches: NodeSummary[], diagnostics: Diagnostic[], highlightId? }` |
| `selector.generate` | `{ elementId }` | `{ text, unique: bool, alternatives: string[] (≤ 3), model: SelectorModel }` (Desktop-Wurzel → `InvalidParams`, > 5 s → `Timeout`) |
| `selector.model` | `{ elementId, text? }` | `{ model: SelectorModel, diagnostics: Diagnostic[] }` (ohne `text`: die generierte Auswahl) |
| `selector.build` | `{ model: SelectorModel }` (≤ 256 Segmente, `nth` ≥ 1, bei `fuzzy` `threshold` 0 < t ≤ 1 mit ≤ 3 Nachkommastellen, sonst ignoriert; Anker mit `selector` und `maxDistance` ≥ 1) | `{ text, diagnostics: Diagnostic[] }` (`elementId` der Segmente wird hier nicht geprüft; ein nicht parsebarer Anker-Text ergibt eine Diagnose mit Position im Gesamttext) |
| `selector.anchor` (ab S12a) | `{ elementId, anchorElementId, contextElementId? }` | `{ anchor: ModelAnchor, unique: bool, diagnostics }` (Relation in der Reihenfolge right-of, below, left-of, above, near; ohne Rechteck/offscreen, Container oder Anker außerhalb des Kontexts → `InvalidParams`; Details: §6.7.1) |
| `action.click` (ab S19) | `ClickParams` = gemeinsam `{ elementId? \| selector?, timeoutMs? (0–60000), mode?: "auto"\|"semantic"\|"hardware", dryRun?, processScope?: string[] }` + `{ button?: "left"\|"right"\|"middle", clickCount? (1–2), modifiers?: string[], offset?: Point }` | `ActionResult { executed, dryRun, target: NodeSummary, mode, method, waitedMs, checks: ActionCheck[], verified?, dispatched?, policy?, warnings: string[] }` |
| `action.type` (ab S19) | gemeinsam + `{ text (1–65536), replace? = true, sensitive? = false }` | `ActionResult` (der Text erscheint nie in Ergebnis, Fehlern oder Logs) |
| `action.sendKeys` (ab S19) | gemeinsam + `{ keys (≤ 256, Grammatik §10.2.4) }` | `ActionResult` |
| `action.invoke` (ab S19) | gemeinsam (`mode: hardware` → `InvalidParams`) | `ActionResult` |
| `action.select` (ab S19) | gemeinsam + `{ itemText? \| itemNth? (≥ 1), additive? = false }` | `ActionResult` |
| `action.focus` (ab S19) | gemeinsam (`mode: hardware` → `InvalidParams`) | `ActionResult` (Details aller Aktionen, Sicherheitsmodell und `dryRun`: §10, §11; Treiber §8.1.1–§8.4.1) |
| `tree.watch` (ab S24) | `{ add?: string[], remove?: string[], view? }` (je ≤ 200 Einträge; ≤ 200 beobachtete Elemente pro Verbindung, 1000 pro Daemon) | `{ watched: int, rejected?: { elementId, reason: "stale" \| "limit" \| "unsupported" }[] }` (kehrt zurück, wenn die neuen Knoten erfasst sind; Details: §12) |
| `tree.unwatch` (ab S24) | `{}` | `{}` (leert das Watch-Set der Verbindung) |
| `page.snapshot` (ab S26) | `{ elementId?, selector?, maxNodes? = 300 (1–2000), maxChars? = 12000 (1000–100000), includeOffscreen?, includeOcr? }` (genau eins von `elementId`/`selector`; ein Selektor muss genau ein Element treffen, sonst `InvalidParams` mit der Trefferzahl) | `{ text, nodes: SnapshotNode[], total, truncated, durationMs, diagnostics }` – `SnapshotNode { elementId?, depth, tech, role, name?, value?, states?, rect? }`; `elementId` nur für interaktive Knoten und die Wurzel, sofort in `action.*`/`dryRun` nutzbar; Werte sensibler Felder nie; Budget 5 s (`Timeout`), hängende Teile → Warnung `PartialResult` (Details: §13) |
| `page.annotatedScreenshot` (ab S26) | `{ elementId?, selector?, padding?, maxDimension?, maxMarks? = 50 (1–200), includeOcr? }` | wie `element.screenshot` plus `marks: ScreenshotMark[] { label, elementId, tech, role, name?, rect, imageRect }` und `truncated`; Marke `N` = Element `e:N`, nur sichtbare, nicht verdeckte interaktive Elemente, größte zuerst (Fehler wie `element.screenshot`, u. a. `NotCapturable`) |
| `recorder.start` (ab S27) | `{ preferTech? }` | `{}` – Aufnahme für diese Verbindung (globale Hooks, die nichts schlucken und injizierte Eingaben ignorieren; Overlay `● REC`); `PickerBusy` (-32005) während eines Picks, einer ausgeführten Aktion oder einer anderen Aufnahme; `UnsupportedTech` bei unbekanntem `preferTech` (Details: §14) |
| `recorder.pause` / `recorder.resume` (ab S27) | `{}` | `{}` – Hooks aus bzw. wieder ein; das Feld, in das getippt wurde, wird vorher abgeschlossen; nur die startende Verbindung (sonst `InvalidParams`) |
| `recorder.stop` (ab S27) | `{}` | `{ steps: RecordedStep[] }` – `RecordedStep { id, kind: "click" \| "doubleClick" \| "rightClick" \| "type" \| "sendKeys", selector?, unique?, unverified?, alternatives?, elementId?, target?: NodeSummary, text?, replace?, redacted?, redactedReason?, incomplete?, keys?, button?, modifiers?, offset?, warnings: string[] }`; wartet höchstens 5 s auf offene Selektoren; nur die startende Verbindung |
| `code.export` (ab S27) | `{ steps: RecordedStep[] (≤ 2000), language: "python" \| "csharp" \| "cli", timeoutMs? (0–60000) }` | `{ code, warnings: string[] }` – zustandslos; redigierte Schritte lesen ihr Geheimnis aus `UIX_SECRET_n`; der Text der Schritte erscheint nie im Log |

**Notifications (Server → Client, nur an den Client, der `picker.start` aufgerufen hat):** `picker.hover { node }`, `picker.picked { node, ancestors: NodeSummary[], selector?, unique?, model? }` (`ancestors` = Control-View-Pfad wie `tree.ancestors`, leer, wenn er nicht ermittelbar war; `selector`/`unique`/`model` wie `selector.generate`, fehlen, wenn die Generierung scheitert; Pfad und Selektor teilen sich ein Budget von 3 s, danach kommt der Pick ohne sie – er gilt trotzdem), `picker.cancelled { reason: "user" | "request" | "shutdown" }`, `picker.paused { durationMs: int }` (ab S8: `F2`, §3.1; danach folgt wieder `picker.hover`, sobald ein Element unter der Maus liegt)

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
  erscheint ein unbekannter oder nicht erlaubter `tech` weiter als Diagnose gleichen Namens (§5.3.1).

**Fehlercodes:** `-32602 InvalidParams` · `-32001 SelectorSyntax` (data: `start`, `end`, `expected`) · `-32002 ElementStale` · `-32003 Timeout` · `-32004 AccessDenied` · `-32005 PickerBusy` · `-32006 NotFound` · `-32007 UnsupportedTech` · `-32008 NotCapturable` (ab S10: `element.screenshot` ohne sichtbaren Bereich) · ab S19 nur von `action.*`: `-32009 ActionsDisabled` · `-32010 ActionDenied` · `-32011 NotActionable` · `-32012 ActionFailed` (data: `ActionErrorData { reason, count?, waitedMs?, process?, unmet?, partial?, matches? }`, §10.1.4)

**Fehlersemantik:**
- `InvalidParams`: fehlende Pflichtfelder, `null` für Pflichtfelder, unbekannte Enum-Werte, Zahlen als String, `elementId` nicht im Format `e:<n>`, `offset`/`limit` außerhalb des Bereichs.
- `ElementStale`: Das Element existiert nicht mehr, oder die `elementId` ist unbekannt bzw. abgelaufen (Ids werden nie wiederverwendet; die Registry hält höchstens 4096 Elemente und verdrängt die am längsten unbenutzten). Ein veraltetes Element wird sofort aus der Registry entfernt.
- `Timeout`: Die Ziel-App antwortet nicht (UIA-Transaktions-Timeout 5 s oder Watchdog). Andere Apps bleiben abfragbar, auch gleichzeitig:
  Jeder Zielprozess hat einen eigenen UIA-Worker (ab S8).
- `AccessDenied`: `tree.children` auf ein Element eines Prozesses mit höherer Integritätsstufe (UIPI, z. B. „als Administrator“ gestartet); die Meldung enthält den Hinweis, den Daemon erhöht zu starten.

`system.hello` meldet ab S2 die Capabilities `picker`, `tree` und `properties`, ab S3 zusätzlich `selectors` und `highlight`, ab S4 `generator`,
ab S8 `pause` (`picker.paused`), ab S10 `screenshot` (`element.screenshot`), ab S11 `fuzzy` (Operator `~=`, `FilterOp.fuzzy`), ab S12a
`spatial` (Anker-Pseudos, `labeledby`, `selector.anchor`), ab S14 `multitech` (`tech::`-Wechsel, `attr.*`, `[key]`, Stitching, `driverStatus`;
§4, §5.3.1), ab S19 `actions` (`action.*`; `dryRun` immer, Ausführen nur mit `actionPolicy.enabled`,
§10, §11), ab S24 `treeWatch` (`tree.watch`/`tree.unwatch`/`tree.changed`, §12), ab S26 `snapshot`
(`page.snapshot`/`page.annotatedScreenshot`, §13), ab S27 `recorder` (`recorder.*`, `code.export`,
§14) und mit
`--automation uia2` außerdem `uia2`.

### 6.5 Treiberstatus (`driverStatus`)

- `system.hello.drivers` nennt nur **bereite** Treiber, `driverStatus` alle konfigurierten mit `state` (`ready` | `unavailable` |
  `disabled`) und `detail` (Grund bzw. Hinweis, Klartext). Clients zeigen `detail` an und schließen nie aus dem Text auf Logik.
- `disabled`: `drivers.<tech>.enabled: false` in `%LOCALAPPDATA%\Uix\config.json` (`uia` lässt sich nicht abschalten).
- Typische `unavailable`-Gründe: `cdp` ohne Loopback-Endpoint (§8.2), `java` ohne DLL, mit abgeschalteter Bridge oder 32-Bit-JVM
  (§8.4), `ocr` ohne installierte OCR-Sprache (§8.5.1), `web` ohne verbundene Extension-Sitzung (§8.6.1), `sap` nicht installiert, nicht
  gestartet oder Scripting aus (§8.7.7). `ready` kann einen Hinweis tragen (z. B. SAP „asks the user on first access“, `web` mit den
  verbundenen Sitzungen).
- `uix status` zeigt die Zeilen aus `driverStatus`; der Inspector zeigt sie als Chips mit `detail` (§7.9.3), `uix_tree_roots` hängt eine
  Zeile `Drivers: …` an (§7.6.5).

### 6.6 Capabilities (Überblick)

| Capability | seit | Bedeutung |
|---|---|---|
| `picker`, `tree`, `properties` | S2 | `picker.*`, `tree.*`, `element.properties/fromPoint` |
| `selectors`, `highlight` | S3 | `selector.parse/validate`, `highlight.*` |
| `generator` | S4 | `selector.generate/model/build`, Selektor im `picker.picked` |
| `pause` | S8 | `picker.paused` (`F2`) |
| `uia2` | S8 | nur bei `uix daemon --automation uia2` |
| `screenshot` | S10 | `element.screenshot` (§9) |
| `fuzzy` | S11 | `~=`, `FilterOp.fuzzy` (§5.7) |
| `spatial` | S12a | Anker-Pseudos, `labeledby`, `selector.anchor` (§5.8, §5.9) |
| `multitech` | S14 | `tech::`-Wechsel, `attr.*`, `[key]`, Stitching, `driverStatus` (§4, §5.3.1) |
| `actions` | S19 | `action.*`; `dryRun` immer, Ausführen nur mit `actionPolicy.enabled` (§10, §11) |
| `treeWatch` | S24 | `tree.watch/unwatch`, `tree.changed` (§12) |
| `snapshot` | S26 | `page.snapshot`, `page.annotatedScreenshot` (§13) |
| `recorder` | S27 | `recorder.*`, `code.export` (§14) |

Phase 6 brachte keine Capability und keine Client-Methode: `web` und `sap` erscheinen als Tech-Werte (§2.6).

### 6.7 Protokoll-Historie

Die Tabellen in §6.3/§6.4 sind der Gesamtstand. Die Änderungen der einzelnen Phasen (mit Slice) stehen hier; die DTOs der Aktionen
beschreibt §10.3, die der späteren Funktionen ihr jeweiliges Kapitel (§9.2, §12.5, §13.5, §14.5).

#### 6.7.1 Phase 2

| Änderung | Slice |
|---|---|
| Methode `element.screenshot` (`ElementScreenshotParams` → `ElementScreenshotResult`), Fehler `-32008 NotCapturable`, Capability `screenshot` | S10 |
| `FilterOp.fuzzy`, `ModelAttribute.threshold`, Diagnose `FuzzyLooksLikeRegex` (warning), Capability `fuzzy` | S11 |
| `ModelSegment.anchors`, `ModelAnchor`, `SpatialRelation`, `SegmentResult.anchors?: AnchorResult[]` mit `AnchorResult { index, text, candidates }`, Diagnosen `AmbiguousAnchor`/`AnchorNotFound`/`MissingBounds` (warning), UIA-Key `labeledby`, Capability `spatial` | S12a |
| Methode `selector.anchor { elementId, anchorElementId, contextElementId? }` → `{ anchor: ModelAnchor, unique: bool, diagnostics }` | S12a (genutzt in S12b) |

- `selector.anchor`: bestimmt die Relation des Ziels (`elementId`) zum Anker (`anchorElementId`) – die erste zutreffende in der
  Reihenfolge von §5.12, sonst `near` mit `maxDistance` = aufgerundeter Abstand, falls > 100 – und erzeugt den relativen Anker-Selektor im
  Kontext `contextElementId` (Default: Top-Level-Fenster des Ziels) nach den Regeln des Generators (eindeutig, sonst mit `:nth`).
  `unique` sagt, ob der Anker-Selektor im Kontext eindeutig ist. Ziel oder Anker ohne Rechteck bzw. offscreen → `InvalidParams` mit
  Grund; veraltete Ids → `ElementStale`.
- Jede Protokolländerung folgt Invariante 11 (DTO → `tools/SchemaExport` → Protokoll-Tabelle → Contract-Snapshots), die
  Protokoll-Tabelle in §6 wird pro Slice nachgezogen.

#### 6.7.2 Phase 3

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

#### 6.7.3 Phase 5

| Änderung | Slice |
|---|---|
| `tree.watch`, `tree.unwatch`, Notification `tree.changed`, DTOs §12.5, Capability `treeWatch` | S24 |
| Treiber `ocr` in `drivers`/`driverStatus`; `tech: "ocr"` für `element.fromPoint`/`picker.start` | S25 |
| `page.snapshot`, `page.annotatedScreenshot`, DTOs §13.5, Capability `snapshot` | S26 |
| `recorder.start/pause/resume/stop`, `code.export`, Notifications `recorder.step/stepUpdated/state`, DTOs §14.5, Capability `recorder` | S27 |

Jede Änderung folgt Invariante 11 (DTO → `tools/SchemaExport` → TS und Python → Protokoll-Tabelle in `SPEC.md` → Contract-Snapshots);
C#-Events in `UixClient` werden von Hand ergänzt.

#### 6.7.4 Phase 6

| Änderung | Slice |
|---|---|
| Tech `web` in `drivers`/`driverStatus` und `tech`-Parametern; `driverStatus.detail` nennt die Sitzungen | S28 |
| Bridge-DTOs `Uix.Protocol/Bridge` → `bridge.schema.json`, `bridge.ts` (intern, `bridgeVersion` 1) | S28 |
| Tech `web` in `ActionPolicy.techs` (erst zusammen mit der `allowedOrigins`-Pflicht und `act.*`; in S28 → `techNotAllowed`, Abgleich mit dem User 2026-12-08) | S29a |
| `allowedOrigins` gilt auch für `web` und ist dort Pflicht; Warnung `SyntheticEvents`; Bridge `dom.state` (lesend) und `act.*` | S29a |
| Tech `sap` (S30a); `sap` in `ActionPolicy.techs`, Policy `actions.sap.allowOkCode`, `ActionDenied okCodeNotAllowed`, `guarded` `saplogon.exe`/`saplgpad.exe`, Aktions-`method`s `sap.*` (S30b) | S30a/S30b |
| Konfiguration `drivers.web { enabled }`, `drivers.sap { enabled }` in `config.json` | S28/S30 |

Jede Änderung folgt Invariante 11; die Bridge-DTOs folgen denselben DTO-Regeln (Invariante 10) und `SchemaExport --check`.

### 6.8 Bridge-Protokoll (intern)

Daemon und Browser-Extension sprechen über eine eigene Pipe (`uix.v1.<sessionId>.web` bzw. `<pipe>.web`) ein internes JSON-RPC mit
eigener `bridgeVersion` (1). Es ist nicht Teil der Client-Protokoll-Tabelle, nicht im Python-Client und nicht in MCP; die DTOs liegen in
`Uix.Protocol/Bridge` und werden nach `protocol/schema/bridge.schema.json` und `src/browser-extension/src/generated/bridge.ts`
exportiert. Architektur, Framing und Rollen: §8.6.1, §8.6.2.

## 7. Clients und Oberflächen

Alle Clients sprechen nur das Protokoll (§6; Invariante 5). §7.1–§7.5 beschreiben den MCP-Server (Nummern aus `SPEC.md` v0.8
unverändert), danach CLI, Python, C# und Inspector.

### 7.1 MCP-Server: Umfang (Phase 1.5, S9)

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

### 7.2 MCP-Server: Tools (read-only plus Highlight und interaktiver Pick)

| Tool | entspricht | MCP-Standard (Protokoll) |
|---|---|---|
| `uix_tree_roots`, `uix_tree_children`, `uix_tree_ancestors` | `tree.*` | `limit` 50, höchstens 500 (1000 / 5000) |
| `uix_element_properties`, `uix_element_from_point` | `element.*` | |
| `uix_selector_validate`, `uix_selector_generate`, `uix_selector_build` | `selector.*` | `maxResults` 20, höchstens 200 (100 / 1000) |
| `uix_highlight`, `uix_highlight_clear` | `highlight.*` | |
| `uix_element_screenshot` (ab S10) | `element.screenshot` | `maxDimension` 1568, höchstens 4096 (keiner / 8192); Ergebnis `ImageContent` + Text, `structuredContent` ohne `data` (§7.4) |
| `uix_pick` | `picker.start` + wartet auf `picked`/`cancelled` | `timeoutMs` 60000 (1000–300000), danach `picker.cancel` |
| `uix_page_snapshot` (ab S26) | `page.snapshot` | `maxNodes` 150, höchstens 500 (300 / 2000); `maxChars` 8000 (12000); Ergebnis der Text, `structuredContent` ohne `text` |
| `uix_annotated_screenshot` (ab S26) | `page.annotatedScreenshot` | `maxDimension` 1568, höchstens 4096; `maxMarks` 40, höchstens 100 (50 / 200); Ergebnis `ImageContent` + Legende (`42 → e:42 button "Speichern"`), `structuredContent` ohne `data` |

Ohne `--allow-actions` sind das 14 Lese-Tools in dieser Reihenfolge (die ersten 12 byte-gleich zu Phase 3, Snapshot
`tests/Uix.Mcp.Tests/Snapshots/*.phase5.json`); die Aktions-Tools folgen nur mit Freischaltung danach (§7.5).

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

### 7.3 MCP-Server: Lebenszyklus und stdout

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

### 7.4 MCP-Server: Element-Screenshot (12. Tool, S10)

| Tool | entspricht | MCP-Standard (Protokoll) |
|---|---|---|
| `uix_element_screenshot` | `element.screenshot` | `maxDimension` 1568, höchstens 4096 (keiner / 8192) |
- Ergebnis: ein Text-Content (`Screenshot of e:42: 312x48 px PNG of the screen area x,y,w,h (physical pixels).`, ggf. `, scaled by …`
  und „Occluded: another window covers part of the element …“) **plus** ein `ImageContent` (`image/png`, base64). `structuredContent` = Protokoll-Result **ohne `data`** (sonst wäre das Bild doppelt in der Antwort).
- Annotations: `readOnlyHint: true`, `destructiveHint: false`, `openWorldHint: false`. Die Beschreibung weist darauf hin, dass der
  Bildinhalt an das Modell geht.
- Schema wie gehabt aus `ProtocolSchema.BuildInputSchema(ElementScreenshotParams)` plus Dokumentation; `NotCapturable` wird als
  `isError` mit Hinweis gemeldet („scroll the element into view / bring its window to the front“).

### 7.5 MCP-Server: Aktions-Tools (Opt-in, S22)

- **Opt-in:** `uix mcp --allow-actions --allow-process EXE…` (Allowlist Pflicht, sonst Exit 2). Ohne Flag ist `tools/list`
  byte-gleich zu Phase 3 (12 Tools, Snapshot-Test).
- Mit Flag zusätzlich: `uix_click`, `uix_type`, `uix_send_keys`, `uix_invoke`, `uix_select`, `uix_focus` (Schemas aus den Params-DTOs
  **ohne** `processScope`, das der Server selbst setzt). Annotations `readOnlyHint: false`, `destructiveHint: true`,
  `idempotentHint: false`, `openWorldHint: true`.
- Jeder Aufruf schickt `processScope` = die MCP-Allowlist mit; der Daemon bildet die Schnittmenge. Der MCP-Autostart bleibt read-only.
  Ist der Daemon read-only, liefert das Tool `isError: true` mit dem Hinweis, den User um den Start von
  `uix daemon --allow-actions … --replace` zu bitten.
- Die `instructions` bekommen nur im Opt-in-Modus einen Aktionsabschnitt (gesamt < 4096 Zeichen). Ergebnisse: eine Zeile mit Ziel,
  Modus, Methode, Wartezeit und Warnungen; nie der getippte Text.
- Ein vom Agenten mitgeschicktes `processScope` wird mit `isError` abgewiesen (nie stillschweigend ersetzt); `timeoutMs` ist 0–60000,
  Default 5000. Die sechs Tools stehen in `tools/list` nach den 12 Phase-3-Tools, die byte-gleich bleiben.

### 7.6 CLI `uix`

#### 7.6.1 Befehlsübersicht

`uix.exe` ist Daemon, CLI-Client, MCP-Server und Debug-Alias des Native Hosts in einem. Lesende Befehle starten den Daemon bei Bedarf
(immer read-only, UIA3); Aktionsbefehle nie. Gemeinsam: `--help`, `--version`; Selektoren sind ein Argument (in Anführungszeichen).

| Befehl | Zweck | Details |
|---|---|---|
| `uix daemon [--background] [--automation uia3\|uia2] [--pipe NAME] [--replace] [--exit-with PID]` | Daemon im Vordergrund (Log auf stderr) bzw. im Hintergrund | §6.1, §11.2 |
| `uix daemon --allow-actions --allow-process EXE… [--policy DATEI] [--no-hardware] [--allow-sensitive-input] [--audit-log PFAD] [--no-action-flash]` | Daemon mit freigeschalteten Aktionen | §11.2, §11.3 |
| `uix status [--pipe NAME]`, `uix stop` | Status (Version, Treiber, `actions:`-Zeile) bzw. Daemon beenden | §6.5, §7.6.3 |
| `uix pick [--json] [--tech T]` | Live-Picker (globale Hooks, schluckt den Klick, `F2` pausiert) | §3.1, §4.5 |
| `uix tree [--depth N] [--process EXE] [--root e:N] [--view control\|raw\|content] [--limit N] [--json]` | Visual Tree als Text | §6.4 |
| `uix path e:N`, `uix props e:N`, `uix at X Y [--tech T]` | Pfad, Properties, Hit-Test | §6.4 |
| `uix validate "<selector>" [--timeout MS] [--max N] [--highlight] [--json] [--pipe NAME]` | Selektor auswerten (Exit 0/2/1) | §5, §6.4 |
| `uix generate e:N [--model] [--json] [--pipe NAME]` | Selektor erzeugen (Exit 0 = eindeutig, 2 = nicht eindeutig) | §5.5 |
| `uix highlight "<selector>" \| --element e:N… \| --rect x,y,w,h… [--color] [--label] [--duration]`, `uix highlight --clear` | Highlight-Overlay | §6.4 |
| `uix screenshot <e:N\|selector> \| --rect x,y,w,h --out <datei\|-> [--padding N] [--max-dimension N] [--annotate [--max-marks N] [--ocr]] [--json] [--pipe NAME]` | Element-Screenshot bzw. Set-of-Mark | §7.6.2, §13.7 |
| `uix snapshot <e:N\|selector> [--max-nodes N] [--max-chars N] [--ocr] [--offscreen] [--json] [--pipe NAME]` | LLM-Snapshot | §13.7 |
| `uix click\|type\|send-keys\|invoke\|select\|focus …` | Aktionen (nur gegen einen freigeschalteten Daemon) | §7.6.3 |
| `uix mcp [--verbose] [--no-autostart] [--pipe NAME] [--allow-actions --allow-process EXE…]` | MCP-Server über stdio | §7.1–§7.5 |
| `uix ext install\|uninstall [--browser edge\|chrome\|chromium\|all] [--extension-id ID]`, `uix ext status [--json] [--pipe NAME]` | Native-Messaging-Host registrieren (nur HKCU) | §8.6.2.2 |
| `uix native-host` | Debug-Alias von `Uix.NativeHost.exe` | §8.6.2.1 |

Exit-Codes: 0 = Erfolg, 1 = Fehler, 2 = kein (eindeutiger) Treffer bzw. ungültige Daemon-Argumente/Policy, 3 = zweiter Daemon-Start
ohne `--replace`, 4 = Aktion verweigert (§7.6.3).

#### 7.6.2 `uix screenshot` (S10)

`uix screenshot <e:N | selector> | --rect x,y,w,h  --out <datei.png | -> [--padding N] [--max-dimension N] [--json]`
- Ein Selektor muss genau ein Element treffen (`selector.validate` mit `maxResults: 2`), sonst Exit 2 mit Trefferzahl.
- `--out -` schreibt die PNG-Bytes nach stdout; sonst erscheint eine Zeile `wrote <pfad> (WxH, rect=x,y,w,h, scale=…)`, bei Verdeckung
  zusätzlich `warning: occluded …` auf stderr. `--json` gibt das Ergebnis ohne `data`, aber mit `path` aus.
- Exit-Codes: 0 = geschrieben, 1 = Fehler, 2 = Selektor ohne eindeutigen Treffer.

#### 7.6.3 Aktionsbefehle (S22)

```
uix click     <e:N | selector> [--button left|right|middle] [--double] [--modifiers ctrl,shift] [--offset x,y]
uix type      <e:N | selector> (<text> | --text-stdin) [--append | --replace] [--secret]
uix send-keys <e:N | selector> "<keys>"
uix invoke    <e:N | selector>
uix select    <e:N | selector> [--item TEXT | --nth N] [--add]
uix focus     <e:N | selector>
   gemeinsam: [--timeout MS] [--mode auto|semantic|hardware] [--dry-run] [--json] [--pipe NAME]
   Aliasse:   --sensitive = --secret, --item-text = --item, --item-nth = --nth, --additive = --add
uix daemon --allow-actions --allow-process EXE… [--policy DATEI] [--no-hardware] [--allow-sensitive-input]
           [--audit-log PFAD] [--no-action-flash] [--replace] [--exit-with PID] [--pipe NAME]
```
- Aktionsbefehle starten **keinen** Daemon; ohne laufenden Daemon kommt die Meldung mit dem Startbefehl (Exit 1, `DaemonNotRunning`).
- Das Ziel ist `e:N`, wenn es auf `^e:\d+$` passt, sonst ein Selektor. `--text-stdin` liest den Text als UTF-8 von stdin (ein
  abschließender Zeilenumbruch wird entfernt), damit er nicht in Prozessliste oder Shell-Historie steht. `uix` liest keine Response-Files (`@datei` ist normaler Text); Text, der mit `-` beginnt, steht hinter `--`. Parserfehler von `type`/`send-keys` nennen keine Tokens. `--json` schreibt das
  `ActionResult` bzw. `{"error":{name,message,code,data}}` auf stdout; ohne `--json` stehen Fehler als eine Zeile
  `uix: NotActionable (ambiguous; 2 matches; unmet: unique) …` (plus die Treffer) auf stderr.
- Exit-Codes: 0 = ausgeführt (bzw. `dryRun` ohne Policy-Verstoß), 1 = Fehler, 2 = `NotActionable` (wie `validate` „kein eindeutiger
  Treffer“), 4 = `ActionsDisabled`/`ActionDenied`/`AccessDenied` bzw. `dryRun` mit Policy-Verstoß.
- Ausgabe: eine Zeile `clicked e:42 button "OK" (uia.invoke, waited 120 ms)`; nie der getippte Text.
- `uix status [--pipe NAME]` zeigt `actions: disabled (read-only)` bzw. `actions: enabled for A.exe, B.exe; modes semantic, hardware;
  sensitive input deny` (ab S19).

#### 7.6.4 Änderungen in Phase 2 (CLI und MCP)

- `uix screenshot` (S10, §7.6.2). `uix validate` zeigt ab S12a pro Segment auch die Anker-Zählung (`anchor 1: text[name="…"] → 1`).
- MCP: neues Tool `uix_element_screenshot` (S10, §7.4). Die Kurzreferenz der Syntax in Tool-Beschreibungen und `SelectorSyntax`-Fehlern
  lernt `~=` mit Schwellwert (S11) und die Anker-Pseudos (S12a). Die `instructions` von `initialize` bleiben < 4096 Zeichen.

#### 7.6.5 Änderungen in Phase 3 (CLI, MCP, Python)

- CLI: `uix pick --tech T`, `uix at x y --tech T`, `uix tree` zeigt `tech` bei Fremdknoten, `uix status` zeigt `driverStatus`.
- MCP und Python: nur regenerierte Typen und die neuen optionalen Argumente; Python-Enums sind tolerant (`exists`).
- MCP (S18): Die `instructions` nennen die Fremdtreiber, den Tech-Präfix im Text (`e:42 cdp:button …`), `also:` am Andockpunkt,
  `uix_element_from_point { tech }` und `tech::` in Selektoren (weiterhin < 4096 Zeichen). `uix_tree_roots` hängt eine Zeile
  `Drivers: uia ready, cdp unavailable (…), …` aus `system.hello` an; die Beschreibungen von `uix_tree_children`,
  `uix_tree_ancestors`, `uix_element_properties` und `uix_selector_generate` sind treiberneutral bzw. erklären Fremdinhalt.

### 7.7 Python-Client `uix-client` (S13)

#### 7.7.1 Paket
- Verzeichnis `python/` mit `pyproject.toml` (Build-Backend `setuptools`, nur zur Build-Zeit), Distributionsname **`uix-client`**,
  Import-Name **`uix`**, `requires-python = ">=3.11"`, **keine** Laufzeit-Abhängigkeiten, `py.typed`. Installierbar per
  `pip install ./python`. Keine Veröffentlichung auf PyPI in Phase 2.
- Layout: `src/uix/__init__.py` (öffentliche API), `_pipe.py` (Transport), `_client.py`, `_discovery.py`, `_autostart.py`,
  `errors.py`, `waiting.py`, `pytest.py` (opt-in Plugin), `_generated/protocol.py` und `_generated/methods.py` (generiert, eingecheckt,
  nie von Hand editieren); Tests unter `python/tests/`.

#### 7.7.2 Transport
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

#### 7.7.3 API und Typen
- Synchrone API: `Client.connect(autostart=True, timeout=10.0, pipe=None, client_name="uix-python")`, Kontextmanager, `close()`.
  Generierte, typisierte Methoden pro Protokollmethode (`client.selector_validate(text, *, timeout_ms=None, max_results=None, …)` →
  `SelectorValidateResult`), dazu generisch `client.call(method, params, *, timeout=None, cancel=None)`.
- Notifications: `client.on_notification(callback)` bzw. `client.notifications()` (Queue); Callbacks laufen auf dem Leser-Thread und
  müssen kurz sein (dokumentiert).
- **Typen** generiert von `tools/SchemaExport` aus `protocol/schema/*.json` (C#-Generator, kein Node): `@dataclass(frozen=True, slots=True,
  kw_only=True)` mit snake_case-Feldern, `from_dict`/`to_dict` (camelCase auf dem Wire), optionale Felder `T | None = None` (beim Senden
  weggelassen). String-Enums als `StrEnum`; **unbekannte Enum-Werte** bleiben als `str` erhalten, unbekannte Felder werden ignoriert
  (§2.2). Kopfzeile mit dem SHA-256 der Schema-Dateien wie beim TS; `--check` und Contract-Test „generiert == eingecheckt“.
  `PROTOCOL_VERSION` und die Fehlercodes kommen aus `methods.json`.
- Helfer: `ElementScreenshotResult.png_bytes()` dekodiert `data`.

#### 7.7.4 Fehler und Abbruch
- `UixError(code, message, data)` als Basis; generiert pro Fehlercode: `InvalidParamsError`, `SelectorSyntaxError` (`start`, `end`,
  `expected`), `ElementStaleError`, **`UixTimeoutError`** (kein Schatten von Pythons `TimeoutError`; `client_side: bool`),
  `AccessDeniedError`, `PickerBusyError`, `NotFoundError`, `UnsupportedTechError`, `NotCapturableError`. Dazu `RequestCancelledError`,
  `ConnectionLostError`, `DaemonNotFoundError`, `ProtocolVersionError`. Unbekannte Codes → `UixError`.
- **Abbruch:** `timeout=` (Sekunden) und `cancel=` (`threading.Event`) pro Aufruf. Läuft eines davon ab, schickt der Client
  `$/cancelRequest` und wirft **sofort** (`UixTimeoutError(client_side=True)` bzw. `RequestCancelledError`), ohne auf die Antwort zu
  warten (Lehre aus S9); eine spätere Antwort wird verworfen. Verbindungsende → alle offenen Aufrufe `ConnectionLostError`.

#### 7.7.5 Warten (`wait_for`) und pytest
- `client.wait_for(selector, *, timeout=10.0, interval=0.1, max_interval=1.0, unique=False) -> NodeSummary` pollt `selector.validate`
  (UIA-Events sind verschoben) mit wachsendem Intervall, bis es mindestens einen (bei `unique=True` genau einen) Treffer gibt, und liefert
  den ersten. `client.wait_for_gone(selector, *, timeout=10.0, …)` wartet auf 0 Treffer. Bei Ablauf: `WaitTimeoutError`
  (Unterklasse von `UixTimeoutError`) mit dem letzten Ergebnis (Trefferzahl, Kandidaten pro Segment, Diagnosen) in der Meldung.
  Syntax- und semantische Fehler werden sofort geworfen, nicht gepollt.
- `uix.pytest` (opt-in per `pytest_plugins = ["uix.pytest"]`, kein `pytest11`-Entry-Point): Fixture `uix_client` (Session-Scope,
  Autostart) und Marker-freie Helfer. pytest ist reine Dev-Abhängigkeit (MIT).
- Tests: Kern-Tests mit `unittest` (Standardbibliothek) gegen den `TestDaemon` mit Fake-Plattform (von einem .NET-Test gestartet, Pipe per
  `UIX_PIPE`) und als Desktop-Test gegen die TestApp; die Tests von `uix.pytest` laufen nur, wenn pytest installiert ist.

#### 7.7.6 Umsetzung (S13)
- **Layout** wie §7.7.1, zusätzlich `_errors_base.py` (Basis `UixError` und die Mixins für `start`/`end`/`expected` bzw. `client_side`)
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

#### 7.7.7 Aktionen im Python-Client (S22)

- Generierte Methoden `action_click`, `action_type`, … (schon ab S19) plus ergonomische Methoden `click(target, …)`,
  `type_text(target, text, …)`, `send_keys`, `invoke`, `select`, `focus`; `target` ist `e:N` oder ein Selektor (erkannt am Muster
  `^e:\d+$`) oder ein `NodeSummary`. Gemeinsame Argumente `timeout` (Sekunden, die der Daemon wartet; 0–60), `mode`, `dry_run`,
  `process_scope`, `cancel`. Die Client-Frist ist `timeout` + 5 s (ohne `timeout` 60 s + 5 s, weil der Policy-Default bis 60 s
  reichen kann), bei `type_text` zusätzlich 5 ms je Textzeichen.
- Exceptions (generiert pro Code): `ActionsDisabledError`, `ActionDeniedError`, `NotActionableError`, `ActionFailedError`; die drei
  letzten mit `reason`, `count`, `waited_ms`, `process`, `unmet`, `partial` und `matches` (`NodeSummary`) aus `error.data`. Text
  erscheint nie in Exception-Meldungen; das `repr` von `TypeParams` zeigt nur die Länge des Texts.
- `uix.pytest`: Fixture `uix_actions` (Daemon mit Aktionen auf privater Pipe, `--exit-with` = Testprozess, Allowlist aus
  `--uix-allow-process`, ohne Hardware-Input außer mit `--uix-allow-hardware`; dazu `--uix-actions-policy DATEI`, `--uix-exe PFAD`).
  Ohne `--uix-allow-process` überspringt sich das Fixture.

### 7.8 C#-Client `Uix.Client`

- `Uix.Client` (Projekt im Repository, nicht als NuGet-Paket veröffentlicht) ist der .NET-Client, den CLI, MCP-Server, Inspector und die
  Tests nutzen: `UixClient.ConnectAsync(UixClientOptions?)` mit Discovery und Autostart (read-only, §6.1), typisierte Methoden pro
  Protokollmethode (`TreeChildrenAsync`, `SelectorValidateAsync`, `ElementScreenshotAsync`, `PageSnapshotAsync`, `Action…Async`,
  `Recorder…Async`, `CodeExportAsync`, …) und `InvokeAsync<TResult>(method, params)`.
- Notifications als Events: `PickerHover`, `PickerPicked`, `PickerCancelled`, `PickerPaused`, `TreeChanged`, `RecorderStep`,
  `RecorderStepUpdated`, `RecorderStateChanged`.
- Fehler kommen einheitlich als `UixRpcException` mit `Code` (StreamJsonRpc-eigene Fehlerarten werden normalisiert), `ErrorData` und
  `ActionError` (§10.1.4); `DaemonNotRunningException`, wenn ohne Autostart kein Daemon läuft.
- Ergonomische Aktions-Überladungen für exportierten Code (S27, D16): `ClickAsync(target)`, `TypeTextAsync(target, text)`,
  `SendKeysAsync`, `InvokeAsync(target)`, `SelectAsync`, `FocusAsync` mit `ActionOptions`; `UixClientOptions.FromEnvironment()` liest
  `UIX_PIPE` (§14.6). `ScreenshotLegend` formatiert die Set-of-Mark-Legende wie Python (§13.4).

### 7.9 Inspector-GUI

- `Uix.Inspector.exe`: WPF-Shell mit WebView2 und einem React-Frontend (`src/inspector-web`, im Build nach `wwwroot/` kopiert). Die
  Shell kennt nur das Protokoll (Invariante 5) und startet den Daemon bei Bedarf read-only (`uix.exe` neben dem Inspector bzw. im
  Build-Ordner, `--daemon PATH`, `--pipe NAME`, `--no-autostart`; Log `%LOCALAPPDATA%\Uix\logs\inspector.log`). Build-CSP:
  `script-src 'self'`, `style-src 'self'`, `img-src 'self' data:`.
- Funktionen aus Phase 1: Live-Pick mit Pfad-Reveal, virtualisierter Visual Tree mit Views und Filter, Property-Panel, Highlight,
  Selektor-Editor mit Diagnosen und Validate, Attribut-Panel mit Relink (F1–F8, §3.1). Selektor-Text entsteht nur über
  `selector.build` (§5.5).
- Später hinzugekommen: Screenshot-Vorschau (§7.9.1), Fuzzy/Anker im Panel (§7.9.2), Multi-Tech (§7.9.3), „Test action“ (§7.9.4),
  „Live refresh“ (§12.6), Recorder-Ansicht (§14.7), `web`-Badge und `SyntheticEvents` (§8.6.7).
- Screenshots der Oberfläche liegen in der `README.md`.

#### 7.9.1 Screenshot-Vorschau (S10)

- Das Detail-Panel zeigt für das ausgewählte Element (Baum-Auswahl oder Pick) automatisch eine kompakte Vorschau (`maxDimension` 480,
  Anzeige per CSS höchstens so breit wie das Panel und 240 px hoch), mit „Refresh“ und dem Hinweis „Partly covered …“ bei `occluded`.
  Jede neue Auswahl bricht die laufende Aufnahme ab (`$/cancelRequest`); angezeigt wird nur das Ergebnis der aktuellen Auswahl. Nach
  einem Pick holt die Shell den Inspector nach vorn; verdeckt er dabei das Element, zeigt die Vorschau das (Hinweis, „Refresh“).
- Darstellung als `<img src="data:image/png;base64,…">`. Die Build-CSP erlaubt bereits `img-src 'self' data:`; `script-src` und
  `style-src` bleiben unverändert `'self'` (Größen nur über Attribute/CSS-Klassen, keine Inline-Styles im Markup).
- Ohne Capability `screenshot` (älterer Daemon) bleibt der Bereich ausgeblendet.

#### 7.9.2 Phase 2: Fuzzy und Anker im Selektor-Editor und Attribut-Panel

- **S10:** Screenshot-Vorschau im Detail-Panel (§7.9.1).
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

#### 7.9.3 Multi-Tech (S18)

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

#### 7.9.4 „Test action“ (S23)

- Kompakte Leiste „Test action“ unter dem Selektor-Editor: Aktion (`click`, `invoke`, `focus`, `type`, `send keys`, `select`), Ziel
  (Selektor im Editor – mit Auto-Waiting – oder das im Baum gewählte Element), Modus (`invoke`/`focus` ohne `hardware`), Wartezeit
  (`timeoutMs`, Default 5000) und die Parameter der Aktion (Maustaste/Doppelklick; Text mit `replace`/`append`, „Sensitive“ und
  „Show text“; Tasten; Auswahl per Text, Position oder „the target is the item“, „Add to the selection“).
- **Zwei getrennte Knöpfe** statt Checkbox + „Run“ (mit dem User abgestimmt, S23): „Dry run“ (immer verfügbar, auch auf einem
  read-only-Daemon, §11.7) und „Execute“ (nur bei `actionPolicy.enabled: true`, nie während eines Picks, Invariante 20). Es läuft
  höchstens eine Aktion gleichzeitig; „Cancel action“ bricht den Aufruf per `$/cancelRequest` ab (beim Warten geschieht dann nichts,
  eine schon ausgelöste Aktion wird nicht rückgängig gemacht). Die Client-Frist ist die Wartezeit + 5 s (bei `type` zusätzlich 5 ms je Textzeichen, wie in Python). Das Ziel eines Laufs steht
  beim Start fest (ein Auswahl- oder Editorwechsel ändert es nicht; das Ergebnis nennt es, ggf. mit „no longer selected“).
- Ohne Capability `actions` ausgeblendet; mit `actionPolicy.enabled: false` klarer Status „Read-only daemon“ mit dem Startbefehl
  (`uix daemon --allow-actions --allow-process <app.exe> --replace`), Execute ausgegraut mit Grund; freigeschaltet „Actions enabled for
  A.exe, B.exe · modes … · techs … · sensitive input …“. Die Fußzeile zeigt „Actions read-only/enabled“.
- Das Ergebnis zeigt den Plan (Modus, Methode), die Prüfungen als Liste, die Wartezeit, bei `dryRun` die Policy („allowed“ bzw. der
  Grund mit Hinweis), sonst `verified`/`dispatched` und die Warnungen; Fehler mit Code, Grund, Details aus `ActionErrorData`
  (`count`, `waitedMs`, `unmet`, `partial`, Treffer) und Handlungshinweis (z. B. `occluded` – „maybe the Inspector itself: move it
  aside“). „Highlight target“ markiert das aufgelöste Element.
- **Text (Invariante 19):** Das Textfeld ist standardmäßig maskiert (`type="password"`, „Sensitive“ erzwingt die Maske); der Text
  erscheint nur dort – nie in Ergebnis, Fehler, Statusleiste oder Logs. Enthielte eine Meldung ihn doch, ersetzt das Frontend ihn durch
  `<redacted N chars>`.

## 8. Treiber

Pro Treiber: Anbindung, Vokabular, Identität, Koordinaten, Thread-Modell, Diagnosen und Aktionen. Übersicht und Gemeinsamkeiten in §4.

### 8.1 UI Automation `uia`

- **Host-Treiber** über FlaUI (`AutomationBase`): UIA3 ist Standard (auch beim Autostart); `uix daemon --automation uia2` nutzt UIA2
  (Capability `uia2`, ohne Connection-/Transaktions-Timeouts – nur der Watchdog begrenzt –, ohne Events, §12.2).
- **Vokabular** §5.2: Rollen = ControlType klein, Keys `aid`, `name`, `labeledby` (§5.9), `class`, `fw`, `process`; kein Namensraum.
  Gesucht wird in der Control View (§5.5).
- **Identität:** RuntimeId – nur für die Lebensdauer eines Elements stabil, nie persistiert (§6.4 `ElementStale`).
- **Thread-Modell** (Invariante 3): ein MTA-Worker pro Zielprozess (höchstens 16 Prozess-Lanes plus Overflow-Lane), eine Desktop-Lane,
  höchstens 2 hängende Worker pro Lane, Idle-Cleanup nach 60 s; UIA-Transaktions-Timeout 5 s plus Watchdog. Eine hängende App blockiert
  weder andere Apps noch desktopweite `>>`-Suchen (§15.1). Kinder kommen per `CacheRequest` in einem Roundtrip.
- **Picker/Hit-Test:** Normalisierung auf die Control View; Inhaltselemente ohne AutomationId in klickbaren Controls werden zum Control
  hochgezogen (F1). Elevated Ziele → `AccessDenied` (UIPI).
- **Bekannte Grenzen:** UWP-Fenster gehören `ApplicationFrameHost.exe` (Generator-Regel §5.5); ein im Hintergrund gestarteter
  UWP-Rechner zeigt per UIA keinen Inhalt, bis er einmal im Vordergrund war; Chromium baut seinen UIA-Baum erst nach der ersten Anfrage;
  Win32-/WinForms-Controls über UIAs MSAA-Proxy lösen keine Struktur- oder `Name`-Events aus (Polling, §12.2).
- Snapshots über `CacheRequest` (§13.3), Events §12.2, Aktionen §8.1.1.

#### 8.1.1 UIA-Aktionen (S20)

- Semantische Aktionen laufen auf einem **eigenen MTA-Action-Worker** pro Aktion (nicht auf der Lane des Prozesses). Kehrt der Aufruf
  nicht innerhalb von 1 s zurück, antwortet der Daemon mit `dispatched: true` und `TargetBusy`; der Worker läuft bis zur Rückkehr
  weiter (höchstens 4 gleichzeitig, danach `ActionFailed driverError` mit Hinweis).
- **Probe P2:** Ein UIA `Invoke` auf einen WinForms-Button, der einen modalen Dialog öffnet, blockiert bis zum Schließen, und der ganze
  Prozess beantwortet solange **keine** UIA-Anfrage (auch nicht für den Dialog). Native Win32-Buttons (UIA-Proxy) und WPF kehren sofort
  zurück. Deshalb wählt `auto` für WinForms den MSAA-Weg bzw. Hardware (§10.2.8). `uia.msaaDefaultAction`:
  `AccessibleObjectFromWindow(hwnd, OBJID_CLIENT)` → `accDoDefaultAction(CHILDID_SELF)` auf einem eigenen STA-Thread mit Pump (kehrte im
  Probe nach ~1 s zurück, der Prozess blieb erreichbar, der Dialog per UIA bedienbar); vorher Prüfung, dass `get_accDefaultAction` nicht
  leer ist (sonst Hardware bzw. `unsupported`). Die MSAA-Aufrufe liegen im Aktions-Ausführer, nicht im Lesepfad des UIA-Treibers.
- Zustände: `IsEnabled`, `IsOffscreen`, `BoundingRectangle`, `IsKeyboardFocusable`, `HasKeyboardFocus`, `IsPassword`, unterstützte
  Patterns, `Value.IsReadOnly`, `ExpandCollapse.State` in **einem** CacheRequest (S19 für `dryRun`).
- Fehler: `E_ACCESSDENIED` → `AccessDenied`. Meldet UIA erst im Ausführer `ElementNotEnabled` bzw. `ElementNotAvailable`, kommt
  sofort `NotActionable notEnabled` bzw. `ElementStale` – der Ausführer wartet **nicht** erneut und löst nicht neu auf: Der Waiter
  hat unmittelbar davor „aktiviert“/„vorhanden“ festgestellt, und ein Retry nach begonnener Ausführung widerspräche Invariante 17.
  Vor dem Dispatch gilt unverändert §10.1 (nicht aktiviert → weiter warten, veraltetes Selektor-Ziel → in der nächsten Runde neu
  auflösen).

### 8.2 Chromium/CDP `cdp` (S15)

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

#### 8.2.1 CDP-Aktionen (S21a)

- **Zweistufige Allowlist** (Invariante 13): Die Lese-Allowlist aus §8.2 bleibt unverändert. Zusätzlich gibt es eine
  **Aktions-Stufe**, die eine Verbindung nur mit einer Freigabe (`CdpActionGrant`) nutzen darf; die Freigabe stellt nur der
  CDP-Ausführer aus, den der `ActionService` erst nach dem Guard aufruft, und ein Daemon ohne `--allow-actions` erzeugt ihn gar nicht:
  - `Input.dispatchMouseEvent`, `Input.dispatchKeyEvent`, `Input.insertText`
  - `DOM.focus`, `DOM.scrollIntoViewIfNeeded`, `DOM.resolveNode`
  - `Runtime.callFunctionOn` **nur** mit einer Funktion aus dem festen Katalog `CdpActionFunctions` (Phase 4: nur `selectOption`,
    setzt `selected` der Option bzw. hängt sie an, löst `input` und `change` mit `bubbles: true` aus) und `Runtime.releaseObject`.
- Weiterhin **nie**: `Page.navigate`, `Page.reload`, `Target.createTarget`, `Target.closeTarget`, `Browser.close`, `Overlay.*`,
  `Emulation.*`, `Input.dispatchDragEvent`, `Input.dispatchTouchEvent`, `Input.setIgnoreInputEvents`, `Input.synthesize*`,
  `Input.imeSetComposition`, freies JS (`Runtime.evaluate` bleibt nur mit festen lesenden Ausdrücken und `throwOnSideEffect: true`).
- Contract-Tests: alle CDP-Methodennamen im Code ⊂ Lese- ∪ Aktions-Stufe; Aktions-Methoden ohne Freigabe → `CdpForbiddenException`;
  verbotene Methoden auch mit Freigabe abgelehnt; der Funktionstext jedes `callFunctionOn` wortgleich aus dem Katalog; ein read-only-
  Daemon schickt gegen den Fake-Browser kein einziges Aktions-Kommando.
- Koordinaten: CSS-Pixel des Hauptframe-Viewports (Rückrechnung aus den physischen Rechtecken bzw. `DOM.getContentQuads`), Events an
  die Session der Seite (Chromium leitet in OOPIFs weiter). Die Seite muss sichtbar sein (`visible`). `DOM.getNodeForLocation` nimmt
  dagegen **Dokument**-Koordinaten (Viewport-Punkt plus Scroll-Offset des Dokuments; in OOPIFs relativ zu deren Dokument) und trifft nur
  den sichtbaren Teil (Befund 2026-12-04).
- **Freigabe (S21a):** Der CDP-Ausführer stellt pro Aktion **eine** Freigabe für die Sessions der Zielseite und ihrer OOPIFs aus und
  widerruft sie am Ende der Aktion; eine Freigabe für eine andere Session, ein anderes Browser-Endpoint oder nach dem Widerruf lehnt der
  Client vor dem Senden ab. Auch die Parameter sind begrenzt (nur `mouseMoved/Pressed/Released` mit den Tasten `left`/`middle`/
  `right` – keine `back`/`forward`, die eine Navigation auslösen könnten –, keine Wheel-/Touch-/Pen-Events;
  Editierbefehle nur `selectAll`, `moveToEndOfDocument`; Knoten nur per `backendNodeId`; Argumente von `callFunctionOn` nur Werte).
- **Ablauf:** Vor dem ersten Event nimmt der Ausführer eine eigene, frische DOM-Aufnahme (eine Navigation seit dem Warten → andere
  `loaderId` → `ElementStale`, nichts gesendet). `click`/`invoke`: ggf. `DOM.scrollIntoViewIfNeeded`, dann Hit-Test direkt vor dem
  Event (verdeckt → `NotActionable occluded`, nichts gesendet), `mouseMoved` + je Klick `mousePressed`/`mouseReleased` (`clickCount`
  1 bzw. 2, Taste, Modifier-Bitmaske, Offset). `type`: `DOM.focus` (in der Session des Elements, auch in geschlossenen Shadow Roots und
  OOPIFs), `replace` = `Ctrl+A` mit Editierbefehl `selectAll` + `Delete` (bei lesbarem, nicht sensiblem Feld geprüft, dass es leer
  ist), sonst `Ctrl+End` mit `moveToEndOfDocument`, dann `Input.insertText` und Verifikation über eine neue Aufnahme (`inputValue`
  bzw. Text eines `contenteditable`; einzeilige Felder ohne Zeilenumbrüche). Werte sensibler Felder (§11.6) speichert die Aufnahme nie
  und liest der Ausführer nie zurück (`verified` fehlt). Ist das Feld erst seit der Guard-Prüfung sensibel geworden (z. B. per Skript
  zu `type=password`), tippt der Ausführer nichts und meldet `ElementStale` (ein neuer Aufruf prüft `sensitiveInput` erneut). `sendKeys`: Modifier als eigene Tasten-Events (gedrückt in der Reihenfolge
  Ctrl, Alt, Shift, losgelassen umgekehrt), Tasten layoutunabhängig (`KeyA`, `Digit1`, …). `select`: `DOM.resolveNode` →
  `Runtime.callFunctionOn(selectOption)` → `Runtime.releaseObject`, Verifikation über `optionSelected`; deaktivierte Option →
  `NotActionable notEnabled`, fehlende → `notFound`. `focus`: `DOM.focus`, Verifikation über den Accessibility-Zustand `focused`.
- **Frist und Hänger:** Jedes Event-Kommando hat 1 s (Text: zusätzlich 1 ms je 20 Zeichen). Antwortet die Seite nach dem ersten
  gesendeten Event nicht rechtzeitig (z. B. `alert()` oder ein blockierender Handler), ist die Aktion `dispatched: true` mit
  `TargetBusy`; alles Gedrückte wird trotzdem losgelassen (ohne auf Antwort zu warten), wiederholt wird nichts. Bis die Seite wieder
  antwortet, scheitern Zugriffe auf **diese** Seite sofort mit `Timeout`; andere Seiten und Treiber sind nicht betroffen.
- **Moduswahl:** `auto` nimmt für CDP immer die Seiten-Events (nie blockierend, kein Vordergrund); `mode: hardware` (Klick, Text,
  Tasten) nutzt `SendInput` an der physischen Stelle, dann gilt `receivesEvents` zusätzlich für das Fenster unter dem Punkt.

### 8.3 MSAA/IAccessible2 `msaa` (S16)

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

#### 8.3.1 MSAA/IA2-Aktionen (S21b)

- `accDoDefaultAction` (click/invoke), `accSelect` (select mit `TAKESELECTION|TAKEFOCUS` bzw. `ADDSELECTION`; focus mit `TAKEFOCUS`,
  Methode jeweils `msaa.select`) und `put_accValue` (type, `msaa.putValue`) auf der STA-Lane des Prozesses, nur über `MsaaActionCalls`,
  die allein der `MsaaActionExecutor` erreicht (Vertragstest); die Lesepfade bleiben unverändert (Vertragstest aus S16 gilt für sie
  weiter). Zustand: `visible` (Rechteck, `INVISIBLE`/`OFFSCREEN`), `enabled` (`UNAVAILABLE`), `editable` (Rolle Text ohne `READONLY`),
  `sensitive` = `STATE_SYSTEM_PROTECTED`; der Wert eines geschützten Felds wird nie gelesen (kein Anhängen, keine Verifikation).
- Wie bei UIA: kehrt der Aufruf nicht binnen 1 s zurück → `dispatched: true` + `TargetBusy`. Der Worker der Lane wird dann
  aufgegeben und ein frischer STA-Worker übernimmt die Lane (die Elemente werden über ihren Strukturpfad neu aufgelöst); der alte gibt
  seine COM-Referenzen nach der Rückkehr auf seinem eigenen Thread frei. So bleibt derselbe Prozess erreichbar, während z. B. ein
  modaler Dialog den alten Worker blockiert. Zu viele hängende Worker → `Timeout`. Vor jeder Aktion prüft eine `WM_NULL`-Probe das
  Fenster: hängt es → `Timeout`, ist es weg → `ElementStale`. Befund (S21b): oleacc lässt `accDoDefaultAction` selbst nach ~1 s
  (App pumpt, z. B. modaler Dialog) bzw. ~3 s (UI-Thread blockiert) mit `S_OK` zurückkehren; ein modaler Dialog ergibt deshalb nicht
  zuverlässig `dispatched`, blockiert den Aufrufer aber nie.
- `E_NOTIMPL`/`DISP_E_MEMBERNOTFOUND` → `auto` nimmt Hardware (vor dem Dispatch erkannt über `get_accDefaultAction` bzw. Zustände),
  sonst `NotActionable unsupported`; meldet erst der Aufruf selbst `E_NOTIMPL`, ist nichts geschehen → `NotActionable unsupported`
  ohne Wiederholung und ohne Moduswechsel (Invariante 17).

### 8.4 Java Access Bridge `java` (S17)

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

#### 8.4.1 Java-Aktionen (S21b)

- `doAccessibleActions` (Default-Aktion), `setTextContents`, `requestFocus`, `addAccessibleSelectionFromContext`,
  `clearAccessibleSelectionFromContext` über `IJabApi` auf dem Aufruf-Thread mit 1-s-Wächter. Ein Aufruf, der länger braucht (z. B.
  weil die Aktion einen modalen Dialog öffnet), ergibt `dispatched: true` mit `TargetBusy`; die Bridge gilt bis zur Rückkehr als
  „busy“ (alle weiteren Java-Aufrufe → sofort `Timeout`, wie in S17), andere Treiber sind nicht betroffen.
- **Probe P5:** Aktionsnamen sind lokalisiert (`Klicken`); die Default-Aktion ist der erste Name aus `getAccessibleActions`, nie ein
  fester String. `doAccessibleActions` mit modalem Dialog blockiert die ganze DLL → `auto` klickt Java per Hardware (§10.2.8).
  `requestFocus` holt das Java-Fenster in den Vordergrund (Nebenwirkung, dokumentiert). `addAccessibleSelectionFromContext` meldet bei
  `JComboBox` kurz `-1`, dann den Index.
- **Umsetzung S21b:** Zustand `visible` = Zustand `showing` und nicht leeres Rechteck, `enabled`, `editable` (Text-Interface +
  `editable`), `sensitive` = Rolle `password-text` (deren Text wird nie gelesen). D2: Die Default-Aktion gilt als blockierend
  (`SemanticMayBlock`); `auto` klickt deshalb per Hardware, wenn die Policy Hardware erlaubt, und scheitert bei Verdeckung mit
  `occluded` (kein stiller Rückfall); ohne Hardware, mit `mode: semantic` oder bei `action.invoke` läuft `doAccessibleActions`.
  Auswahl: Container per `itemText`/`itemNth` (Listen leeren vorher, `JComboBox` ersetzt mit „add“), Einträge (bei `JList` meldet
  JDK 23 die Rolle `label` mit Zustand `selectable`) über ihren Container. Jede `JOBJECT64`-Referenz einer Aktion ist transient und
  wird mit der Sitzung des Jobs auf dem Aufruf-Thread genau einmal freigegeben, auch bei Fehler und Zeitüberschreitung. Texte über
  1023 Zeichen (Paketpuffer von `setTextContents`) haben keinen semantischen Weg (`auto` tippt per Hardware, `semantic` →
  `noSemanticEquivalent`); ergibt erst das Anhängen einen zu langen Text → `NotActionable unsupported`, nichts gesendet.
  Geprüft (2026-12-04, JDK 23): Während ein `JOptionPane` offen ist, scheitern Java-Aufrufe sofort mit `Timeout` bzw. Suchen melden das
  Fenster als übersprungen; UIA, CDP und MSAA arbeiten weiter; nach dem Schließen antwortet die Bridge wieder.

### 8.5 OCR `ocr` (S25)

#### 8.5.1 Engine und Sprachen
- `Windows.Media.Ocr` (rein lokal, Teil von Windows), angesprochen über eine **schmale eigene WinRT-ABI-Interop** in `Uix.Driver.Ocr`
  (D1): Interfaces als `[GeneratedComInterface]`, Aktivierung per `RoGetActivationFactory`, `HSTRING` über CsWin32, `SoftwareBitmap`
  aus einem eigenen `IBuffer`, `IAsyncOperation` per Polling von `IAsyncInfo`. Kein Windows-SDK-TFM, keine Projektion, keine
  NuGet-Abhängigkeit (dokumentierte Ausnahme von „nur CsWin32“ wie IA2). Die IIDs parametrisierter Interfaces prüft ein Contract-Test
  mit dem öffentlichen WinRT-GUID-Algorithmus.
- Sprache: `drivers.ocr.language` (BCP-47, z. B. `de-DE`), sonst die Profilsprachen (`TryCreateFromUserProfileLanguages`). Ist keine
  OCR-Sprache installiert, meldet `driverStatus` `unavailable` mit Hinweis (Windows-Einstellungen → Sprache → Texterkennung).
- `IOcrEngine` (intern) kapselt die Engine; Tests ersetzen sie durch einen Fake mit skriptbaren Ergebnissen.

#### 8.5.2 Anbindung (Opt-in)
- `ocr::` kann an **jedes UIA-Element mit Rechteck** andocken (`CanAttachTo("uia")`), nicht nur an Fenster:
  `window[name="Remote"] >> ocr::word[name="Start"]`, `window >> pane[aid="Canvas"] > ocr::line[name~="Summe"]`. Die Einstiegswurzel
  (`region`) deckt den sichtbaren Teil des Host-Rechtecks ab.
- **Kein Claim, kein Stitching:** OCR erscheint nicht von selbst im Baum, im Picker-Hover oder in `element.fromPoint` ohne `tech`
  (`CanClaimPrimary = false`, Claim `none`). Explizit: `ocr::` in Selektoren, `element.fromPoint { tech: "ocr" }`,
  `picker.start { tech: "ocr" }`, „Inspect with OCR“ (nur für Knoten mit Rechteck), `includeOcr` in S26.
- Der Treiber lädt erst beim ersten expliziten Gebrauch; vorher keine Mehrlast. Einzige Ausnahme (mit dem User abgestimmt, S25):
  eine einmalige Sprach-Probe beim Daemon-Start auf einem kurzlebigen Thread für `driverStatus`/`uix status` (ohne konfigurierte
  Sprache einmal `TryCreateFromUserProfileLanguages`, Engine sofort freigegeben); Worker, Aufnahmen und Erkennung erst bei Bedarf.

#### 8.5.3 Vokabular und Identität
- Rollen: `region` (Einstiegswurzel, Name leer), `line` (Name = Zeilentext), `word` (Name = Wort). `word`-Knoten sind Kinder ihrer
  `line`, `line`-Knoten Kinder der `region`; Dokumentreihenfolge = Lesereihenfolge der Engine.
- Keys: `name`; `fw` = `ocr`. Keine `aid`/`class`. Properties im Inspector: `Text`, `Language`, `BoundingRectangle`, `Line`.
- Identität: Host-Identität + quantisiertes Rechteck (4 px) + Text-Hash. Ein Element gilt als **veraltet**, wenn eine frische Erkennung
  im Host kein Wort/keine Zeile mit gleichem Text an derselben Stelle (± 3 px) findet.

#### 8.5.4 Aufnahme, Cache, DPI und Sichtbarkeit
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

#### 8.5.5 Selektoren und Generator
- `~=`, ` i`, Anker (`:right-of(…)` usw.) und `:nth` wirken unverändert (Core). Fuzzy ist der empfohlene Vergleich für OCR-Text.
- Generator-Profil `ocr`: Ziel `word` bzw. `line` mit `name~="…"` (Schwellwert 0.8); bei Mehrdeutigkeit zuerst Anker auf ein
  benachbartes eindeutiges Wort, dann `:nth`. Der Host-Teil kommt aus dem UIA-Generator.

#### 8.5.6 Aktionen und Guard
- OCR-Elemente haben **keinen semantischen Weg**: `click` und `focus` laufen über Hardware (Klick in die Mitte des Rechtecks bzw. an
  `offset`), `auto` plant Hardware. `type`, `select` und `invoke` ergeben `NotActionable` (`noSemanticEquivalent` bzw. `notEditable`) –
  OCR kann nie wissen, ob ein Feld sensibel ist.
- Prüfungen vor dem Batch: frische Erkennung im Host (Wort noch da, Rechteck stabil), Hit-Test per `WindowFromPoint` (Top-Level-Fenster
  des Hosts), dazu alle Hardware-Regeln aus §10.2.9.
- Zielprozess für den Guard: Prozess des Top-Level-Fensters des Hosts. Policy `techs` kennt `ocr` (Default „alle“ schließt es ein).
- **Neu `guarded`** (§11.5, umgesetzt in S25 mit Contract-Test): `mstsc.exe`, `msrdc.exe`, `vmconnect.exe` – Eingaben dort
  wirken auf einem anderen Rechner.

#### 8.5.7 Konfiguration, Status, CLI
- `config.json`: `{"drivers":{"ocr":{"enabled":true,"language":null,"upscale":"auto","cacheMs":500}}}`.
- `uix status` zeigt `ocr` mit Sprache bzw. Grund; `uix at x y --tech ocr`; `uix validate "… >> ocr::word[…]"`.

### 8.6 Browser-Extension `web` (Phase 6)

#### 8.6.1 Architektur Extension ↔ Native Host ↔ Daemon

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

#### 8.6.2 Native Messaging

##### 8.6.2.1 Host und Framing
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

##### 8.6.2.2 Installation (`uix ext`)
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

##### 8.6.2.3 Extension-ID und Pinning
- Das Produktions-Manifest trägt einen festen öffentlichen Schlüssel (`key`) → feste ID; `allowed_origins` enthält nur sie (plus IDs,
  die der User bei `install` ausdrücklich angibt, z. B. für einen eigenen Build). Der Host vergleicht das Origin-Argument zusätzlich.
- Der Test-Build (§17.4) hat einen **anderen** Schlüssel, damit Test- und Produktions-ID nie verwechselt werden.
- Kein `externally_connectable`, kein `onMessageExternal`, keine `web_accessible_resources`: Webseiten und andere Extensions erreichen
  weder Service Worker noch Native Port.

#### 8.6.3 Extension (Manifest V3)

##### 8.6.3.1 Manifest und Berechtigungen
- `manifest_version: 3`, `minimum_chrome_version` 120 (P-W1: Playwright-Chromium 149/153, Edge 139), Service Worker als ES-Modul.
- `permissions`: `nativeMessaging`, `scripting`, `tabs`, `webNavigation`, `storage`, `alarms`. **Nicht:** `debugger`, `management`,
  `cookies`, `downloads`, `webRequest`, `history`, `clipboard*`, `<all_urls>` als feste Host-Berechtigung.
- **Host-Berechtigungen (E5):** `optional_host_permissions: ["<all_urls>"]`. Der User gewährt im Popup der Extension „diese Site“ oder
  „alle Sites“ (Widerruf jederzeit). Ohne Freigabe liest die Extension eine Seite nicht; das Ergebnis nennt den Grund als Hinweis
  `PartialResult` („no site access granted to the Uix extension“, §8.6.3.3).
- Popup: Verbindungsstatus (Daemon verbunden/nicht), Freigaben, Version. Keine Konfiguration von Uix-Funktionen.

##### 8.6.3.2 Service Worker und Lebensdauer
- Beim Start (`onStartup`, `onInstalled`, jedem Aufwachen) und bei einem Disconnect: `connectNative` mit Backoff (0,5 s … 30 s);
  `chrome.alarms` (0,5 min, die kleinste Periode) als Sicherheitsnetz. Ein offener Native-Port hält den Service Worker am Leben
  (P-W3: 6 min ohne Aktivität). Ein gestoppter Service Worker startet nur durch ein Ereignis neu; deshalb registriert er Listener für
  `tabs.onCreated/onUpdated/onActivated/onRemoved` und `webNavigation.onCommitted` (Aufwachen nach ~60 ms), sonst weckt ihn der Alarm.
- Der Service Worker hält keinen Zustand, der einen Neustart nicht übersteht, außer `profileId` (zufällig, `storage.local`).
  Element-Tabellen liegen in den Content-Scripts; nach einem Neustart des Service Workers bleiben sie gültig, solange das Dokument lebt.

##### 8.6.3.3 Content-Scripts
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

##### 8.6.3.4 Build
- `src/browser-extension`: TypeScript `strict`, kein `any`, gebaut mit Vite (Service Worker als ES-Modul, Content-Script als IIFE).
  Dev-Abhängigkeit `@types/chrome` (MIT, freigegeben). Ausgabe `artifacts/browser-extension/prod` und `…/test`.
- `dotnet build` baut die Extension mit (inkrementell, `-p:SkipBrowserExtension=true` überspringt). Bridge-Typen nur aus
  `src/generated/` (generiert, nie von Hand editieren).
- **Test-Build** (`npm run build:test`): eigene ID, Host-Berechtigung für die Origins des `WebTestServer` und statt `connectNative` ein
  WebSocket zu einer Loopback-Test-Bridge (§17.4). Das Produktions-Bundle enthält **kein** WebSocket und keine feste Host-Berechtigung
  (Contract-Test über das gebaute Bundle).

#### 8.6.4 Treiber `web::` (`Uix.Driver.Web`)

##### 8.6.4.1 Name, Vokabular, Bäume (E2)
- Tech `web`, **Vokabular identisch zu `cdp::`** (§8.2): Rolle = Tag-Name klein, `shadow-root`, Einstiegswurzel `#document`
  (Rolle `document`, Identität = Tab), Frame-Dokumente `document`; Keys `name`, `text`, `axrole`, `frame`, Namensraum `attr`;
  `NodeSummary`: `aid` = `attr.id`, `class` = `attr.class`, `fw` = `dom`. Gleiche Bäume (`control`/`content` ohne `head`, `script`,
  `style`, `template`; `raw` mit Text- und Kommentarknoten). Ein Selektor unterscheidet sich von seiner CDP-Fassung nur im Präfix.
- **`name`:** Die Extension hat keine Accessibility-API. `name` ist eine dokumentierte Näherung von accname-1.2 (in dieser Reihenfolge:
  `aria-labelledby`, `aria-label`, eingebettete Steuerelemente nicht, `label[for]`/umschließendes `label`, `alt`, `title` bei Bildern,
  Textinhalt für Rollen mit Namen aus dem Inhalt, `placeholder`, `title`); `axrole` = implizite ARIA-Rolle nach html-aam (Teilmenge) bzw.
  `role`. Paritätstest gegen die echten CDP-AX-Werte auf der Web-TestApp (AK-W3).
- Generator-Profil wie CDP: `attr.data-testid`, `attr.data-test`, `attr.data-qa`, `attr.id`, `name`, `attr.name`, `attr.aria-label`,
  `text`, `attr.href`; flüchtige Werte meiden.

##### 8.6.4.2 Claims, Vorrang und Koexistenz mit CDP
- `web` beansprucht das äußerste Fenster eines Browser-Prozesses über einem Render-Widget (wie CDP, §4.2), wenn eine
  Web-Sitzung dieses Prozesses besteht: `supplement` mit Stitching, Picker ohne `tech` zeigt weiter UIA.
- **Stitching-Reihenfolge `java → cdp → web` (E2):** Beanspruchen `cdp` und `web` dasselbe Fenster, stitcht nur `cdp`; `web` steht in
  `alternateTechs` und bleibt über `web::`, `element.fromPoint { tech: "web" }`, „Inspect with web“ und `picker.start { tech }` erreichbar.
- Invariante 12 gilt unverändert: Selektoren ohne Präfix sind reines UIA. Erlaubter Wechsel: `uia → web` (`CanAttachTo("uia")`).
- Generator-Alternative (§5.14.2, S18) wird verallgemeinert: Für UIA-Elemente in Chromium-Inhalt bietet `selector.generate`
  die Variante des stitchenden Web-Treibers (`cdp` oder sonst `web`) an erster Stelle der Alternativen an.

##### 8.6.4.3 Thread-Modell und Fehler
- Async I/O ohne eigenen Thread (wie CDP): ein Kanal pro Sitzung, Frist 2 s pro Bridge-Kommando (Hit-Test 250 ms). Läuft ein Kommando
  ab, gilt nur die betroffene **Seite** als hängend (weitere Kommandos an sie → sofort `Timeout`, bis sie wieder antwortet); andere
  Seiten, Sitzungen und Treiber sind nicht betroffen. In Suchen → übersprungen, `PartialResult`.
- DOM-Aufnahmen pro Dokument mit Höchstalter 300 ms und Refresh-ahead für Hit-Tests (wie CDP, §15.3).

#### 8.6.5 Koordinaten (E4)

- Die Extension meldet Rechtecke in **CSS-Pixeln relativ zum Viewport ihres Frames** plus Metriken (`devicePixelRatio`,
  `visualViewport.offsetLeft/Top/scale`, `innerWidth/Height`). Den **Viewport-Ursprung** liefert nie die Extension (`screenX`/
  `outerHeight` kennen Sidebars, vertikale Tabs und Split Screen nicht), sondern der Daemon: Client-Bereich des Render-Widgets bzw.
  UIA-Dokument (`aid=RootWebArea`), wiederverwendet aus S15.
- `physisch = Viewport-Ursprung + (CSS-Rechteck + Frame-Versatz − visualViewport-Offset) · visualViewport.scale · devicePixelRatio`,
  nach außen gerundet; `devicePixelRatio` (DPI × Zoom) pro Aufnahme frisch. Frame-Versatz: Content-Box des besitzenden `iframe` im
  Eltern-Frame, rekursiv (auch OOPIF, Verknüpfung per Handshake, §8.6.3.3).
- **Tab ↔ Viewport (P-W4):** wie bei CDP über die Render-Widgets des Browser-Prozesses (`PageWindowMapper`, S15): Die Skalierung eines
  Chromium-Fensters ist physische Breite des Fensters / `chrome.windows`-Breite (DIP), der Viewport eines aktiven Tabs
  `Tab.width/height · Skalierung`; Gleichstände über die Fenster-Bounds. Kein UIA-Aufruf im Web-Treiber (UIA-Dokument `Name` = Titel,
  `Value` = URL bleibt eine dokumentierte Alternative). Nicht sichtbare Tabs docken am Fenster an, sind `isOffscreen` ohne Rechteck.
- CSS-Transforms an iFrames und Pinch-Zoom: best effort (wie CDP).

#### 8.6.6 `web::`-Aktionen (S29a)

| Aktion | semantisch (Content-Script, isolierte Welt) | Hardware |
|---|---|---|
| click / invoke | Pointer- und Maus-Sequenz (`pointerdown`, `mousedown`, Fokus, `pointerup`, `mouseup`, `click`; `composed: true`) an der Elementmitte bzw. `offset` | `SendInput` (§10.2.9) |
| type | Fokus → Auswahl → `insertText`-Editierbefehl, Fallback nativer Value-Setter + `input`/`change` (P-W5) | Fokus-Klick + Tippen |
| sendKeys | – (synthetische Tasten tippen nicht und lösen keine Default-Aktionen aus) → `auto` = Hardware, `semantic` = `noSemanticEquivalent` | ✔ |
| select | Katalogfunktion `selectOption` (wie CDP: `selected`, `input`/`change`) | – (natives Dropdown nie per Hardware) |
| focus | `focus({ preventScroll: true })` | – |
- Synthetische Events sind `isTrusted: false` und erzeugen keine User-Aktivierung (Popups, Datei-Dialog, Zwischenablage, Vollbild
  scheitern): jedes semantische Ergebnis trägt die Warnung `SyntheticEvents`; `mode: hardware` ist der Weg für echte Events.
- Prüfungen wie CDP (`visible`, `enabled`, `editable`, `receivesEvents` über `elementsFromPoint` mit Shadow- und Frame-Abstieg,
  `sensitive`); Frist 1 s pro Kommando → `dispatched` + `TargetBusy`; kein Retry (Invariante 17).

#### 8.6.7 Integration (S29b)

- `page.snapshot`/`page.annotatedScreenshot`: `web` wie `cdp` im gestitchten Teilbaum (bzw. ab einer `web`-Wurzel); interaktive Rollen
  wie CDP; Werte sensibler Felder nie.
- Recorder: Ziel über den Router; für Web-Inhalt wird die eindeutige Variante des stitchenden Web-Treibers bevorzugt (`data-testid`
  zuerst), `preferTech: "web"` möglich; Feldwerte nur nicht sensibler Felder.
- Inspector: Treiberstatus (`web – ready (Edge 139, Profil …)`), Badge `web`, „Inspect with web“, „Pick driver“, „Test action“
  (tech-neutral). CLI: `uix status` mit Sitzungen, `uix at … --tech web`, `uix ext …`. Python: keine API-Änderung (offene Strings).
  MCP: Baseline unverändert (§2.6).

### 8.7 SAP GUI Scripting `sap` (S30)

#### 8.7.1 COM-Anbindung (Clean-Room, E9)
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

#### 8.7.2 Nur explizit
- Das erste Anbinden kann in SAP GUI einen Hinweis-Dialog auslösen („ein Skript greift zu“). Deshalb läuft COM **nur** für
  `sap::`-Segmente, `element.fromPoint { tech: "sap" }`, `picker.start { tech: "sap" }` und „Inspect with sap“ (wie OCR, Invariante 22).
- Claims nur über Fensterklasse und Prozess (`saplogon.exe`, `saplgpad.exe`), **ohne COM**: `supplement` **ohne Stitching**, `sap` in
  `alternateTechs`. Zähler-Test: ohne explizite Nutzung kein einziger COM-Aufruf.

#### 8.7.3 Threading
- `WorkerPool<SapContext>` mit einer STA-Lane pro SAP-Prozess und Message-Pump (wie MSAA); vor jedem Aufruf `WM_NULL`-Probe des
  Fensters und `session.Busy` (busy → sofort `Timeout` bzw. in Suchen übersprungen, `PartialResult`: „SAP session busy (server round
  trip)“). Watchdog 5 s (Suchen 15 s, Hit-Test 1 s); ein hängender SAP-Prozess blockiert keinen anderen Treiber.
- COM-Referenzen gehören der Lane und werden nur dort freigegeben (Invariante 15).

#### 8.7.4 Vokabular und Identität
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

#### 8.7.5 Tabellen und Grids
- `table-control` und `grid-view` haben virtuelle Kinder `row` (Key `row`) und `cell` (Keys `row`, `column` = technischer
  Spaltenname, `text` = Zellwert). Gelesen werden nur geladene bzw. sichtbare Zeilen; Scrollen wäre eine Zustandsänderung und ist im
  Lesemodus tabu. Nicht geladene Zeilen sind `offscreen` mit Diagnose.

#### 8.7.6 Sensible Felder
- `password-field` (`GuiPasswordField`) ist sensibel: `Text` wird nie gelesen (Snapshot, Properties, Recorder, Verifikation).

#### 8.7.7 Diagnosen (`driverStatus`, ohne COM)
| Lage | Erkennung | `driverStatus` |
|---|---|---|
| SAP GUI nicht installiert | keine ProgID/App Paths | `unavailable` „SAP GUI for Windows is not installed“ |
| installiert, nicht gestartet | kein `saplogon`/`saplgpad`-Prozess | `unavailable` „SAP Logon is not running“ |
| Client-Scripting aus | `HKCU\Software\SAP\SAPGUI Front\SAP Frontend Server\Security` `UserScripting = 0` | `unavailable` mit Hinweis auf die SAP-GUI-Optionen |
| Warnungen an | `WarnOnAttach`/`WarnOnConnection` | `ready` + Hinweis „SAP GUI asks the user on first access“ |
| Server-Scripting aus | erst beim Anbinden: `GuiConnection.DisabledByServer` | pro Verbindung übersprungen: `PartialResult` mit Hinweis auf `sapgui/user_scripting` (vorhandener, nicht lesbarer Inhalt wie bei `web` §8.6.3.3; `NoForeignContent` nur ohne jeden SAP-Inhalt) |
| Sitzung busy | `session.Busy` | `Timeout`/`PartialResult` |

#### 8.7.8 Aktionen (S30b)
- `sap` steht in `ActionPolicy.techs` (Default „alle Treiber“ enthält es). `saplogon.exe`, `saplgpad.exe` und `sapgui.exe` (per
  Verknüpfung/Kommandozeile gestartete Sitzungen) sind **`guarded`** (nur mit `!` in der Allowlist, §11.5). `type`/`sendKeys` in ein `okcode-field` (eine Kommandozeile für Transaktionen) zusätzlich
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

## 9. Element-Screenshots (S10)

CLI: §7.6.2, MCP: §7.4, Inspector: §7.9.1; Set-of-Mark auf derselben Aufnahme: §13.4.

### 9.1 Aufnahme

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

### 9.2 Protokoll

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

## 10. Aktionen und Auto-Waiting

Aktionen gibt es nur auf einem freigeschalteten Daemon (Default-Deny, §11.2); `dryRun` geht immer (§11.7). Die Umsetzung pro Treiber
steht in §8.1.1, §8.2.1, §8.3.1, §8.4.1, §8.5.6, §8.6.6 und §8.7.8.

### 10.1 Auto-Waiting

#### 10.1.1 Ablauf
```
auflösen (count == 1) → Prüfungen (§10.1.2) → [scrollIntoView] → stabil → Guard 4–10 → Flash → ausführen → verifizieren
```
- **Ziel:** genau eines von `elementId` oder `selector`. Nur ein Selektor kann auf das Erscheinen warten; eine veraltete `elementId`
  ergibt sofort `ElementStale` (Ids sind an die Identität gebunden).
- Der Selektor wird pro Poll vollständig ausgewertet (wie `selector.validate` mit `StopAfter = 2`); syntaktische und semantische
  Fehler kommen sofort (`SelectorSyntax` bzw. `NotActionable` mit Grund `invalidSelector` und den Diagnosen).
- Gewartet wird **nur vor** dem Dispatch. Nach dem Dispatch gibt es keinen Retry und keinen Moduswechsel (Invariante 17).

#### 10.1.2 Prüfungen pro Aktion und Modus
| Prüfung | Bedeutung | click hw | click sem | type | sendKeys | invoke | select | focus |
|---|---|---|---|---|---|---|---|---|
| `unique` | genau ein Treffer | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ |
| `visible` | Rechteck nicht leer, `!isOffscreen`, schneidet den virtuellen Bildschirm (nach `scrollIntoView`) | ✔ | ✔ | ✔ | ✔ | – | – | – |
| `enabled` | Treiber meldet aktiviert | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ |
| `editable` | Eingabe möglich (UIA `Value` nicht `IsReadOnly` bzw. Textfeld/Dokument; CDP `input`/`textarea`/`contenteditable` ohne `readonly`; MSAA ohne `STATE_SYSTEM_READONLY`; Java `editable`) | – | – | ✔ | – | – | – | – |
| `stable` | zwei gleiche Rechtecke im Abstand ≥ 50 ms | ✔ | – | hw | hw | – | – | – |
| `receivesEvents` | an der Klickstelle liegt das Ziel oder ein Nachfahre (Hit-Test über den Router) und das Fenster unter dem Punkt gehört dem Zielprozess (`WindowFromPoint`, Kindfenster anderer Prozesse im Fenster des Ziels zählen nicht als Verdeckung, wie S10) | ✔ | CDP | – | – | – | – | – |
| `supported` | die Aktion ist für das Element im gewählten Modus möglich (Pattern vorhanden, Container mit Items, …) | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ | ✔ |

- `visible` bei semantischem `invoke`/`select`/`focus` wird nicht verlangt (viele Frameworks führen Patterns auch an nicht sichtbaren
  Elementen aus); `scrollIntoView` wird trotzdem versucht, wenn das Element es unterstützt (nicht bei `dryRun`).
- `stable` und `receivesEvents` gelten nur für Hardware-Pfade (bei CDP-semantischen Klicks `receivesEvents` über
  `DOM.getNodeForLocation`, das Elemente mit `pointer-events: none` wie ein echter Klick überspringt). Ein CDP-`invoke` ist ein Klick
  (§10.2.5) und braucht deshalb wie dieser `visible` und `receivesEvents`.
- Mit `mode: auto` werden die Prüfungen des geplanten Modus verwendet (§10.2.8).

#### 10.1.3 Zeitverhalten
- `timeoutMs` (Default aus der Policy, sonst 5000; 0–60000). `0` = genau eine Prüfrunde ohne Warten.
- Poll-Intervalle 50, 100, 250, 250 … ms; jede Runde bekommt höchstens die Restzeit (Treiberaufrufe mit dem verketteten Token).
- **Mehrdeutigkeit:** Sind 500 ms lang durchgehend mehrere Treffer da, endet das Warten sofort mit `NotActionable ambiguous`
  (`count`, die ersten 5 Treffer als `NodeSummary`). Kurzzeitige Doppelungen (z. B. Animation alt/neu) werden abgewartet.
- `$/cancelRequest` bzw. Verbindungsende bricht das Warten sofort ab (≤ 100 ms), ohne dass etwas ausgeführt wurde. Nach dem Dispatch
  bricht ein Abbruch nur noch ausstehende Teile ab (z. B. weitere Häppchen von `type`), Ergebnis `ActionFailed cancelled` mit
  `partial: true`.
- Eine hängende Ziel-App führt wie bisher zu `Timeout` (-32003), nicht zu `NotActionable` – auch wenn frühere Runden schon einen
  anderen Grund hatten (Ausnahme: nur ein Rest unter 1 s am Ende der Wartezeit lief ab; dann bleibt der letzte Grund).
- **Teilergebnis:** Überspringt die Suche hängende Teile des Baums (`PartialResult`), beweisen weniger als zwei Treffer keine
  Eindeutigkeit; die Runde zählt als nicht aufgelöst, und endet das Warten so, ist das `Timeout`.
- Ein Selektor-Ziel, das zwischen Auflösen und Prüfen verschwindet, wird in der nächsten Runde neu aufgelöst (kein `ElementStale`;
  das gilt nur für `elementId`).

#### 10.1.4 Fehlercodes
| Code | Name | `data.reason` |
|---|---|---|
| -32009 | `ActionsDisabled` | – (Meldung nennt den Startbefehl `uix daemon --allow-actions --allow-process <exe> --replace`) |
| -32010 | `ActionDenied` | `notAllowlisted`, `protectedProcess`, `clientIntegrity`, `sensitiveTarget`, `modeNotAllowed`, `techNotAllowed`, `originNotAllowed`, `okCodeNotAllowed` (ab S30b), `blockedChord` |
| -32011 | `NotActionable` | `notFound`, `ambiguous`, `notVisible`, `notEnabled`, `notEditable`, `notStable`, `occluded`, `noSemanticEquivalent`, `unsupported`, `invalidSelector` |
| -32012 | `ActionFailed` | `foregroundDenied`, `userInput`, `desktopLocked`, `pickerActive`, `driverError`, `cancelled`, `verifyFailed` (nur wo ausdrücklich verlangt) |

`data` ist ein flaches DTO `ActionErrorData { reason, count?, waitedMs?, process?, unmet?: string[], partial?: bool, matches?:
NodeSummary[] }`. Bestehende Codes: `ElementStale` (veraltete `elementId`), `Timeout` (Ziel-App hängt), `AccessDenied` (UIPI),
`PickerBusy` (Hardware-Aktion während eines Picks), `InvalidParams`, `SelectorSyntax`.

### 10.2 Aktionen

#### 10.2.1 Ziel und gemeinsame Parameter
Jede Params-Klasse wiederholt die gemeinsamen Felder (flache DTOs, keine Basisklasse auf dem Wire):
`elementId?` | `selector?` (genau eins), `timeoutMs?`, `mode?: ActionMode = "auto"`, `dryRun? = false`, `processScope?: string[]`.

Ergebnis aller Aktionen:
```
ActionResult { executed: bool, dryRun: bool, target: NodeSummary, mode: ActionMode, method: string, waitedMs: int,
               checks: ActionCheck[], verified?: bool, dispatched?: bool, policy?: string, warnings: string[] }
ActionCheck  { name: string, passed: bool, detail?: string }
```
- `mode` ist der tatsächlich gewählte (bei `auto` aufgelöst), `method` die konkrete Umsetzung (`uia.invoke`, `uia.toggle`,
  `uia.selectionItem`, `uia.expandCollapse`, `uia.legacyDefaultAction`, `uia.msaaDefaultAction`, `uia.setValue`, `uia.setFocus`, `sendInput.click`,
  `sendInput.unicode`, `sendInput.keys`, `cdp.input` (Maus- und Tastatur-Events: `click`, `invoke`, `sendKeys`), `cdp.insertText`,
  `cdp.selectOption`, `cdp.focus`, `msaa.doDefaultAction`, `msaa.select`,
  `msaa.putValue`, `java.doAction`, `java.setText`, `java.select`, `java.requestFocus`).
- `dispatched: true`: Die Aktion wurde ausgelöst, ihr Aufruf kehrte aber nicht innerhalb von 1 s zurück (z. B. weil sie einen
  modalen Dialog öffnet, §8). Das ist **kein** Fehler; `warnings` enthält `TargetBusy` (der Zielprozess ist per UIA bzw. – bei
  Java – die ganze Access Bridge bis zum Ende der Aktion womöglich nicht erreichbar, Probe P2).
- `verified`: Ergebnis einer Nachprüfung, wo sie möglich ist (`type`: Wert gleich dem erwarteten; `select`: Item ausgewählt; `focus`:
  Element fokussiert). Fehlt, wenn nicht prüfbar (z. B. Passwortfeld). Eine fehlgeschlagene Verifikation ist eine Warnung
  (`VerifyMismatch`), kein Fehler.

#### 10.2.2 `action.click`
`ClickParams + button?: MouseButton = "left", clickCount?: int = 1 (1–2), modifiers?: string[] ("ctrl" | "shift" | "alt"),
offset?: Point (physische Pixel relativ zur linken oberen Ecke des Elements; Default: Mitte)`.
- **semantisch** (nur Links, einfach, ohne `modifiers`/`offset`): UIA in der Reihenfolge `Invoke` → `Toggle` → `SelectionItem.Select`
  → `ExpandCollapse` (umschalten) → `LegacyIAccessible.DoDefaultAction`; MSAA `accDoDefaultAction`; Java Default-Aktion; CDP Maus-
  Events im Seitenkontext (`Input.dispatchMouseEvent`, ohne OS-Maus).
- **hardware:** `SendInput` an der Klickstelle (§10.2.9).
- Rechts-, Mittel- und Doppelklick sowie `modifiers`/`offset` gibt es nur per Hardware bzw. CDP-Input.

#### 10.2.3 `action.type`
`TypeParams + text: string (1–65536 UTF-16-Einheiten), replace?: bool = true, sensitive?: bool = false`.
- `replace: true` ersetzt den Inhalt: semantisch `Value.SetValue(text)` (UIA), `put_accValue` (MSAA), `setTextContents` (Java),
  CDP `DOM.focus` + `Input.dispatchKeyEvent` mit dem Kommando `selectAll` + `Delete` + `Input.insertText`; Hardware: Fokus, `Ctrl+A`,
  `Delete`, danach Tippen. Ist der Wert lesbar, wird nach dem Leeren auf leer geprüft (sonst `ActionFailed driverError`).
- `replace: false` hängt an: Hardware `Ctrl+End` und Tippen; semantisch nur bei lesbarem, nicht sensiblem Wert (`aktueller Wert +
  text`), sonst ist der semantische Weg nicht möglich (`auto` → Hardware).
- Hardware-Tippen: `KEYEVENTF_UNICODE` pro UTF-16-Einheit (Surrogatpaare als zwei Einheiten), `\n` als `Enter`, `\t` als `Tab`;
  in Häppchen von höchstens 32 Zeichen mit Prüfung von Vordergrund und Nutzereingabe dazwischen.
- `verified` aus dem neu gelesenen Wert (nicht bei sensiblen Zielen).

#### 10.2.4 `action.sendKeys`
`SendKeysParams + keys: string (≤ 256 Zeichen)`. Das Ziel wird fokussiert; die Tasten gehen per Hardware an das Vordergrundfenster,
das zum Zielprozess gehören muss (bei CDP per `Input.dispatchKeyEvent` an die Seite).
```
keys     := chord (ws+ chord)*
chord    := (modifier '+')* key ['*' count]      ; count 1–50, z. B. Tab*3
modifier := 'Ctrl' | 'Control' | 'Shift' | 'Alt'  ; ohne Groß-/Kleinschreibung
key      := named | letter | digit
named    := 'Enter' | 'Tab' | 'Esc' | 'Escape' | 'Space' | 'Backspace' | 'Delete' | 'Del' | 'Insert' | 'Ins'
          | 'Home' | 'End' | 'PageUp' | 'PageDown' | 'Up' | 'Down' | 'Left' | 'Right'
          | 'F1' … 'F24' | 'Apps' | 'Plus' | 'Minus' | 'Comma' | 'Period'
letter   := [A-Za-z]        ; → VK_A … VK_Z (layoutunabhängig)
digit    := [0-9]           ; → VK_0 … VK_9
```
- Satzzeichen und Text gehen über `action.type`. Ein Modifier ohne Taste (`Ctrl`) ist ein Fehler.
- **Gesperrt** (`ActionDenied blockedChord`): jede Win-Taste (`Win`, `LWin`, `RWin` sind keine gültigen Modifier und ergeben einen
  Syntaxfehler mit Hinweis), `Ctrl+Esc`, `Alt+Tab`, `Alt+Shift+Tab`, `Alt+Esc`, `Ctrl+Shift+Esc`, jeder Chord mit `Ctrl+Alt`. Nicht in
  der Grammatik und damit nie sendbar: `PrintScreen`, `Pause`, Launch-, Browser-, Medien- und Lautstärketasten, `CapsLock`, `NumLock`,
  `ScrollLock`. Grund: Diese wirken auf die Shell oder andere Apps und würden die Prozess-Allowlist umgehen.
- Syntaxfehler → `InvalidParams` mit Position (`data` wie `SelectorSyntax`: `start`, `end`, `expected`). Der Parser liegt in
  `Uix.Core` (`KeyChordParser`), die Abbildung auf virtuelle Tasten in `Uix.Platform.Windows`.
- Jede gedrückte Taste wird wieder losgelassen, auch bei Abbruch oder Fehler. Hält der Nutzer selbst einen Modifier gedrückt
  (`GetAsyncKeyState`), bricht die Aktion vor dem Senden ab (`ActionFailed userInput`).

#### 10.2.5 `action.invoke`
Immer semantisch (`mode: hardware` → `InvalidParams`): UIA `Invoke` (ohne Fallback auf andere Patterns), MSAA `accDoDefaultAction`,
Java Default-Aktion (erste Aktion von `getAccessibleActions`), CDP – ein `click()` ohne JS gibt es nicht, deshalb wie der semantische
Klick (`Input.dispatchMouseEvent`). Nicht unterstützt → `NotActionable unsupported`.

#### 10.2.6 `action.select`
`SelectParams + itemText?: string | itemNth?: int (≥ 1) | (keins), additive?: bool = false`.
- **Ziel ist ein Container** (Combobox, Liste, `select`): genau eines von `itemText` (exakter, case-sensitiver Vergleich mit dem
  Namen des Items) oder `itemNth` (1-basiert wie `:nth`, über die auswählbaren Items in Dokumentreihenfolge).
- **Ziel ist ein Item** (Listeneintrag, `option`): weder `itemText` noch `itemNth`.
- Unscharfe oder komplexe Auswahl geht über einen Selektor auf das Item (`combobox >> listitem[name~="…"]`); HTML-`value` ebenso
  (`cdp::select >> option[attr.value="de"]`).
- `additive: true` fügt zur Auswahl hinzu (Mehrfachauswahl), sonst wird ersetzt.
- UIA: bei `ExpandCollapse` aufklappen, Item über `ItemContainer.FindItemByProperty(Name)` bzw. die Kinder suchen, virtualisierte Items
  per `VirtualizedItem.Realize`, `ScrollItem.ScrollIntoView`, `SelectionItem.Select`/`AddToSelection`, wieder zuklappen, wenn es vorher
  zu war. MSAA `accSelect(SELFLAG_TAKESELECTION | SELFLAG_TAKEFOCUS)` bzw. `SELFLAG_ADDSELECTION`. Java `clearAccessibleSelection…` +
  `addAccessibleSelectionFromContext`. CDP über den festen Katalog-Eintrag `selectOption` (§8.2.1).
- Hardware-Fallback (`auto`): nur für Items (Klick auf das Item, ggf. nach Aufklappen per Klick auf den Container).

#### 10.2.7 `action.focus`
UIA `SetFocus`, CDP `DOM.focus`, MSAA `accSelect(SELFLAG_TAKEFOCUS)`, Java `requestFocus`. Kein Hardware-Weg (`mode: hardware` →
`InvalidParams`). `verified` über das fokussierte Element.

#### 10.2.8 Moduswahl
- `auto` entscheidet **vor** dem Dispatch: semantisch, wenn die Aktion semantisch ausdrückbar ist und der Treiber sie für das Element
  **ohne Blockade-Risiko** unterstützt; sonst Hardware (sofern `modes` sie erlaubt). Nach einem Dispatch gibt es keinen Wechsel.
- **Blockade-Risiko (Probe P2, D2):** Wege, die bei einem modalen Dialog den Zielprozess (UIA) bzw. alle JVMs (JAB) bis zum Schließen
  unerreichbar machen, wählt `auto` für Klicks/`invoke`-artige Aktionen nicht:
  - UIA-Element mit `fw = "WinForm"` und **eigenem HWND** → MSAA `accDoDefaultAction` über oleacc auf diesem HWND
    (`uia.msaaDefaultAction`, STA, bleibt semantisch und hintergrundfähig);
  - UIA-Element mit `fw = "WinForm"` **ohne** eigenes HWND (z. B. ToolStrip-Einträge, Zellen) → Hardware-Klick;
  - Java-`click` → Hardware-Klick.

  Ist Hardware dort nicht möglich, fällt `auto` **nicht** still auf den blockierenden Weg zurück: verdeckt → `NotActionable
  occluded`, nicht sichtbar → `notVisible`, `hardware` nicht in `modes` → wie `semantic` (siehe unten).
- `semantic` und `hardware` sind streng: Geht der gewählte Weg nicht, kommt `NotActionable noSemanticEquivalent` bzw. `unsupported`.
  `mode: semantic` – und `auto`, wenn die Policy nur `semantic` erlaubt – nutzt auch die blockierenden Wege (UIA `Invoke`, JAB
  `doAccessibleActions`) mit 1-s-Frist: Kehrt der Aufruf nicht zurück, kommt `dispatched: true` mit der Warnung `TargetBusy`.

| Aktion | UIA | CDP | MSAA | Java |
|---|---|---|---|---|
| click links ×1 | Pattern-Kette (§10.2.2); WinForms: MSAA-Default-Aktion (HWND) bzw. Hardware | `Input.dispatchMouseEvent` | `accDoDefaultAction` | Hardware (`semantic`: Default-Aktion) |
| click rechts/doppelt/Modifier/Offset | Hardware | `Input.dispatchMouseEvent` | Hardware | Hardware |
| type | `Value.SetValue` | `insertText` | `put_accValue` | `setTextContents` |
| sendKeys | Hardware | `Input.dispatchKeyEvent` | Hardware | Hardware |
| invoke | `Invoke`; WinForms mit HWND: MSAA-Default-Aktion | wie click | `accDoDefaultAction` | Default-Aktion (`TargetBusy` möglich) |
| select | Selection-Patterns | `selectOption` | `accSelect` | Selection-API |
| focus | `SetFocus` | `DOM.focus` | `accSelect(TAKEFOCUS)` | `requestFocus` |

Bei CDP gilt der Weg über `Input.*` als **semantisch** (keine OS-Maus, kein Vordergrund nötig); `mode: hardware` nutzt auch dort
`SendInput` an der physischen Stelle.

#### 10.2.9 Hardware-Input
- `SendInput` über CsWin32 in `Uix.Platform.Windows/Input` auf einem eigenen Thread `Uix.Input`. **Daemonweit serialisiert** (eine
  Maus, eine Tastatur): Hardware-Aktionen mehrerer Clients laufen nacheinander. Während eines Picks gibt es keine Hardware-Aktion
  (`PickerBusy`).
- **Vordergrund für Hardware-Tastatur (D1, Probe P1):** `type` per Hardware und `sendKeys` brauchen das Top-Level-Fenster des Ziels
  im Vordergrund. Aus einem Hintergrundprozess scheitern `SetForegroundWindow` und UIA `SetFocus` dafür im Normalfall; ein
  Hardware-Klick aktiviert dagegen zuverlässig. Reihenfolge (Schritte 3–4 nur, wenn `hardware` laut Policy erlaubt ist):
  1. Fenster schon im Vordergrund (Prozess des Vordergrundfensters = Zielprozess) → nichts tun.
  2. `SetForegroundWindow` auf das Top-Level-Fenster.
  3. Editierbares Ziel, sichtbar, `receivesEvents` → Klick in das Ziel selbst (setzt nur den Caret).
  4. Sonst Klick auf tote Fläche der Titelleiste: UIA-Element `TitleBar` des Top-Level-Fensters (ohne `TitleBar` kein Kandidat),
     sichtbar und unverdeckt. Der Klickpunkt muss **nachweislich tote Caption-Fläche** sein: `WM_NCHITTEST` an das Top-Level-Fenster
     liefert `HTCAPTION` **und** der UIA-Hit-Test trifft die `TitleBar` selbst, kein Kind (Min/Max/Close, Tabs, Suchfelder, Menüs).
     Geprüft werden einige Punkte der Titelleiste (Mitte, dann nach links/rechts versetzt); der erste passende gewinnt. Moderne
     Custom-Titlebars (Edge, VS Code, Explorer) ohne nachweislich tote Fläche werden so nie angeklickt.
  5. Sonst `ActionFailed foregroundDenied` mit Hinweis („bring the window to the front or use mode: semantic“).

  Keine Umgehung der Vordergrund-Sperre (kein `AttachThreadInput`, kein simulierter Alt-Tastendruck, kein `SwitchToThisWindow`).
  Der Aktivierungsklick ist Teil derselben Aktion (ein Dispatch; das Audit nennt `activation: "setForeground" | "click" | "titleBar"`).
- **Koordinaten (Probe P3):** absolute Mauskoordinaten über `MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK` mit
  `n = ⌈(x − vx) · 65536 / w⌉` bzw. `⌈(y − vy) · 65536 / h⌉` (virtueller Bildschirm `vx, vy, w, h`; Windows rechnet
  `⌊n · w / 65536⌋` zurück); nach dem Batch per `GetCursorPos` geprüft (Abweichung → Warnung im Log).
- **Klick:** Bewegen, Down und Up (bei Doppelklick zweimal) in **einem** `SendInput`-Batch (Windows mischt keine anderen Eingaben
  dazwischen). Unmittelbar davor: `stable`-, Sichtbarkeits- und `receivesEvents`-Prüfung (Hit-Test: das Wurzelfenster unter dem
  Punkt gehört dem Zielprozess, und der Hit-Test des Treibers trifft das Ziel oder einen Nachfahren). Für Zeigeraktionen ersetzt
  dieser Hit-Test die Vordergrundprüfung: Ein Klick darf ein **unverdecktes Hintergrundfenster** treffen und holt es dabei nach vorn
  (Probe P3); liegt der Zielprozess danach nicht im Vordergrund, kommt die Warnung `ForegroundChanged`. Nur Tastatur-Batches
  (`type` per Hardware, `sendKeys`) verlangen den Zielprozess im Vordergrund (D1, vor jedem Batch erneut geprüft). Danach wird der
  Cursor zurückgesetzt (`restoreCursor`, Default an).
- **Nutzereingabe:** Während einer Hardware-Aktion beobachtet ein Low-Level-Hook physische (nicht injizierte) Eingaben. Kommt eine,
  werden ausstehende Batches verworfen, alle gedrückten Tasten losgelassen und `ActionFailed userInput` gemeldet. Der Zeitstempel der
  letzten physischen Eingabe kommt aus diesem Hook – `GetLastInputInfo` zählt auch injizierte Eingaben (Probe P3).
- **UIPI:** `SendInput` scheitert bei erhöhten Zielen still; deshalb prüft der Guard die Integritätsstufe vorher (§11.4 Schritt 6).
- **Gesperrte Sitzung / sicherer Desktop:** `ActionFailed desktopLocked`.

### 10.3 Protokoll der Aktionen

```
ActionMode      = "auto" | "semantic" | "hardware"
MouseButton     = "left" | "right" | "middle"
Point           { x: int, y: int }
ClickParams     { elementId?, selector?, timeoutMs?, mode?, dryRun?, processScope?: string[],
                  button?: MouseButton, clickCount?: int, modifiers?: string[], offset?: Point }
TypeParams      { …gemeinsam, text, replace?: bool, sensitive?: bool }
SendKeysParams  { …gemeinsam, keys }
InvokeParams    { …gemeinsam }
SelectParams    { …gemeinsam, itemText?, itemNth?: int, additive?: bool }
FocusParams     { …gemeinsam }
ActionResult    { executed, dryRun, target: NodeSummary, mode: ActionMode, method, waitedMs, checks: ActionCheck[],
                  verified?, dispatched?, policy?, warnings: string[] }
ActionCheck     { name, passed, detail? }
ActionErrorData { reason, count?, waitedMs?, process?, unmet?: string[], partial?: bool, matches?: NodeSummary[] }
ActionPolicyInfo { enabled: bool, processes: string[], modes: string[], techs: string[], sensitiveInput: string }
HelloResult     + actionPolicy?: ActionPolicyInfo
```
| Methode | Params | Result |
|---|---|---|
| `action.click` | `ClickParams` | `ActionResult` |
| `action.type` | `TypeParams` | `ActionResult` |
| `action.sendKeys` | `SendKeysParams` | `ActionResult` |
| `action.invoke` | `InvokeParams` | `ActionResult` |
| `action.select` | `SelectParams` | `ActionResult` |
| `action.focus` | `FocusParams` | `ActionResult` |

- `InvalidParams` u. a.: keines oder beide von `elementId`/`selector`; `clickCount` ∉ 1–2; unbekannter Modifier; `offset` außerhalb
  des Elements (geprüft beim Dispatch → `NotActionable unsupported`); `text` leer oder zu lang; bei `select` beide von
  `itemText`/`itemNth`; `mode: hardware` bei `invoke`/`focus`; Syntaxfehler in `keys`.
- Capability `actions` (S19). Fehlercodes -32009 … -32012 (§10.1.4).
- Jede Änderung folgt Invariante 11 (DTO → `tools/SchemaExport` → TS und Python → Protokoll-Tabelle → Contract-Snapshots) – schon in
  S19, damit die Contract-Tests grün bleiben; S22 ergänzt in Python nur die ergonomische Schicht.

## 11. Sicherheitsmodell

### 11.1 Bedrohungsmodell und Grundsätze
Die Pipe ist nur für den aktuellen Benutzer offen (`CurrentUserOnly`); jeder Prozess dieses Benutzers könnte selbst `SendInput`
aufrufen. Das Sicherheitsmodell schützt deshalb vor:
1. **Agenten, die mehr tun als gewollt** (Prompt-Injection über Bildschirminhalte, Halluzination): Aktionen nur auf ausdrücklich
   freigegebene Prozesse, nie auf Terminals/Shells ohne ausdrückliche Bestätigung, nie Shell-Hotkeys.
2. **Versehen in Skripten** (falsches Fenster, mehrdeutiger Selektor): genau ein Treffer, Auto-Waiting, Verdeckungsprüfung, `dryRun`.
3. **Confused Deputy:** Ein Client darf über den Daemon nichts erreichen, was er selbst nicht dürfte (UIPI, Integritätsstufen,
   AppContainer).
4. **Abfluss von Geheimnissen:** Getippter Text erscheint nirgends in Logs, Fehlern oder Ergebnissen.

Grundsätze: **Default-Deny**, **Policy nur beim Start**, Clients können nur **verengen**, **höchstens eine Ausführung** pro Aufruf
(gewartet wird nur vor dem Dispatch), **nie bei Mehrdeutigkeit**.

### 11.2 Freischaltung
- Aktionen gibt es nur, wenn der Daemon mit **`--allow-actions`** gestartet wurde **und** eine nicht leere Prozess-Allowlist hat
  (`--allow-process` ein- oder mehrfach, sonst `actions.allowedProcesses` aus `config.json` bzw. `--policy <datei>`). Fehlt die
  Allowlist, endet der Start mit Exit-Code 2 und einer Meldung auf stderr.
- `config.json` allein schaltet **nie** frei. Der Autostart (`uix daemon --background` aus `Uix.Client`, Python, `uix mcp`, Inspector)
  übergibt `--allow-actions` nie.
- Die Policy ist für die Lebensdauer des Daemons fest. Es gibt kein RPC, das sie ändert oder lockert. Clients können pro Aufruf nur
  verengen (`processScope`, §11.4).
- **Wechsel von read-only zu Aktionen:** `uix daemon --allow-actions … --replace` fordert einen laufenden Daemon per `system.shutdown`
  zum Ende auf, wartet höchstens 5 s auf den Mutex `Local\Uix.Daemon.v1` und übernimmt ihn sofort. Ohne `--replace` endet ein zweiter
  Start wie bisher mit Exit-Code 3. (So gewinnt kein Autostart eines reconnectenden Clients das Zeitfenster zwischen `uix stop` und
  dem Neustart.)
- `--exit-with <pid>`: Der Daemon beendet sich, sobald dieser Prozess endet (für Skripte und Tests; Tests starten Daemons mit
  Aktionen immer auf einer privaten Pipe mit `--pipe` und `--exit-with`). Gibt es den Prozess beim Start nicht, endet der Start mit
  Exit-Code 2.
- `--pipe <name>`: private Pipe mit eigenem Single-Instance-Objekt (`Local\Uix.Daemon.v1.<name>`) und **ohne** Discovery-Datei; ein
  Daemon dort kollidiert nie mit dem der Sitzung, und Clients finden ihn nur mit ausdrücklicher Pipe (`uix status --pipe <name>`,
  Python `connect(pipe=…)`). `--replace` wirkt auf die jeweils angegebene Pipe.
- Beim Start schreibt der Daemon eine Warnzeile ins Log (`actions ENABLED for …, modes …`); `uix status` zeigt die Policy.

### 11.3 Policy-Format
Abschnitt `actions` in `%LOCALAPPDATA%\Uix\config.json` oder eine eigene Datei per `--policy <datei>` (gleiches Format, nur dieser
Abschnitt):
```json
{ "actions": {
    "allowedProcesses": ["Uix.TestApp.Wpf.exe", "C:\\Tools\\app.exe", "explorer.exe!"],
    "modes": ["semantic", "hardware"],
    "techs": ["uia", "cdp", "msaa", "java"],
    "sensitiveInput": "deny",
    "defaultTimeoutMs": 5000,
    "restoreCursor": true,
    "flash": true,
    "allowedOrigins": [],
    "audit": { "path": null, "logText": false, "maxSizeMb": 10, "keep": 5 } } }
```
- **`allowedProcesses`:** ein Eintrag mit `\` vergleicht den vollen Image-Pfad, sonst den Image-Namen; beides ohne Groß-/Klein-
  schreibung. Ein `!` am Ende bestätigt einen Prozess der Stufe `guarded` (§11.5); ohne `!` bleibt er gesperrt. Kein Platzhalter
  (`*`), keine Muster.
- **`modes`:** erlaubte Ausführungsarten (Default beide). Ohne `hardware` scheitern Aktionen, die nur per Hardware gehen, mit
  `ActionDenied modeNotAllowed`; `auto` wählt dann nie Hardware.
- **`techs`:** Treiber, für die Aktionen erlaubt sind (Default alle).
- **`sensitiveInput`:** `"deny"` (Default) oder `"allow"` (§11.6).
- **`allowedOrigins`** (nur `cdp`, optional): leer = alle Seiten des erlaubten Browser-Prozesses; sonst Präfixe der Dokument-URL
  (`http://127.0.0.1:` = beliebiger Port, `http://127.0.0.1:5000/`, `https://intranet.example/` = Standardport). Verglichen wird
  strukturell, nie als roher Textpräfix: Schema und Host exakt (ohne Groß-/Kleinschreibung), Port exakt bzw. Standardport, Pfad als
  Präfix (mit Groß-/Kleinschreibung); URLs mit Benutzerinfo (`http://127.0.0.1:x@andere.example/`) passen nie, Einträge mit
  Benutzerinfo, Query oder ungültigem Port lehnt der Start ab. **Beide** URLs müssen passen: die der Seite
  (Top-Level-Dokument) und die des Dokuments, in dem das Element liegt (Frame, auch Out-of-Process-iframe). Dokumentierte Grenze:
  Hardware-Aktionen auf UIA-Elemente in Chromium prüfen den Origin nicht.
- **`audit`:** Pfad (Default `%LOCALAPPDATA%\Uix\logs\actions.log`), Rotation, `logText` (§11.6).
- **CLI-Flags** (`--allow-process`, `--no-hardware`, `--allow-sensitive-input`, `--audit-log`, `--no-action-flash`) **ersetzen** den
  jeweiligen Wert aus der Datei. Unbekannte Schlüssel oder ungültige Werte → Start bricht mit Exit 2 ab (lieber kein Daemon als eine
  falsch verstandene Policy).

### 11.4 ActionGuard – Prüfreihenfolge
Für jeden `action.*`-Aufruf, in dieser Reihenfolge (der erste Verstoß entscheidet):
1. **Freigeschaltet?** Nein → `ActionsDisabled` (bei `dryRun`: Ergebnis mit `policy: "actionsDisabled"`, §11.7).
2. **Client:** Integritätsstufe (IL) des Client-Prozesses (`GetNamedPipeClientProcessId` → Token) ≥ IL des Daemons und kein
   AppContainer-Token; sonst `ActionDenied clientIntegrity`. Nicht ermittelbar → verweigert.
3. **Ziel auflösen** (Auto-Waiting, §10.1) – Mehrdeutigkeit, Nichtfinden usw. → `NotActionable`.
4. **Zielprozess bestimmen** (§11.5 „Welcher Prozess zählt“); `blocked` → `ActionDenied protectedProcess`.
5. **Allowlist ∩ `processScope`:** nicht enthalten → `ActionDenied notAllowlisted`; `guarded` ohne `!` → `ActionDenied
   protectedProcess`.
6. **Integrität des Ziels** ≤ min(Client-IL, Daemon-IL); sonst `AccessDenied` (UIPI, Meldung mit Hinweis).
7. **Tech und Modus** erlaubt (`techs`, `modes`, `allowedOrigins`); sonst `ActionDenied techNotAllowed|modeNotAllowed|originNotAllowed`.
8. **Sensible Eingabe** (§11.6): `type` in ein sensibles Feld bei `sensitiveInput: "deny"` → `ActionDenied sensitiveTarget`.
9. **Tastenkombinationen** (§10.2.4): gesperrter Chord → `ActionDenied blockedChord` (schon vor dem Warten, weil statisch).
10. **Hardware-Vorbedingungen** (unmittelbar vor dem Dispatch): kein aktiver Picker (`PickerBusy`), Sitzung nicht gesperrt
   (`ActionFailed desktopLocked`), Vordergrund und Hit-Test (§10.2.9).

Tatsächliche Auswertung: 1, 2 und 9 vor dem Auflösen; 4–8 in jeder Prüfrunde für das aufgelöste Ziel (ein Selektor kann beim Warten
ein anderes Element treffen). Der erste Verstoß in dieser Folge ist der gemeldete Grund – auch als `policy` eines `dryRun`.

`processScope` (optional in jedem Aufruf) ist eine Liste in demselben Format wie `allowedProcesses` (ohne `!`); der Daemon wertet die
Schnittmenge **mit dem aufgelösten Ziel** aus. Ein Eintrag in `processScope`, der nicht in der Allowlist steht, erweitert nichts.
Ein `guarded`-Prozess bleibt auch im `processScope` nur erlaubt, wenn die Allowlist ihn mit `!` führt.

Die Prüfungen 4–8 laufen nach jedem erfolgreichen Auflösen erneut, auch wenn sich das Ziel während des Wartens geändert hat (ein
Selektor kann im Lauf des Wartens ein anderes Element treffen).

### 11.5 Geschützte Prozesse
- **Welcher Prozess zählt:** der Prozess des **Top-Level-Fensters** des Ziels; bei UWP (`ApplicationFrameHost.exe`) der Prozess des
  App-Content-Fensters darunter (wie im Generator, §5.5). Zusätzlich darf der Prozess des Elements selbst nicht `blocked` sein.
  Beispiel WebView2: Die Elemente gehören `msedgewebview2.exe`, entscheidend ist der Host (`ms-teams.exe`); der Inspector ist so
  automatisch gesperrt. CDP-Elemente: der Browser-Prozess des Fensters, an dem die Seite andockt.
- **`blocked`** (fest, durch keine Konfiguration aufhebbar):
  - Uix selbst: der Daemon, jede `uix.exe`, `Uix.Inspector.exe` und die `msedgewebview2.exe`-Prozesse, deren Elternkette zu einem
    Inspector führt;
  - Sicherheits- und Anmelde-UI: `consent.exe`, `LogonUI.exe`, `winlogon.exe`, `csrss.exe`, `lsass.exe`, `CredentialUIBroker.exe`,
    `SecHealthUI.exe`.
- **`guarded`** (nur mit `!` in der Allowlist): Terminals und Shells (`WindowsTerminal.exe`, `OpenConsole.exe`, `conhost.exe`,
  `cmd.exe`, `powershell.exe`, `pwsh.exe`, `wsl.exe`, `bash.exe`, `mintty.exe`), `explorer.exe`, `Taskmgr.exe`, `regedit.exe`,
  `mmc.exe`, `ShellExperienceHost.exe`, `StartMenuExperienceHost.exe`, `SearchHost.exe`; seit S25 (§8.5.6) außerdem
  Remote-Desktop- und VM-Clients (`mstsc.exe`, `msrdc.exe`, `vmconnect.exe`); seit S30b (§8.7.8) SAP Logon, SAP Logon
  Pad und SAP GUI (`saplogon.exe`, `saplgpad.exe`, `sapgui.exe`). Grund: Eingaben dort sind Code-Ausführung, wirken auf die Shell, auf einem anderen Rechner
  bzw. starten Transaktionen in einem Geschäftssystem.
- Die Listen stehen im Code (`ProtectedProcesses`) und in dieser Spezifikation; ein Contract-Test vergleicht beide.

### 11.6 Sensible Eingaben, Audit-Log und Redaction
- **Sensibel** ist ein Ziel, wenn der Treiber es so meldet (UIA `IsPassword`; CDP `input[type=password]` oder `autocomplete` mit
  `current-password`, `new-password`, `one-time-code`; MSAA `STATE_SYSTEM_PROTECTED`; Java Rolle `password text`) oder der Aufruf
  `sensitive: true` setzt.
- `sensitiveInput: "deny"` (Default) verweigert `type` in sensible Ziele; `"allow"` erlaubt es (Text bleibt trotzdem redigiert).
- **Audit-Log** (`actions.log`, JSON Lines, UTF-8, Rotation nach Größe): eine Zeile pro Aufruf (auch `dryRun` und abgelehnte), mit
  `time`, `client` (Name aus `system.hello`, PID), `method`, `dryRun`, `selector` bzw. `elementId`, aufgelöstem Ziel (`tech`, `role`,
  `name` auf 80 Zeichen, `process`, `pid`, `rect`), `mode`, `methodUsed`, `outcome` (`executed`, `dispatched`, `denied`, `notActionable`,
  `failed`, `cancelled`, `dryRun`), Fehlercode und Grund, `waitedMs`, `durationMs`.
- **Redaction:** Getippter Text erscheint nirgends – weder im Audit-Log noch in `daemon.log`, Fehlermeldungen, `ActionResult`,
  MCP-Text, Python-Exceptions noch in der CLI-Ausgabe. Das Audit-Log zeigt `"text": "<redacted 12 chars>"`. Nur mit `audit.logText:
  true` steht der Text bei **nicht** sensiblen Zielen im Audit-Log. `sendKeys` besteht nur aus benannten Tasten (§10.2.4) und wird
  geloggt. `itemText` von `select` wird geloggt (Listeneinträge sind keine Geheimnisse; sensible Ziele haben kein `select`).
- `uix type --text-stdin` liest den Text aus stdin, damit er nicht in Kommandozeilen oder Shell-History landet.

### 11.7 `dryRun`
- Jede Aktion akzeptiert `dryRun: true`. Der Daemon löst das Ziel auf, wartet wie bei einer echten Ausführung und prüft alles, führt
  aber nichts aus und verändert nichts (**kein** `scrollIntoView`: braucht ein Element das Scrollen, erscheint der Check
  `needsScroll`).
- `dryRun` ist auch auf einem Daemon **ohne** Freischaltung erlaubt (rein lesend). Policy-Verstöße werfen dann keinen Fehler, sondern
  stehen im Ergebnis (`policy` = der `data.reason` der echten Ausführung, z. B. `"actionsDisabled"`, `"notAllowlisted"`,
  `"blockedChord"`, bei UIPI `"accessDenied"`; `executed: false`). Das Ergebnis nennt den geplanten Modus und die Methode
  (`uia.invoke`, `sendInput.click`, …); ein Daemon ohne Freischaltung plant dafür so, als wären beide Modi erlaubt. Bei einem
  freigeschalteten Daemon gilt die Policy auch für die Planung (ein verbotener Modus erscheint als `policy: "modeNotAllowed"`).
  Verweigert schon UIA das Lesen des Ziels (z. B. ein elevated Fenster, UIPI), endet auch ein `dryRun` mit `AccessDenied` (-32004)
  wie jeder lesende Aufruf; `policy: "accessDenied"` erscheint, wenn das Ziel lesbar ist, aber höher läuft als min(Client, Daemon).
  Ist der geplante semantische Weg einer mit Blockade-Risiko (§10.2.8, z. B. `mode: semantic` auf WinForms ohne HWND), enthält
  `warnings` den Eintrag `TargetMayBlock` (die echte Ausführung kann dann `dispatched: true` + `TargetBusy` liefern).
- `NotActionable` (Ziel nicht eindeutig usw.) bleibt auch bei `dryRun` ein Fehler, damit Skripte dasselbe Verhalten sehen.

### 11.8 Sichtbarkeit
- Vor jeder ausgeführten Aktion zeigt der Daemon für 500 ms ein Highlight mit dem Label `uix · click` (bzw. `type`, …) auf dem Ziel
  (Default an, `flash: false` bzw. `--no-action-flash` schaltet ab). Es blockiert nichts: Overlays sind `WS_DISABLED`, klick-
  durchlässig und für Screenshots ausgeschlossen. Ein laufendes Highlight eines Clients wird dafür nicht ersetzt (eigene Overlay-Instanz).
- `uix status` und `system.hello.actionPolicy` zeigen die Policy; der Inspector zeigt „Actions enabled for …“ bzw. „Read-only“.

### 11.9 Browser-Extension und `web`-Aktionen (Phase 6)

#### 11.9.1 Bedrohungen (zusätzlich zu §11.1)
1. **Webseiten** versuchen, die Extension zu steuern (Nachrichten, DOM-Köder) → isolierte Welt, keine externen Kanäle, Befehle nur
   vom Native Port, keine Ausführung von Strings.
2. **Fremde Extensions oder Programme** geben sich als Uix aus → Pinning der ID, Origin-Prüfung im Host, Pipe nur für den Benutzer,
   gegenseitige Prozessprüfung Host ↔ Daemon.
3. **Datenschutz im echten Profil** → Lesen nur mit Host-Freigabe des Users, keine sensiblen Werte, keine Inhalte in Logs.
4. **Agenten handeln im eingeloggten Browser** → `web`-Aktionen nur mit nicht leerem `allowedOrigins` (§11.9.3).

#### 11.9.2 Extension (Invariante 24)
- Die Extension führt **nie** freies JavaScript aus (kein `eval`, `new Function`, kein `scripting.executeScript` mit `func` außer aus
  dem festen Katalog, keine Strings vom Daemon als Code), nutzt **nie** `chrome.debugger`, `tabs.update/reload/remove/create`,
  `windows.create/remove`, `history`, `downloads`. Befehle nimmt sie nur über den Native Port an; ihre Befehlsliste ist fest
  (`dom.*`, `tabs.*`, ab S29a `act.*`), alles andere → Bridge-Fehler `unknownMethod`. Contract-Test über Quelltext und Bundle.
- **Lesemodus:** Ein Daemon ohne `--allow-actions` schickt nie `act.*` (Contract-Test gegen eine Fake-Extension); zusätzlich lehnt die
  Extension `act.*` ab, wenn das Daemon-Hello der Sitzung `actions: false` meldet (Verteidigung in der Tiefe).

#### 11.9.3 Aktionen über `web` (S29a, E4)
- Zusätzlich zu §11.4: Für Tech `web` verlangt ein freigeschalteter Daemon ein **nicht leeres `allowedOrigins`** (sonst
  `ActionDenied originNotAllowed` mit Hinweis; die Policy darf es leer lassen, wenn `web` nicht in `techs` steht). Geprüft werden die
  Top-Level- und die Frame-URL aus Sicht des Browsers (`webNavigation.getFrame`), nie `location` aus der Seite; Vergleich wie
  `OriginPrefix` (S21a).
- Zielprozess für den Guard: der Browser-Prozess des Fensters (wie CDP).

### 11.10 Schutzschichten im Überblick

| Schutz | Regel | Details |
|---|---|---|
| Read-only als Standard | Ohne `uix daemon --allow-actions --allow-process …` keine Aktions-Ausführer; Autostart (CLI, Python, MCP, Inspector) nie mit Aktionen; `config.json` allein schaltet nie frei (Invariante 8) | §11.2 |
| Lokale Pipe | NDJSON über `\\.\pipe\uix.v1.<sessionId>`, ACL nur für den aktuellen Benutzer, kein Netzwerk | §6.1 |
| Prozess-Allowlist | Allowlist ∩ `processScope`, `blocked` nie, `guarded` (Terminals, Shells, Explorer, RDP/VM-Clients, SAP Logon) nur mit `!` | §11.4, §11.5 |
| Integrität | Client-IL ≥ Daemon-IL, keine AppContainer-Clients, Ziel-IL ≤ min(Client, Daemon) | §11.4 |
| Origins | `allowedOrigins` strukturell geprüft (`OriginPrefix`, Seite **und** Frame); für `web` Pflicht | §11.3, §11.9.3 |
| Geheimnisse | getippter Text nie in Logs, Fehlern, Ergebnissen, MCP-Text, CLI-Ausgabe, Exceptions; sensible Felder (Passwort, OTP) per Default verweigert; Snapshots, Recorder, Extension und SAP lesen sensible Werte nie | §11.6, §13.1, §14.4, §8.6.3.3, §8.7.6 |
| Sichtbarkeit | Flash `uix · <aktion>` vor jeder Aktion, `● REC` während einer Aufnahme, Audit-Log jeder Aktion | §11.8, §14.1 |
| MCP | 14 Lese-Tools; Aktions-Tools nur mit `uix mcp --allow-actions --allow-process …` (verengt per `processScope`); Recorder und `tree.watch` nie über MCP | §7.2, §7.5 |
| CDP | Lese-Allowlist; Aktionsstufe nur mit `CdpActionGrant`; nie Navigation, freies JS, `Overlay.*`, `Emulation.*`; nur Loopback | §8.2, §8.2.1 |
| Browser-Extension | gepinnte ID, keine externen Kanäle, kein freies JS, kein `chrome.debugger`, Lesen nur nach Site-Freigabe, Registry nur über `uix ext install` (HKCU) | §8.6, §11.9 |
| OCR | rein lokal (`Windows.Media.Ocr`), nur explizit, verdeckte Wörter verworfen | §8.5 |
| SAP | nur explizit, Member-Allowlist, nie Transaktionen/Kommandos/Sitzungen, OK-Code-Feld nur mit Policy-Flag | §8.7 |

Wie Sicherheitslücken gemeldet werden, beschreibt `SECURITY.md`.

## 12. Tree-Events und Live-Refresh (S24)

### 12.1 Watch-Modell
- Jede Verbindung hat **ein** Watch-Set: eine Menge beobachteter `elementId`s (typisch die aufgeklappten Knoten des Baums) und eine
  `view`. `tree.watch { add?, remove?, view? }` ändert das Set (idempotent), `tree.unwatch {}` leert es.
- Beobachtet wird pro Knoten: **seine Kinderliste** (hinzugekommen, entfernt, umsortiert) und **seine eigene Zusammenfassung**
  (`NodeSummary`-Felder: `name`, `role`, `rect`, `isOffscreen`, `hasChildren`, …).
- Beobachtete Elemente sind in der Registry **gepinnt** (keine LRU-Verdrängung), solange sie im Set stehen.
- Obergrenzen: 200 Knoten pro Verbindung, 1000 im Daemon, Event-Registrierungen in höchstens 16 Top-Level-Fenstern gleichzeitig.
  Darüber werden Knoten mit dem Grund `limit` abgelehnt (`rejected`).
- Ein Knoten, der veraltet (`ElementStale`), kommt einmal als `removed` und fällt aus dem Set.

### 12.2 Quellen der Änderungen
| Treiber | Quelle | Bemerkung |
|---|---|---|
| UIA (UIA3) | UIA-Events: `StructureChanged` auf jedem beobachteten Knoten (`TreeScope.Element \| Children`, D3, von P-E1 bestätigt: `Subtree` liefert Duplikate) sowie `PropertyChanged` für `Name`, `BoundingRectangle`, `IsOffscreen`, `IsEnabled` | Die Events sind nur Auslöser; was sich geändert hat, ermittelt ein Diff (§12.3) |
| UIA, Knoten mit Framework `Win32` oder `WinForm` | Polling-Diff (1 Hz) | P-E1: Win32-Controls über UIAs MSAA-Proxy lösen weder Struktur- noch `Name`-Events aus |
| UIA2 (`--automation uia2`) | Polling-Diff (1 Hz) | keine Events |
| CDP, MSAA, Java | Polling-Diff (1 Hz) der beobachteten Knoten | native Events sind out of scope |

- **Threading (D2):** Event-Callbacks schreiben nur `(Fenster, RuntimeId, Art, Zeit)` in einen Channel und kehren sofort zurück; sie
  rufen nie UIA auf. Registrieren und Abmelden laufen auf der Lane des Zielprozesses (Watchdog, Isolation hängender Apps). Lanes mit
  registrierten Handlern sind `keepAlive` (kein Idle-Cleanup, kein Verdrängen), weil die Handler an der Automation-Instanz der Lane
  hängen.

### 12.3 Debouncing, Diff und Storm-Schutz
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

### 12.4 Lebenszyklus und Cleanup
- Endet die Verbindung, werden ihr Watch-Set geleert, Pins gelöst und nicht mehr benötigte Handler abgemeldet (auf der Lane; ein
  Hänger trifft nur diesen Prozess und wird vom Watchdog aufgegeben).
- Schließt ein Fenster, verschwinden seine Handler mit dem Element; die Knoten kommen als `removed`.
- `uix daemon` beendet sich wie bisher; Handler werden beim Shutdown best effort abgemeldet (Frist 2 s gemeinsam mit den Lanes).

### 12.5 Protokoll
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

### 12.6 Inspector „Live refresh“
- Schalter „Live refresh“ in der Baum-Toolbar (Default an, nur mit Capability `treeWatch`). Beobachtet werden die aufgeklappten
  Knoten der aktuellen View (bei Auf-/Zuklappen per `add`/`remove`).
- Bei `children` lädt der Baum die Kinder des Knotens neu und **übernimmt Auswahl, Aufklapp-Zustand und Scrollposition**:
  Identität über die `elementId` (die Registry vergibt pro Element genau eine). Entfernte Knoten verschwinden; ist der ausgewählte
  darunter, bleibt die Auswahl auf dem nächsten Vorfahren und der Detailbereich zeigt „removed“.
- **Pause während eines Picks:** Updates werden gepuffert und nach dem Pick angewandt.
- Nach einem erfolgreichen `tree.watch` lädt der Inspector die Kinder der neu beobachteten Knoten einmal nach: Sie wurden vor dem
  Beobachten geladen, eine Änderung dazwischen würde sonst nie gemeldet.
- Ohne Capability oder mit ausgeschaltetem Schalter verhält sich der Baum wie in Phase 4 (manuelles Refresh).

## 13. KI-Vision: LLM-Snapshot und Set-of-Mark (S26)

### 13.1 Auswahl und Verdichtung
- Wurzel: genau eins von `elementId`/`selector` (der Selektor muss genau ein Element treffen, sonst `InvalidParams` mit der
  Trefferzahl in der Meldung). Ausgewertet wird der gestitchte Teilbaum (UIA mit den gestitchten Treibern CDP und Java; MSAA, wenn die
  Wurzel ein MSAA-Knoten ist), optional plus OCR (`includeOcr`).
- Jeder Treiber meldet in seinem Vokabular, welche Rollen **interaktiv** sind (offene Strings, Invariante 2). Nur interaktive Knoten
  bekommen eine `elementId` (D9).
- Verdichtung: unbenannte Container ohne interaktive Nachfahren entfallen; unbenannte Container mit einem Kind werden hochgezogen;
  benannte Container (Gruppen, Dialoge, Tabs, Überschriften) bleiben als Struktur; Text ohne Interaktion nur, wenn er benannt ist und
  nicht schon Name eines Nachbarn; Listen mit mehr als 50 Einträgen zeigen die ersten 20 und eine Zeile `… 312 more listitem`.
- Nicht sichtbare Knoten (`isOffscreen`) entfallen, außer `includeOffscreen`. `value` nur für editierbare, **nicht sensible** Felder
  (sensibel wie §11.6; Passwortfelder werden nie gelesen).
- OCR (`includeOcr`): Zeilen, die nicht schon als Name eines Knotens im selben Rechteck vorkommen, erscheinen als `ocr:line`.

### 13.2 Textformat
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

### 13.3 Budget
- `maxNodes` (Default 300, 1–2000), `maxChars` (Default 12000 ≈ 3k Tokens, 1000–100000). Wird ein Limit erreicht, endet der Text mit
  `… truncated: N more nodes; call again with elementId=e:X for the subtree` und `truncated: true`.
- UIA holt den Teilbaum mit einem gecachten Aufruf (`TreeScope.Subtree`, Control View), CDP aus dem DOM-Snapshot; Budget 5 s
  (→ `Timeout`), hängende Teile → Warnung `PartialResult`.

### 13.4 Set-of-Mark-Rendering
- Grundlage ist `element.screenshot` (gleiche Aufnahme, gleiches Clipping, gleiches `maxDimension`). Marken bekommen die interaktiven,
  sichtbaren und unverdeckten Elemente des Snapshots (Mittelpunkt per `WindowFromPoint` im Fenster des Elements), höchstens `maxMarks`
  (Default 50, 1–200), bevorzugt größere/obenliegende.
- Beschriftung = Zahl aus `e:N` (`42` für `e:42`) in einer eigenen Bitmap-Ziffernschrift (verwaltet, ohne GDI-Text, ohne Abhängigkeit),
  gezeichnet **nach** dem Verkleinern in Bildpixeln: Rahmen 2 px in einer kontrastreichen Farbpalette, Beschriftung auf vollem Farbfeld
  mit weißen Ziffern und dunklem Rand, gierig platziert (Ecken innen/außen, keine Überlappung mit anderen Beschriftungen).
- Die Legende im Ergebnis ordnet jede Marke ihrem Element zu (Rolle, Name, Rechteck in physischen und in Bildpixeln).

### 13.5 Protokoll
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

### 13.6 MCP (13. und 14. Tool)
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

### 13.7 CLI und Python
- `uix snapshot <e:N | selector> [--max-nodes N] [--max-chars N] [--ocr] [--offscreen] [--json]`;
  `uix screenshot … --annotate [--max-marks N] [--ocr]` schreibt das annotierte PNG und die Legende auf stdout.
- Python: generierte Methoden `page_snapshot`/`page_annotated_screenshot` plus ergonomische Kurzformen.

## 14. Aktions-Recorder mit Code-Export (S27)

### 14.1 Sitzung und Ausschluss
- `recorder.start { preferTech? }` startet eine Aufnahme für die aufrufende Verbindung; Notifications gehen nur an sie. Endet die
  Verbindung, endet die Aufnahme sofort (Hooks aus, Overlay weg; wie Invariante 4a).
- **Gegenseitiger Ausschluss (D13):** Picker, Recorder und **ausgeführte** Aktionen (`dryRun` bleibt erlaubt) schließen sich aus;
  Konflikte ergeben `PickerBusy` (-32005) mit Grund. `recorder.pause` hängt die Hooks aus, `recorder.resume` ein.
- Sichtbar: ein Overlay `● REC` (bzw. `❚❚ REC paused`) am Bildschirmrand, `WS_DISABLED`, vom Screenshot ausgeschlossen.
- Die Recorder-Hooks lassen **alle** Eingaben durch (nichts wird geschluckt) und ignorieren injizierte Eingaben (`LLMHF_INJECTED`).
  Klicks auf `blocked`-Prozesse (Uix, Inspector samt WebView2, Anmelde-UI) werden ignoriert.

### 14.2 Erfassung und Bündelung
- Schritte: `click`, `doubleClick` (zwei Klicks innerhalb von Doppelklickzeit und -abstand), `rightClick`, `type` (Text eines Felds),
  `sendKeys` (benannte Tasten und Chords: `Enter`, `Tab`, `Esc`, `Ctrl+S`, … in der Grammatik von §10.2.4). Mittlere Taste,
  Rad, Drag: nicht aufgezeichnet (ein Drag erzeugt eine Warnung).
- **Text primär aus dem Feldwert (D14):** Tastenanschläge in ein Feld werden nur **gezählt**, nie als Zeichen gespeichert. Verlässt der
  Fokus das Feld (oder endet/pausiert die Aufnahme), liest der Recorder den Wert (`Value`) und erzeugt `type { text, replace: true }`.
  Das erfasst auch IME, Einfügen und Autokorrektur. Benannte Tasten (Enter, Tab, Chords) werden als eigene `sendKeys`-Schritte
  aufgezeichnet, wenn sie nicht reine Feldnavigation durch Tab sind (Tab nach einem Text wird `sendKeys` nur, wenn kein Fokuswechsel
  erkannt wurde).
- **Fallback:** Felder ohne lesbaren Wert (z. B. contenteditable) übersetzen Tastenanschläge per `ToUnicodeEx(…, 0x4)` – erst nachdem
  das Feld als **nicht sensibel** eingestuft ist; vorher werden Zeichen nicht gespeichert (der Schritt trägt dann `incomplete`).

### 14.3 Zielauflösung
- Der Recorder verfolgt das Element unter dem Cursor wie der Picker (Latest-wins). Beim Mouse-Down gilt das zuletzt erkannte Element,
  wenn es ≤ 150 ms alt ist und ≤ 4 px vom Klickpunkt liegt, sonst ein sofortiger Hit-Test (über den Router: `primary`-Claim, sonst UIA;
  `preferTech` als Vorliebe).
- Direkt danach sichert der Daemon die Vorfahrenkette (wie `tree.ancestors`); der Selektor entsteht asynchron über `selector.generate`
  (Budget 3 s, eine Queue pro Aufnahme). Ist das Element bis dahin veraltet, entsteht der Selektor aus der gesicherten Kette und trägt
  `unverified`. Für Web-Inhalt wird die eindeutige CDP-Alternative (z. B. `attr.data-testid`) bevorzugt.

### 14.4 Datenschutz (Invariante 19)
- Sensibel (dann **kein** Text, sondern ein redigierter Platzhalter-Schritt `type { redacted: true, redactedReason }`): sensible Felder
  (§11.6), Ziele in `blocked`- oder `guarded`-Prozessen, Ziele mit höherer Integritätsstufe als der Daemon und Felder, deren
  Einstufung nicht rechtzeitig gelingt. Die Einstufung startet schon beim Klick (Hit-Test) bzw. beim Fokuswechsel.
- Tasten gehören nur zum Feld, solange sie dort ankommen: Tasten in ein Vordergrundfenster eines `blocked`-Prozesses (Inspector,
  Anmelde-UI) werden ignoriert; ein Wechsel des Vordergrundfensters, Alt+Tab/Win-Chords, Klicks auf `blocked`-Prozesse und
  Pause/Resume beenden das Feld. Nach einem Feld, das Enter/Tab beendet hat, bestimmt der Fokus das nächste Feld (z. B. ein
  Passwortfeld, in das die App den Fokus setzt).
- Aufgezeichneter Text steht nur in den Notifications an den startenden Client und in `code.export`; nie in Logs, Audit, Fehlern oder
  Dateien des Daemons. Der Daemon speichert keine Aufnahme.
- Export: redigierte Schritte werden zu Code, der das Geheimnis aus einer Umgebungsvariablen liest (`UIX_SECRET_1`, …) bzw. per
  `--text-stdin`.

### 14.5 Schritt-Modell und Protokoll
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

### 14.6 Code-Export
- **Python** (`uix-client`): `client.click(selector)`, `client.type_text(selector, text)`, … mit escapten String-Literalen.
- **C#** (`Uix.Client`): neue ergonomische Überladungen `ClickAsync(selector)`, `TypeTextAsync(selector, text)`, … (D16);
  Selektoren als Raw-String-Literale.
- **CLI:** PowerShell-Skript mit `uix click '…'` (`'` verdoppelt), Text über `--text-stdin`.
- Jeder Export beginnt mit einem Kommentar, dass ein Daemon mit `--allow-actions --allow-process …` nötig ist (Liste aus den Zielen).

### 14.7 Inspector
- Ansicht „Recorder“: Start/Pause/Resume/Stop, Schritt-Liste (bearbeitbar: Selektor, Text, Tasten, löschen, verschieben), pro Schritt
  „Editor“ (Selektor in den Selektor-Editor), Validate und Highlight, Live-Code-Export (Python/C#/PowerShell) mit Kopieren. Während der
  Aufnahme sind Pick, Anker-Pick und „Execute“ gesperrt („Dry run“ bleibt). Redigierte Schritte haben kein Textfeld. Vom Nutzer
  bearbeitete Felder bleiben bei späteren `recorder.stepUpdated` erhalten; ein Verbindungsabbruch beendet die Aufnahme, die Schritte
  bleiben zum Bearbeiten und Exportieren.
- Umgesetzt (S27): `src/inspector-web/src/recorder/recorderStore.ts` (React-frei) und `src/ui/RecorderPanel.tsx`; nur mit Capability
  `recorder` sichtbar.

## 15. Nicht-funktionale Anforderungen

### 15.1 Basis (Phase 1)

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

### 15.2 Phase 2

- `element.screenshot` für einen Full-HD-Bereich inklusive PNG ≤ 300 ms (Richtwert, gemessen in S10), kleine Elemente ≤ 50 ms.
- Fuzzy: 10 000 Vergleiche von Werten mit 64 Zeichen ≤ 100 ms (Core-Test).
- Anker: höchstens ein zusätzlicher Treiberaufruf pro Kontext und Anker-Pseudo; Generator-Budgets unverändert.
- Python: `Client.connect` gegen einen laufenden Daemon ≤ 200 ms.

### 15.3 Phase 3

- Ohne Fremdinhalt keine messbare Mehrlast: Overlay-Update p95 ≤ 50 ms, Daemon-Start ≤ 1 s, RAM im Leerlauf < 150 MB (Treiber laden
  erst bei Bedarf).
- CDP: `tree.children` ≤ 200 ms bei ≤ 500 Kindern; Hit-Test im Picker p95 ≤ 50 ms. Java: Hit-Test p95 ≤ 50 ms.
  - Befund S18: Das p95 schwankte zwischen 44 und 66 ms. Ursache waren die Hit-Tests, die auf eine neue DOM-Aufnahme warten mussten
    (Cache 300 ms, Aufnahme ~40–80 ms bei 500 Elementen).
  - Lösung: Hit-Tests starten ab halbem Alter des Snapshots die nächste Aufnahme im Hintergrund („refresh ahead“). Das Höchstalter
    von 300 ms bleibt gleich; Selektor-Suchen bleiben unverändert.
  - Danach liegt das p95 bei 20–28 ms (drei Läufe).
- Ein hängender Fremdinhalt (Renderer, EDT, MSAA-Server) blockiert weder UIA noch andere Fremdinhalte.

### 15.4 Phase 4

- Ohne Freischaltung keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB, keine Hooks außer dem Picker, Overlay-Update p95 ≤ 50 ms.
- Overhead einer Aktion ohne Warten (Guard, Planung, Audit): ≤ 30 ms. Hardware-Klick von „bereit“ bis zum injizierten Batch p95
  ≤ 100 ms.
- Polling belastet die Ziel-App höchstens mit einer Auswertung pro Intervall (§10.1.3).

### 15.5 Phase 5

- Ohne Nutzung der neuen Funktionen keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB im Leerlauf, Overlay-Update p95 ≤ 50 ms.
- Tree-Events: Latenz Änderung → Notification ≤ 500 ms; CPU des Daemons bei Event-Sturm begrenzt (Wert aus P-E1).
- OCR: Erkennung eines Full-HD-Bereichs ≤ 1 s, kleiner Bereiche ≤ 100 ms (P-O1: dichtes Full HD ~340 ms, kleine Bereiche 25–50 ms).
- Snapshot ≤ 1 s für 300 Knoten (UIA, TestApp); annotierter Screenshot ≤ 400 ms (Full HD).
- Recorder: keine spürbare Eingabeverzögerung (Hook-Callback wie beim Picker nur Channel-Schreiben).

### 15.6 Phase 6

- Ohne Extension bzw. SAP keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB, Overlay-Update p95 ≤ 50 ms.
- `web`: Hit-Test p95 ≤ 50 ms, `tree.children` ≤ 200 ms bei ≤ 500 Kindern; Native Host im Leerlauf ≤ 30 MB, ohne CPU-Last.
- SAP: Hit-Test p95 ≤ 100 ms gegen die Test-COM-App.

## 16. Abnahmekriterien

### 16.1 Phase 1

- **AK1 Picker:** In allen Apps der Testmatrix (§17.1) folgt das Overlay dem Cursor, und zwar korrekt auf zwei Monitoren mit 100 % und 150 % DPI. Ein Klick wählt das Element aus, ohne dass die Ziel-App den Klick erhält. `Esc` hinterlässt keine Hooks und kein Overlay.
- **AK2 Tree:** Nach dem Pick ist der Pfad bis zum Element aufgeklappt und das Element selektiert. Das Umschalten Control/Raw lädt den Baum korrekt neu.
- **AK3 Generator:** Jeder generierte Selektor validiert mit `count == 1` für 100 % der Elemente mit AutomationId in den TestApps und für ≥ 90 % der sichtbaren interaktiven Elemente in der übrigen Testmatrix.
- **AK4 Editor:** Syntaxfehler werden mit Position innerhalb von ≤ 300 ms nach der Eingabe angezeigt. Validate zeigt die Trefferzahl und die Treffer pro Segment, Highlight markiert alle Treffer.
- **AK5 Robustheit:** Schließt sich die Ziel-App oder hängt sie, liefert der Daemon `ElementStale` bzw. `Timeout` und bleibt benutzbar.
- **AK6 Offenheit:** `tools/smoke.py` (nur Standardbibliothek) verbindet sich, ruft `system.hello` und `selector.validate` auf und gibt das Ergebnis aus.
- **AK7 Attribut-Panel:** Nach einem Pick entspricht der Panel-Zustand exakt dem generierten Selektor. Das Umschalten eines Attributs oder Segments aktualisiert den Text in ≤ 100 ms; die Validierung folgt automatisch. Wird ein Zwischensegment abgewählt, wird der Kombinator korrekt von `>` zu `>>`.

### 16.2 Phase 1.5 (MCP)

- **AK-M1:** Claude Code findet über MCP einen Button der TestApp per Selektor, highlightet ihn und erzeugt für ein vom User gepicktes Element einen eindeutigen Selektor.
- **AK-M2:** Läuft kein Daemon, startet `uix mcp` ihn transparent. Beendet sich der Daemon, meldet das Tool einen klaren Fehler statt zu hängen.

### 16.3 Phase 2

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
  Generator erzeugt dafür `labeledby` (wo gesetzt) bzw. Anker statt reinem `:nth(n)`; AK3 (§16.1) bleibt erfüllt.
- **AK-A2 Anker-Pick:** Im Inspector fügt „Pick anchor“ einen Anker hinzu; der Text aktualisiert sich in ≤ 100 ms, die Validierung folgt.
- **AK-P1 Python:** In einem frischen venv installiert `pip install ./python` ohne weitere Pakete; ein Skript verbindet sich (mit
  Autostart), validiert, wartet per `wait_for`, nimmt einen Screenshot auf und erhält typisierte Exceptions (`SelectorSyntaxError` mit
  Position, `ElementStaleError`). Ein abgebrochener Aufruf kehrt in ≤ 100 ms zurück, auch wenn der Daemon nicht antwortet.
- **AK-P2 Typen:** Die generierten Python-Typen entsprechen dem Schema (Contract-Test, `--check`).

### 16.4 Phase 3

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

### 16.5 Phase 4

- **AK-G1 Default-Deny (S19):** Ein Daemon ohne `--allow-actions` beantwortet jede echte Aktion mit `ActionsDisabled`; `dryRun`
  liefert `policy: "actionsDisabled"`. `config.json` mit `actions` allein schaltet nicht frei. `uix mcp` ohne Flag: `tools/list`
  byte-gleich zu Phase 3. Ohne Freischaltung existiert kein Ausführer (Vertragstest über die Daemon-Komposition).
- **AK-G2 Guard (S19):** Allowlist, `processScope` (verengt nur), `blocked` (auch wenn auf der Allowlist), `guarded` (nur mit `!`),
  Client-Integrität und Ziel-Integrität (`AccessDenied`) greifen in der Reihenfolge von §11.4.
- **AK-G3 Redaction (S19):** Ein Geheimnis, das per `action.type` in ein sensibles Ziel geht (Policy `allow`) bzw. verweigert wird
  (`deny`), steht weder im Audit-Log noch in `daemon.log`, im Ergebnis oder in Fehlermeldungen (Volltextsuche); `logText` wirkt nur bei
  nicht sensiblen Zielen.
- **AK-W1 Auto-Wait (S19 gegen Fakes, S20 echt):** verzögert aktiviertes Ziel wird erst danach ausgeführt; erscheinendes Element wird
  abgewartet; bewegtes Element wartet auf Stabilität; zwei Treffer → `ambiguous` nach ~500 ms, nichts ausgeführt; Verdeckung →
  `occluded`; `$/cancelRequest` → Rückkehr ≤ 100 ms, nichts ausgeführt; `timeoutMs: 0` prüft genau einmal.
- **AK-U1 UIA semantisch (S20):** click/invoke/toggle/select/expand/type/focus gegen WPF und WinForms, ohne dass sich die
  Cursor-Position ändert und ohne dass eine **fremde** App in den Vordergrund kommt; das Fenster der Ziel-App selbst darf nach vorn
  kommen (Windows aktiviert es bei UIA-Pattern-Aufrufen auch für Hintergrund-Clients, S20-Befund, `docs/ARCHITECTURE.md` §15.3; Uix
  ruft im semantischen Modus nie `SetForegroundWindow`); ein `Invoke`, das einen modalen Dialog öffnet, liefert `dispatched: true`,
  und die Lane bleibt lesbar.
- **AK-H1 Hardware (S20, `UIX_TEST_INPUT=1`):** Klick, Doppel- und Rechtsklick mit Modifiern, Unicode-`type` (`äöü ß € 😀`) und Chords,
  geprüft über das Action-Log der TestApp; danach ist keine Taste gedrückt und der Cursor zurückgesetzt; physische Eingabe bricht ab.
- **AK-C4 CDP (S21a):** click/type/select/focus/sendKeys auf der Web-TestApp inklusive Shadow-DOM und OOPIF; ein read-only-Daemon
  schickt gegen den Fake-Browser kein Aktions-Kommando; der Funktionskatalog ist wortgleich. Cursor und Vordergrundfenster bleiben
  dabei exakt unverändert (Seiten-Events aktivieren kein Fenster).
- **AK-MS2 MSAA (S21b):** Default-Aktion, Auswahl und Wert auf der MSAA-TestApp; Hardware-Fallback bei `E_NOTIMPL`.
- **AK-J3 Java (S21b):** Default-Aktion, Text, Auswahl und Fokus auf der Swing-TestApp; Aktion mit modalem Dialog → `dispatched: true`,
  Bridge danach wieder nutzbar.
- **AK-P3 Python (S22):** pytest-E2E mit Aktionen und typisierten Exceptions; kein Text in Exceptions.
- **AK-MC1 MCP (S22):** Opt-in, Schnittmenge per `processScope`, read-only-Daemon → `isError` mit Hinweis.
- **AK-I1 Inspector (S23):** Dry-Run-Vorschau gegen einen read-only-Daemon, Ausführung gegen einen freigeschalteten.
- **AK-T3 Regression (S23):** alle Tests aus Phase 1–3 unverändert grün, NFRs unverändert.

### 16.6 Phase 5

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

### 16.7 Phase 6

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
- **AK-S3 (S30a):** Diagnosen §8.7.7; ohne `sap::`/`tech: "sap"` kein COM-Aufruf; Member-Allowlist (Contract-Test).
- **AK-S4 (S30b):** Aktionen gegen die Test-COM-App hinter dem Guard (`guarded`, OK-Code-Flag, Redaction, `dispatched`).
- **AK-S5:** manueller Prüfplan auf einer SAP-Workstation (`docs/manual-tests.md`).
- **AK-T5:** alle Tests aus Phase 1–5 unverändert grün, NFRs unverändert.

### 16.8 Verifikationsstand 1.0

- **Automatisiert erfüllt:** alle Abnahmekriterien aus §16.1–§16.7, soweit automatisierbar (Unit-, Contract-, Web-, Extension-,
  Python-, Desktop-, CLI- und MCP-Tests; Nachweise in den jeweiligen Abschnitten und in `docs/ARCHITECTURE.md` §9).
- **Opt-in-Läufe nach Ankündigung:** `UIX_TEST_INPUT=1` (alle `Category=Input`-Tests, 8/8 grün am 2026-12-09) und
  `UIX_TEST_REGISTRY=1` (echter HKCU-Test, grün; `HKCU\Software\Chromium` danach unverändert).
- **Offen bis zum Tag `v1.0.0`:** der manuelle Gesamt-Endtest von Phase 1–6 gegen das Release-Paket (`docs/manual-tests.md`:
  Schnelldurchläufe Phase 1–6, visuelle Prüfungen, Multi-Monitor/DPI, echtes Browser-Profil; AK-S5 nur auf einer SAP-Workstation).

## 17. Teststrategie

### 17.1 Testmatrix

Uix.TestApp.Wpf, Uix.TestApp.WinForms, Notepad, Rechner (UWP), Datei-Explorer, Edge (UIA-Ebene)
– jeweils auf zwei Monitoren mit 100 % und 150 % DPI.

### 17.2 Aktionen (Phase 4)

- Die Logik (Guard, Policy, Wait-Engine, Moduswahl, Tastenzuordnung, Batches, Key-Up-Garantie, Redaction) wird deterministisch getestet:
  `FakeActionDriver` (veränderlicher Zustand: aktiviert nach N Polls, erscheint nach t, bewegt sich, wird verdeckt) mit manueller Uhr,
  `FakeInputInjector` (zeichnet `INPUT`-Strukturen auf).
- Semantische Desktop-Tests (`Category=Desktop`) laufen ohne Mausbewegung gegen die TestApps.
- **Hardware-Input-Tests** tragen zusätzlich `Category=Input` und laufen nur mit `UIX_TEST_INPUT=1`, nach Ankündigung an den User.
  Vorher: Sitzung nicht gesperrt, User seit ≥ 5 s inaktiv (`GetLastInputInfo`); ein Low-Level-Hook im Testprozess bricht bei
  physischer Eingabe mit „user interfered – rerun“ ab. Ziele sind nur TestApps mit `--topmost`, verifiziert wird über ihr Action-Log.
- Daemons mit Aktionen laufen in Tests nur auf einer privaten Pipe mit `--exit-with <testhost-pid>`.

### 17.3 Phase 5

- Logik test-first gegen Fakes: Debouncer/Diff/Storm mit manueller Uhr und Fake-Event-Quelle; OCR gegen `FakeOcrEngine`;
  Snapshot-Verdichtung gegen `FakeTree`; Codegen mit Snapshot-Tests und Kompilier-/Ausführungsproben; Recorder gegen eine Fake-Hook-
  Plattform.
- Desktop (`Category=Desktop`): TestApps mit dynamischen Bereichen (S24), Canvas-Fläche (S25), Formularen (S26/S27).
- Hardware-Eingaben (`Category=Input`, nur mit `UIX_TEST_INPUT=1`): OCR-Klick, echte Recorder-Aufnahme mit markierter Eingabe
  (`dwExtraInfo`-Marker, akzeptiert nur im In-Process-`TestDaemon`).
- OCR-Tests nutzen lateinische Schrift (deutsch/englisch) und überspringen sich ohne installierte OCR-Sprache.

### 17.4 Phase 6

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

### 17.5 Testkategorien und CI

- Tests laufen über Microsoft.Testing.Platform (`global.json`), Filter per Trait. `Category=Desktop`: braucht eine entsperrte,
  interaktive Sitzung, öffnet TestApps und läuft seriell (`--max-parallel-test-modules 1`). `Category=Input`: zusätzlich echte
  Hardware-Eingaben, nur mit `UIX_TEST_INPUT=1` nach Ankündigung. `Category=Registry`: schreibt echtes HKCU, nur mit
  `UIX_TEST_REGISTRY=1`. Ohne die Variablen überspringen sich Input- und Registry-Tests selbst. `Category=Performance`:
  Zeitbudgets aus §15 ohne Desktop; lokal Teil des Unit-Laufs, in der CI ein eigener serieller Schritt mit denselben Budgets.
- **CI** (`.github/workflows/ci.yml`, `windows-latest`, bei Push auf `main` und Pull Requests): Release-Build ohne Warnungen,
  `SchemaExport --check`, Versionsgleichstand (`tools/version.ps1`), Inspector-Web und Extension (`npm ci`, `lint`, `test`, `build`),
  Python (`ruff`, `unittest` ohne Daemon), .NET-Unit- und Contract-Tests ohne `Category=Desktop|Input|Registry` sowie Packaging mit
  Smoke-Tests (`tools/package.ps1`, das am Ende `tools/smoke-release.ps1` gegen die gepackten Artefakte ausführt) und Upload der Artefakte. Desktop-, Input- und Registry-Tests laufen nur lokal auf einer
  entsperrten Desktop-Sitzung (Hosted Runner haben keinen interaktiven Desktop und dürfen weder Eingaben injizieren noch HKCU ändern).
- **Release** (`.github/workflows/release.yml`, Tags `v*`): dieselben Prüfungen und das Packaging, dann ein **Entwurfs**-Release mit
  allen Artefakten und `SHA256SUMS.txt`.

## 18. Definition of Done

### 18.1 Phase 1 und 1.5

**Phase 1:** Alle Must-Features umgesetzt. AK1–AK7 sind erfüllt. Unit- und Contract-Tests sind grün, die Desktop-Tests
lokal grün. Die Checkliste `docs/manual-tests.md` ist abgehakt. SPEC und ARCHITECTURE entsprechen dem Code.

**Phase 1.5:** AK-M1 und AK-M2 erfüllt, `.mcp.json` eingecheckt, Tool-Schemas aus dem Export generiert.

### 18.2 Phase 2

Alle Slices S10, S11, S12a, S12b, S13 umgesetzt; AK-S1…AK-P2 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-,
Desktop- und CLI-Tests grün; rein visuelle Prüfungen in `docs/manual-tests.md` gesammelt (manueller Endtest am Ende, zusammen mit dem
offenen Endtest von Phase 1); `SPEC.md`, `docs/ARCHITECTURE.md` und `CLAUDE.md` entsprechen dem Code.

### 18.3 Phase 3

Alle Slices S14–S18 umgesetzt, AK-T1…AK-X1 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Desktop- und CLI-Tests grün;
rein visuelle bzw. umgebungsabhängige Prüfungen in `docs/manual-tests.md`; SPEC, SPEC-PHASE3 und ARCHITECTURE entsprechen dem Code.

**Stand 2026-12-03: automatisiert erfüllt.**
- S14–S18 umgesetzt; AK-T1…AK-X1 durch Tests abgesichert.
- Build ohne Warnungen; `SchemaExport --check` grün.
- Web: Lint, Vitest und Build grün.
- .NET: alle Unit-, Contract-, Python-, Desktop- und CLI-Tests grün.

Offen sind:
- der gesammelte manuelle Endtest von Phase 1–3 (`docs/manual-tests.md`);
- danach die Übernahme von `docs/archive/SPEC-PHASE2.md` und dieser Spezifikation in `SPEC.md`.

### 18.4 Phase 4

Alle Slices S19–S23 (mit S21a/S21b) umgesetzt, AK-G1 … AK-T3 automatisiert abgesichert, soweit möglich (Hardware-Tests mit `UIX_TEST_INPUT=1` einmal
pro Slice nach Ankündigung); Unit-, Contract-, Desktop- und CLI-Tests grün; rein visuelle bzw. umgebungsabhängige Prüfungen (UIPI mit
einer erhöhten App, Multi-Monitor/DPI für Hardware-Klicks) in `docs/manual-tests.md`; SPEC-PHASE4, ARCHITECTURE und CLAUDE.md entsprechen
dem Code.

**Stand (2026-12-04, nach S23):** erfüllt bis auf den gesammelten manuellen Endtest. Alle Slices S19–S23 umgesetzt; AK-G1, AK-G3,
AK-W1, AK-U1, AK-C4, AK-MS2, AK-J3, AK-P3, AK-MC1, AK-I1 automatisiert (Unit/Contract, Desktop, CLI, Python, MCP, Inspector); AK-G2 mit
Fakes automatisiert, echtes UIPI manuell (S19-01); AK-H1 als `Category=Input`-Tests (nur mit `UIX_TEST_INPUT=1`, Abbruch durch
physische Eingabe gegen den Fake-Hook) plus manuell S20-02/S20-03; AK-T3: kompletter Lauf grün (1369 Unit/Contract inkl. Python,
298 Web, 287 Desktop/CLI mit 4 übersprungenen `Input`-Tests), NFRs aus §15.4 als Tests (`ActionRpcTests.NFR_…`,
`HardwareExecutorTests.NFR_…`; ohne Freischaltung keine Ausführer und keine Eingabe-Hooks). Die Cross-Tech-Akzeptanz (F22) läuft über
die Desktop-Tests pro Treiber (CLI: CDP, MSAA, Java; Python: UIA, MSAA); die Inspector-Leiste ist tech-neutral.

### 18.5 Phase 5

Alle Slices S24–S27 umgesetzt, AK-E1 … AK-T4 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-, Desktop- und
CLI-Tests grün; rein visuelle Prüfungen in `docs/manual-tests.md`; SPEC-PHASE5, ARCHITECTURE, CLAUDE.md und die Protokoll-Tabelle in
`SPEC.md` entsprechen dem Code.

**Stand (2026-12-05): automatisiert erfüllt.** S24–S27 sind umgesetzt; Build ohne Warnungen, `SchemaExport --check`, Web
(`lint`/`test`/`build`), Unit-/Contract-, Python- und die sequenzielle Desktop-/CLI-Suite sind grün (ohne `UIX_TEST_INPUT`); die
`Category=Input`-Läufe mit `UIX_TEST_INPUT=1` liefen live nach Rücksprache mit dem User (AK-O4 in S25, AK-R1 mit echten Hooks am
2026-12-05, grün in ~11 s). Offen
sind nur der gesammelte manuelle Endtest (`docs/manual-tests.md`, Schnelldurchläufe Phase 1–5) und die
Übernahme von `docs/archive/SPEC-PHASE2.md` … `-PHASE5.md` in `SPEC.md` (Abschluss-Slice S31).

### 18.6 Phase 6

Alle Slices S28–S30 umgesetzt, AK-W1 … AK-T5 automatisiert abgesichert, soweit möglich; Unit-, Contract-, Web-, Extension-, Desktop- und
CLI-Tests grün; Opt-in-Tests (`UIX_TEST_INPUT`, `UIX_TEST_REGISTRY`) einmal nach Ankündigung; manuelle Prüfungen (SAP-Workstation,
Split Screen/Sidebar, echtes Profil) in `docs/manual-tests.md`; SPEC-PHASE6, ARCHITECTURE und CLAUDE.md entsprechen dem Code.

### 18.7 Release 1.0 (S31)

- `SPEC.md` ist die eine maßgebliche Spezifikation (dieses Dokument); die Teil-Spezifikationen liegen unverändert in `docs/archive/`.
- Open-Source-Dokumentation: `README.md`, `LICENSE` (MIT), `THIRD-PARTY-NOTICES.md`, `SECURITY.md`, `CONTRIBUTING.md`, `CHANGELOG.md`.
- Einheitliche Version `1.0.0-rc.1` (§2.1), `tools/package.ps1` mit Smoke-Tests gegen die gepackten Artefakte, CI- und Release-Workflow.
- Build ohne Warnungen, `SchemaExport --check`, Web-/Extension-/Python-Prüfungen und alle .NET-Unit-/Contract-Tests grün; Desktop-Tests
  lokal grün. Keine Protokoll- und MCP-Änderung (`protocolVersion` 1, `tools/list` byte-gleich zu `*.phase5.json`).
- **Danach:** manueller Gesamt-Endtest gegen das Paket aus `artifacts/release/` (§16.8); Befunde fließen in `1.0.0-rc.2` bzw. `1.0.0`,
  erst dann der Tag `v1.0.0`.

## 19. Entscheidungen

### 19.1 Phase 4 (D1, D2)

Nach den Probes P1–P5 (`docs/ARCHITECTURE.md` §15.1) mit dem User entschieden: **D1** Vordergrund für Hardware-Tastatur ohne Umgehung
der Vordergrund-Sperre (§10.2.9), **D2** Moduswahl bei Blockade-Risiko – WinForms über die MSAA-Default-Aktion bzw. Hardware, Java-Klick
per Hardware (§10.2.8, §8.1.1, §8.4.1). Außerdem in S23: getrennte Knöpfe „Dry run“/„Execute“ im Inspector (§7.9.4).

### 19.2 Phase 5 (D0–D20)

Die Planungsentscheidungen D0–D20 (mit dem User abgestimmt, 2026-12-04) sind in die Abschnitte eingearbeitet und dort, wo sie zitiert
werden, mit ihrer Kennung markiert, u. a. **D0** Recorder nur Aufnahme + Code-Export (§3.5, §14), **D1** eigene WinRT-ABI-Interop ohne
Windows-SDK-TFM (§8.5.1), **D2/D3** Threading und Scope der UIA-Events (§12.2), **D4** Storm-Schutz (§12.3), **D6** OCR-Cache
(§8.5.4), **D9** `elementId`s nur für interaktive Knoten (§13.1), **D12** MCP-Baseline `*.phase5.json` (§13.6), **D13** gegenseitiger
Ausschluss von Picker, Recorder und Aktionen (§14.1), **D14** Text aus dem Feldwert (§14.2), **D16** ergonomische C#-Überladungen
(§14.6, §7.8). Probe-Ergebnisse: `docs/ARCHITECTURE.md` §16.1.

### 19.3 Phase 6 (E1–E12, mit dem User abgestimmt, 2026-12-05)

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

## 20. Roadmap und offene Fragen

### 20.1 Nach 1.0

Unverbindlich; gesammelt aus den offenen Fragen der Phasen (§20.3):
- Befunde aus dem manuellen Gesamt-Endtest (`1.0.0-rc.2`/`1.0.0`).
- Aktionen: `force`, Ablaufzeit der Freischaltung, benannte Java-/MSAA-Aktionen, Drag-and-Drop, `sendKeys` mit Satzzeichen über das
  Tastaturlayout des Ziels.
- Java: Helper-Prozess für 32-Bit-JVMs und echte Isolation einer dauerhaft hängenden JVM.
- SAP: Verhalten auf einer echten SAP-Workstation (ROT-Eintrag, Koordinaten von `ScreenLeft/Top`), AK-S5.
- Veröffentlichung (PyPI, Chrome Web Store/Edge Add-ons, NuGet für `Uix.Client`) – bewusst nicht Teil von 1.0.

### 20.2 Historische Roadmap (Stand `SPEC.md` v0.8)

- **Phase 2 (umgesetzt, verbindlich spezifiziert in `docs/archive/SPEC-PHASE2.md`; Übernahme in dieses Dokument nach dem Endtest):** Element-Screenshots (S10), Fuzzy-Match `~=` (S11), räumliche Anker
  und `labeledby` (S12a/S12b), Python-Client-Paket `uix-client` (S13)
- **Später (aus Phase 2 verschoben, in Phase 5 eingeplant):** UIA-Events für Auto-Refresh
- **Phase 3:** Weitere Treiber (MSAA/IA2, Java Access Bridge, Chromium/CDP, SAP GUI Scripting), Technologie-Wechsel per `tech::` (§5.3)
- **Phase 4 (umgesetzt, verbindlich spezifiziert in `docs/archive/SPEC-PHASE4.md`):** Aktions-API (click/type/sendKeys/invoke/select/focus) mit
  Auto-Waiting und Default-Deny-Sicherheitsmodell (S19–S23)
- **Phase 5 (umgesetzt, verbindlich spezifiziert in `docs/archive/SPEC-PHASE5.md`; Übernahme in dieses Dokument in S31):** UIA-Events und Live-Refresh (S24), lokaler OCR-Treiber `ocr::`
  (S25), LLM-Snapshot und Set-of-Mark-Screenshot (S26), Aktions-Recorder mit Code-Export (S27)
- **Phase 6 (geplant, verbindlich spezifiziert in `docs/archive/SPEC-PHASE6.md`):** Chrome-/Edge-Extension (Manifest V3 + Native Messaging) als
  Treiber `web::` (S28, S29a, S29b) und SAP GUI Scripting `sap::` (S30)
- **Abschluss (S31, später):** Übernahme von `docs/archive/SPEC-PHASE2..6.md` in dieses Dokument, Open-Source-`README.md`, Befunde aus dem
  manuellen Gesamt-Endtest

### 20.3 Offene Fragen der Phasen

#### 20.3.1 Phase 1

- Lizenz bzw. Open-Source-Strategie (beeinflusst nur die Auswahl der Abhängigkeiten; aktuell gilt: nur permissive Lizenzen)
- ~~Exakter Zuordnungsalgorithmus für „Text → Panel neu verknüpfen“ (§5.6)~~ – in S4 festgelegt (§5.6 „Zuordnung“); in S7 am echten Panel geprüft (Desktop-Test mit dem Inspector, Browser-Check gegen die WPF-TestApp)

- Lizenz: in S31 entschieden – **MIT** (`LICENSE`); für Abhängigkeiten gilt weiter „nur permissive Lizenzen“ (`THIRD-PARTY-NOTICES.md`).

#### 20.3.2 Phase 2

- ~~Ob `WDA_EXCLUDEFROMCAPTURE` mit Color-Key-Layered-Windows zuverlässig wirkt~~ – in S10 geklärt: ja, für Rahmen (Color-Key) und Label
  (Alpha), abgesichert durch `ScreenshotDesktopTests` mit Gegenprobe; der Hide/`DwmFlush`-Fallback war nicht nötig. Scheitert
  `SetWindowDisplayAffinity` doch einmal, schreibt der Daemon eine Warnung ins Log.
- Ob Claude Code `ImageContent` aus MCP-Tools an das Modell gibt, wird im manuellen Endtest bestätigt (S10-Eintrag in `manual-tests.md`).
- Kosten von `labeledby` in großen Formularen (zusätzlicher Roundtrip pro Element mit `LabeledBy`) – gemessen in S12a.

#### 20.3.3 Phase 3

- ~~Thread-Modell der Access Bridge und Verhalten bei hängendem EDT~~ – geklärt durch die Probe vor S14 (§8.4).
- ~~Koordinaten in same-process-iFrames~~ – geklärt: Hauptframe-Koordinaten; OOPIF lokal plus Owner-Versatz (§8.2).
- Echte Isolation einer dauerhaft hängenden JVM bräuchte einen Helper-Prozess (später, zusammen mit 32-Bit-Unterstützung).
- Ob `WindowsAccessBridge-64.dll` 32-Bit-JVMs erreicht, ist lokal nicht prüfbar (kein 32-Bit-JRE); Phase 3 behandelt 32 Bit als nicht
  unterstützt.

#### 20.3.4 Phase 4

- ~~Vordergrund für Hardware-Tastatur und Moduswahl bei modalen Dialogen~~ – nach den Probes P1–P5 (`docs/ARCHITECTURE.md` §15.1)
  entschieden: D1 (§10.2.9), D2 (§10.2.8, §8.1.1, §8.4.1).
- Später: `force`, Ablaufzeit der Freischaltung, benannte Aktionen (Java/MSAA), Drag-and-Drop, `sendKeys` mit Satzzeichen über das
  Tastaturlayout des Ziels.

#### 20.3.5 Phase 5

- ~~Genauer Storm-Schwellwert und Scope der Registrierung~~ – P-E1: > 300 Events/s pro Fenster, `Element | Children` (§12.2/§12.3).
- ~~Interop-Details und `upscale`-Default für OCR~~ – P-O1: Option B trägt, `upscale: auto` (§8.5.1/§8.5.4).
- ~~Latenz Klick → Fokus-Event → Einstufung, Hooks bei elevated Fenstern, `ToUnicodeEx` und Tottasten~~ – P-R1: Einstufung beim
  Klick in ≈ 2 ms, `ToUnicodeEx` nur mit `0x4` plus eigener Tottasten-Komposition, Hooks koexistieren; erhöhte Fenster nur manuell
  prüfbar, Ziele höherer IL werden ohnehin redigiert (`docs/ARCHITECTURE.md` §16.1).

#### 20.3.6 Phase 6

- P-W1…P-W5 sind beantwortet (`docs/ARCHITECTURE.md` §17.1).
- Wie meldet sich SAP GUI in der ROT, und meldet `ScreenLeft/Top` physisch oder logisch (nur auf einer SAP-Workstation klärbar)?

## Anhang A: Herkunft der Abschnitte

Jeder nummerierte Abschnitt der Vorgänger steht hier mit seinem neuen Ort. Verweise in Code-Kommentaren der Form
`SPEC-PHASEn §x` bzw. `SPEC §x` (Stand vor S31) lassen sich damit auflösen; die archivierten Dateien behalten ihre Nummern.

### `SPEC.md` v0.8

| alt | Titel | neu |
|---|---|---|
| §1 | Vision & Abgrenzung | §1.1 |
| §2 | Zielgruppen | §1.2 |
| §3 | Umfang Phase 1 | §3.1 |
| §4 | Akzeptanzkriterien Phase 1 | §16.1 |
| §5 | Selektor-Sprache v1 | §5 |
| §5.1 | Grammatik | §5.1 |
| §5.2 | Offene Bezeichner (Treiber-Neutralität) | §5.2 |
| §5.3 | Technologie-Präfix (reserviert für Phase 3) | §5.3 |
| §5.4 | Beispiele | §5.4 |
| §5.5 | Semantik & Generierung | §5.5 |
| §5.6 | Selector-Model (Grundlage des Attribut-Panels) | §5.6 |
| §6 | Protokoll v1 | §6 |
| §6.1 | Transport | §6.1 |
| §6.2 | DTO-Regeln | §6.2 |
| §6.3 | Typen | §6.3 |
| §6.4 | Methoden | §6.4 |
| §7 | Phase 1.5 – MCP-Server (umgesetzt in S9) | §7 |
| §7.1 | Umfang | §7.1 |
| §7.2 | Tools (read-only plus Highlight und interaktiver Pick) | §7.2 |
| §7.3 | Lebenszyklus und stdout | §7.3 |
| §7.4 | Akzeptanzkriterien Phase 1.5 | §16.2 |
| §8 | Nicht-funktionale Anforderungen | §15.1 |
| §9 | Definition of Done | §18.1 |
| §10 | Testmatrix | §17.1 |
| §11 | Roadmap (unverbindlich) | §20.2 |
| §12 | Offene Fragen | §20.3.1 |

### `docs/archive/SPEC-PHASE2.md`

| alt | Titel | neu |
|---|---|---|
| §1 | Umfang | §3.2 |
| §2 | Versionierung und Abwärtskompatibilität | §2.2 |
| §3 | Element-Screenshots (S10) | §9 |
| §3.1 | Aufnahme | §9.1 |
| §3.2 | Protokoll | §9.2 |
| §3.3 | CLI | §7.6.2 |
| §3.4 | MCP (12. Tool) | §7.4 |
| §3.5 | Inspector | §7.9.1 |
| §4 | Selektor-Sprache v2 | §5 |
| §4.1 | Grammatik (Änderungen gegenüber SPEC §5.1 fett) | §5.1.2 |
| §4.2 | Unscharfer Vergleich `~=` (S11) | §5.7 |
| §4.3 | Räumliche Anker (S12a) | §5.8 |
| §4.4 | UIA-Key `labeledby` (S12a) | §5.9 |
| §5 | Generator und SelectorModel | §5.12 |
| §5.1 | Generator (S12a, Änderungen gegenüber SPEC §5.5) | §5.12 |
| §5.2 | SelectorModel | §5.13 |
| §6 | Protokoll-Delta (Überblick) | §6.7.1 |
| §7 | CLI und MCP | §7.6.4 |
| §8 | Inspector | §7.9.2 |
| §9 | Python-Client `uix-client` (S13) | §7.7 |
| §9.1 | Paket | §7.7.1 |
| §9.2 | Transport | §7.7.2 |
| §9.3 | API und Typen | §7.7.3 |
| §9.4 | Fehler und Abbruch | §7.7.4 |
| §9.5 | Warten (`wait_for`) und pytest | §7.7.5 |
| §9.6 | Umsetzung (S13) | §7.7.6 |
| §10 | Akzeptanzkriterien Phase 2 | §16.3 |
| §11 | Nicht-funktionale Anforderungen (zusätzlich zu SPEC §8) | §15.2 |
| §12 | Definition of Done Phase 2 | §18.2 |
| §13 | Offene Fragen | §20.3.2 |

### `docs/archive/SPEC-PHASE3.md`

| alt | Titel | neu |
|---|---|---|
| §1 | Umfang | §3.3 |
| §2 | Versionierung und Kompatibilität | §2.3 |
| §3 | Treiber-Modell und Router | §4 |
| §3.1 | Treiber | §4.1 |
| §3.2 | Claims und Vorrang | §4.2 |
| §3.3 | Registry | §4.3 |
| §3.4 | Baum über Treibergrenzen (Stitching) | §4.4 |
| §3.5 | Picker und `element.fromPoint` | §4.5 |
| §4 | Selektor-Sprache v3 | §5 |
| §4.1 | Grammatik (Änderungen gegenüber SPEC-PHASE2 §4.1 fett) | §5.1.3 |
| §4.2 | Technologie-Wechsel `tech::` | §5.3.1 |
| §4.3 | Namensräume und `attr.*` | §5.10 |
| §4.4 | Präsenzfilter `[key]` | §5.11 |
| §4.5 | Räumliche Anker und Tech | §5.8.1 |
| §4.6 | Beispiele | §5.4.1 |
| §5 | Generator und SelectorModel über Tech-Grenzen | §5.14 |
| §5.1 | Kette | §5.14.1 |
| §5.2 | Generator | §5.14.2 |
| §5.3 | SelectorModel | §5.14.3 |
| §6 | CDP-Treiber (S15) | §8.2 |
| §7 | MSAA/IA2-Treiber (S16) | §8.3 |
| §8 | Java-Access-Bridge-Treiber (S17) | §8.4 |
| §9 | Protokoll-Delta | §6.7.2 |
| §10 | CLI, MCP, Python | §7.6.5 |
| §11 | Inspector (S18) | §7.9.3 |
| §12 | Akzeptanzkriterien Phase 3 | §16.4 |
| §13 | Nicht-funktionale Anforderungen (zusätzlich zu SPEC §8 und SPEC-PHASE2 §11) | §15.3 |
| §14 | Definition of Done Phase 3 | §18.3 |
| §15 | Offene Fragen | §20.3.3 |

### `docs/archive/SPEC-PHASE4.md`

| alt | Titel | neu |
|---|---|---|
| §1 | Umfang | §3.4 |
| §2 | Versionierung und Kompatibilität | §2.4 |
| §3 | Sicherheitsmodell | §11 |
| §3.1 | Bedrohungsmodell und Grundsätze | §11.1 |
| §3.2 | Freischaltung | §11.2 |
| §3.3 | Policy-Format | §11.3 |
| §3.4 | ActionGuard – Prüfreihenfolge | §11.4 |
| §3.5 | Geschützte Prozesse | §11.5 |
| §3.6 | Sensible Eingaben, Audit-Log und Redaction | §11.6 |
| §3.7 | `dryRun` | §11.7 |
| §3.8 | Sichtbarkeit | §11.8 |
| §4 | Auto-Waiting | §10.1 |
| §4.1 | Ablauf | §10.1.1 |
| §4.2 | Prüfungen pro Aktion und Modus | §10.1.2 |
| §4.3 | Zeitverhalten | §10.1.3 |
| §4.4 | Fehlercodes | §10.1.4 |
| §5 | Aktionen | §10.2 |
| §5.1 | Ziel und gemeinsame Parameter | §10.2.1 |
| §5.2 | `action.click` | §10.2.2 |
| §5.3 | `action.type` | §10.2.3 |
| §5.4 | `action.sendKeys` | §10.2.4 |
| §5.5 | `action.invoke` | §10.2.5 |
| §5.6 | `action.select` | §10.2.6 |
| §5.7 | `action.focus` | §10.2.7 |
| §5.8 | Moduswahl | §10.2.8 |
| §5.9 | Hardware-Input | §10.2.9 |
| §6 | Treiber | §8 |
| §6.1 | UIA (S20) | §8.1.1 |
| §6.2 | CDP (S21a) | §8.2.1 |
| §6.3 | MSAA/IA2 (S21b) | §8.3.1 |
| §6.4 | Java Access Bridge (S21b) | §8.4.1 |
| §7 | Protokoll-Delta | §10.3 |
| §8 | CLI (S22) | §7.6.3 |
| §9 | MCP (S22) | §7.5 |
| §10 | Python (S22) | §7.7.7 |
| §11 | Inspector (S23) | §7.9.4 |
| §12 | Akzeptanzkriterien Phase 4 | §16.5 |
| §13 | Nicht-funktionale Anforderungen | §15.4 |
| §14 | Teststrategie | §17.2 |
| §15 | Definition of Done Phase 4 | §18.4 |
| §16 | Offene Fragen | §20.3.4 |

### `docs/archive/SPEC-PHASE5.md`

| alt | Titel | neu |
|---|---|---|
| §1 | Umfang | §3.5 |
| §2 | Versionierung und Kompatibilität | §2.5 |
| §3 | Tree-Events und Live-Refresh (S24) | §12 |
| §3.1 | Watch-Modell | §12.1 |
| §3.2 | Quellen der Änderungen | §12.2 |
| §3.3 | Debouncing, Diff und Storm-Schutz | §12.3 |
| §3.4 | Lebenszyklus und Cleanup | §12.4 |
| §3.5 | Protokoll | §12.5 |
| §3.6 | Inspector „Live refresh“ | §12.6 |
| §4 | OCR-Treiber `ocr::` (S25) | §8.5 |
| §4.1 | Engine und Sprachen | §8.5.1 |
| §4.2 | Anbindung (Opt-in) | §8.5.2 |
| §4.3 | Vokabular und Identität | §8.5.3 |
| §4.4 | Aufnahme, Cache, DPI und Sichtbarkeit | §8.5.4 |
| §4.5 | Selektoren und Generator | §8.5.5 |
| §4.6 | Aktionen und Guard | §8.5.6 |
| §4.7 | Konfiguration, Status, CLI | §8.5.7 |
| §5 | LLM-Snapshot und Set-of-Mark (S26) | §13 |
| §5.1 | Auswahl und Verdichtung | §13.1 |
| §5.2 | Textformat | §13.2 |
| §5.3 | Budget | §13.3 |
| §5.4 | Set-of-Mark-Rendering | §13.4 |
| §5.5 | Protokoll | §13.5 |
| §5.6 | MCP (13. und 14. Tool) | §13.6 |
| §5.7 | CLI und Python | §13.7 |
| §6 | Aktions-Recorder mit Code-Export (S27) | §14 |
| §6.1 | Sitzung und Ausschluss | §14.1 |
| §6.2 | Erfassung und Bündelung | §14.2 |
| §6.3 | Zielauflösung | §14.3 |
| §6.4 | Datenschutz (Invariante 19) | §14.4 |
| §6.5 | Schritt-Modell und Protokoll | §14.5 |
| §6.6 | Code-Export | §14.6 |
| §6.7 | Inspector | §14.7 |
| §7 | Protokoll-Delta (Überblick) | §6.7.3 |
| §8 | Akzeptanzkriterien Phase 5 | §16.6 |
| §9 | Nicht-funktionale Anforderungen | §15.5 |
| §10 | Teststrategie | §17.3 |
| §11 | Definition of Done Phase 5 | §18.5 |
| §12 | Offene Fragen | §20.3.5 |

### `docs/archive/SPEC-PHASE6.md`

| alt | Titel | neu |
|---|---|---|
| §1 | Umfang | §3.6 |
| §2 | Versionierung und Kompatibilität | §2.6 |
| §3 | Architektur Extension ↔ Native Host ↔ Daemon | §8.6.1 |
| §4 | Native Messaging | §8.6.2 |
| §4.1 | Host und Framing | §8.6.2.1 |
| §4.2 | Installation (`uix ext`) | §8.6.2.2 |
| §4.3 | Extension-ID und Pinning | §8.6.2.3 |
| §5 | Extension (Manifest V3) | §8.6.3 |
| §5.1 | Manifest und Berechtigungen | §8.6.3.1 |
| §5.2 | Service Worker und Lebensdauer | §8.6.3.2 |
| §5.3 | Content-Scripts | §8.6.3.3 |
| §5.4 | Build | §8.6.3.4 |
| §6 | Treiber `web::` (`Uix.Driver.Web`) | §8.6.4 |
| §6.1 | Name, Vokabular, Bäume (E2) | §8.6.4.1 |
| §6.2 | Claims, Vorrang und Koexistenz mit CDP | §8.6.4.2 |
| §6.3 | Thread-Modell und Fehler | §8.6.4.3 |
| §7 | Koordinaten (E4) | §8.6.5 |
| §8 | Sicherheitsmodell | §11.9 |
| §8.1 | Bedrohungen (zusätzlich zu SPEC-PHASE4 §3.1) | §11.9.1 |
| §8.2 | Extension (Invariante 24) | §11.9.2 |
| §8.3 | Aktionen über `web` (S29a, E4) | §11.9.3 |
| §9 | `web::`-Aktionen (S29a) | §8.6.6 |
| §10 | Integration (S29b) | §8.6.7 |
| §11 | SAP-Treiber `sap::` (S30) | §8.7 |
| §11.1 | COM-Anbindung (Clean-Room, E9) | §8.7.1 |
| §11.2 | Nur explizit | §8.7.2 |
| §11.3 | Threading | §8.7.3 |
| §11.4 | Vokabular und Identität | §8.7.4 |
| §11.5 | Tabellen und Grids | §8.7.5 |
| §11.6 | Sensible Felder | §8.7.6 |
| §11.7 | Diagnosen (`driverStatus`, ohne COM) | §8.7.7 |
| §11.8 | Aktionen (S30b) | §8.7.8 |
| §12 | Protokoll-Delta | §6.7.4 |
| §13 | Teststrategie | §17.4 |
| §14 | Akzeptanzkriterien | §16.7 |
| §15 | Nicht-funktionale Anforderungen | §15.6 |
| §16 | Definition of Done Phase 6 | §18.6 |
| §17 | Entscheidungen (mit dem User abgestimmt, 2026-12-05) | §19.3 |
| §18 | Offene Fragen | §20.3.6 |

## Anhang B: Status-Zeilen der Teil-Spezifikationen

Wörtlich aus den Vorgängern (Versionsstand vor der Konsolidierung); die Abschnittsangaben darin folgen der Nummerierung des
jeweiligen Dokuments.

- **`SPEC.md`** – Status: v0.8 · 2026-12-02 · Basis für die Umsetzung (Phase 1 umgesetzt bis S8, Phase 1.5 in S9; Phase 2 in S10–S13 umgesetzt, spezifiziert in `docs/archive/SPEC-PHASE2.md`; Phase 3 ab S14, spezifiziert in `docs/archive/SPEC-PHASE3.md`)

- **`docs/archive/SPEC-PHASE2.md`** – Status: v0.6 · 2026-12-01 · Phase 2 umgesetzt (S10, S11, S12a, S12b, S13) · verbindlich für Phase 2, ergänzt `SPEC.md` (v0.7). Bei Widerspruch gilt für Phase-2-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus `SPEC.md`. Am Ende von Phase 2 wird der Inhalt in `SPEC.md` übernommen.

- **`docs/archive/SPEC-PHASE3.md`** – Status: v0.5 · 2026-12-03 · S14–S18 umgesetzt, Phase 3 automatisiert fertig (S15 präzisiert §3.2 und §6 nach Befunden in Edge 139, S16 präzisiert §7, S17 präzisiert §8, S18 präzisiert §5.2, §9–§11 und §13) · verbindlich für Phase 3, ergänzt `SPEC.md` (v0.7) und `docs/archive/SPEC-PHASE2.md` (v0.6). Bei Widerspruch gilt für Phase-3-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den beiden anderen. Die Übernahme von Phase 2 und 3 in `SPEC.md` folgt nach dem gesammelten manuellen Endtest.

- **`docs/archive/SPEC-PHASE4.md`** – Status: v0.9 · 2026-12-04 · Planung freigegeben, Probes P1–P5 eingearbeitet (D1 Vordergrund, D2 Moduswahl), S19–S23 umgesetzt (AK-U1 präzisiert, §5.9/§6.1 an S20 angeglichen, §6.2 an S21a, §6.3/§6.4 an S21b, §8–§10 an S22, §11 an S23), S21 geteilt in S21a (CDP) und S21b (MSAA + Java); **Phase 4 automatisiert fertig** (DoD-Stand §15), offen nur der gesammelte manuelle Endtest · verbindlich für Phase 4, ergänzt `SPEC.md`, `docs/archive/SPEC-PHASE2.md` und `docs/archive/SPEC-PHASE3.md`. Bei Widerspruch gilt für Phase-4-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den drei anderen.

- **`docs/archive/SPEC-PHASE5.md`** – Status: v0.3 · 2026-12-04 · Planung freigegeben (D0–D20), Probes P-E1/P-O1 ausgewertet (`docs/ARCHITECTURE.md` §16.1; §3.2, §3.3 und §4.4 präzisiert), S24 umgesetzt (§3.3 Hänger-Probe, §3.5/§3.6 Watch-Zeitpunkt) · verbindlich für Phase 5, ergänzt `SPEC.md`, `docs/archive/SPEC-PHASE2.md`, `docs/archive/SPEC-PHASE3.md` und `docs/archive/SPEC-PHASE4.md`. Bei Widerspruch gilt für Phase-5-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den vier anderen.

- **`docs/archive/SPEC-PHASE6.md`** – Status: v0.5 · 2026-12-09 · Planung mit dem User abgestimmt (Entscheidungen E1–E12, §17), Probes P-W1…P-W5 ausgewertet (`docs/ARCHITECTURE.md` §17.1: Frame-Verknüpfung per `postMessage`, Tab-Zuordnung über Render-Widgets, AK-W4 präzisiert), S28 umgesetzt (ARCHITECTURE §17.2), S29a/S29b umgesetzt (§17.3/§17.4), P-S1 ausgewertet (§17.1), S30a (SAP lesend) und S30b (SAP-Aktionen) umgesetzt (§17.5/§17.6) · verbindlich für Phase 6, ergänzt `SPEC.md` und `docs/archive/SPEC-PHASE2.md` … `docs/archive/SPEC-PHASE5.md`. Bei Widerspruch gilt für Phase-6-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert aus den anderen.
