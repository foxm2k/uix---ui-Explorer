# SPEC – Uix Phase 4 (Aktionen, Auto-Waiting, Sicherheitsmodell)

> **Archiviert – konsolidiert in [`SPEC.md`](../../SPEC.md)** (v1.0, S31, 2026-12-09). Dieses Dokument bleibt unverändert als historischer Stand erhalten; maßgeblich ist allein `SPEC.md`. Die Abschnittsnummern hier sind die alten – `SPEC.md` Anhang A nennt zu jedem Abschnitt den neuen Ort.

Status: v0.9 · 2026-12-04 · Planung freigegeben, Probes P1–P5 eingearbeitet (D1 Vordergrund, D2 Moduswahl), S19–S23 umgesetzt (AK-U1 präzisiert, §5.9/§6.1 an S20 angeglichen, §6.2 an S21a, §6.3/§6.4 an S21b, §8–§10 an S22, §11 an S23), S21 geteilt in S21a (CDP) und S21b (MSAA + Java); **Phase 4 automatisiert fertig** (DoD-Stand §15), offen nur der gesammelte manuelle Endtest · verbindlich für Phase 4, ergänzt `SPEC.md`, `docs/SPEC-PHASE2.md`
und `docs/SPEC-PHASE3.md`. Bei Widerspruch gilt für Phase-4-Themen dieses Dokument; alles, was hier nicht geändert wird, gilt unverändert
aus den drei anderen.

## 1. Umfang
| ID | Feature | Slice |
|----|---------|-------|
| F18 | **Sicherheitsmodell, Auto-Waiting und Protokoll:** `ActionGuard` mit Default-Deny, Policy, geschützten Prozessen, Integritätsregeln, Audit-Log mit Redaction, `dryRun`; treiberneutrale Auto-Waiting-Engine in `Uix.Core`; `action.*`-Methoden, `IActionableDriver`, `FakeActionDriver`; `dryRun` gegen echtes UIA | S19 |
| F19 | **UIA-Aktionen und Win32-Hardware-Input:** semantische UIA-Patterns ohne Mausbewegung, `SendInput` für Klick, Text und Tastenkombinationen, Moduswahl, UIPI-Erkennung, interaktive TestApps | S20 |
| F20a | **CDP-Aktionen:** zweistufige Allowlist mit `CdpActionGrant` und Funktionskatalog, Zustände, `Input.*`, `insertText`, `selectOption` | S21a |
| F20b | **MSAA/IA2- und Java-Aktionen:** `accDoDefaultAction`/`accSelect`/`put_accValue`, JAB-Aktionen hinter `IJabApi` | S21b |
| F21 | **CLI, Python, MCP:** `uix click/type/send-keys/invoke/select/focus`, ergonomische Python-Methoden und Exceptions, MCP-Action-Tools nur mit Opt-in | S22 |
| F22 | **Inspector-Sandbox und Abschluss:** „Test Action“ mit Dry-Run-Vorschau, Cross-Tech-Akzeptanz, Review, Doku-Abgleich | S23 |

**Out of scope Phase 4:** Makro-Recorder (ab Phase 5 nur als Aufnahme + Code-Export, ohne Ablaufformat und Replay im Daemon:
`docs/SPEC-PHASE5.md` §6), Drag-and-Drop, globale Hotkey-Trigger, Browser-Navigation (`Page.navigate`), UIA-Events/
Auto-Refresh, Starten von Prozessen durch Uix, benannte Java-/MSAA-Aktionen außer der Default-Aktion, eine Option `force` (Prüfungen
überspringen), Locator-Objekte im Python-Client, eine Ablaufzeit der Freischaltung (`--actions-ttl`), Aktionen ohne Ziel (z. B.
`sendKeys` an „das, was gerade fokussiert ist“).

## 2. Versionierung und Kompatibilität
- Alle Änderungen sind **additiv**. `protocolVersion` bleibt **1**, Pipe `uix.v1.<sessionId>` und `daemon.json` bleiben unverändert.
  Ein Sprung auf 2 hieße eine neue Pipe, die bestehende Clients (Inspector, `uix mcp`, installierte Python-Pakete, `tools/smoke.py`)
  nicht fänden – ohne dass sich die Bedeutung eines bestehenden Felds ändert.
- Neue Capability **`actions`**: Der Daemon kennt die `action.*`-Methoden (`dryRun` ist immer nutzbar). Ob er ausführen **darf**,
  steht in `HelloResult.actionPolicy.enabled` (§7).
- Die neuen Fehlercodes -32009 … -32012 (§4.4) kommen nur von `action.*`; ältere Clients rufen diese Methoden nie auf.
- Ein Daemon ohne Freischaltung verhält sich für jeden Client exakt wie in Phase 3 (außer der zusätzlichen Capability und dem
  optionalen Feld `actionPolicy`, die die Forward-Compat-Regeln aus SPEC-PHASE2 §2 abdecken). `uix mcp` ohne `--allow-actions` liefert
  ein byte-gleiches `tools/list` wie in Phase 3.

## 3. Sicherheitsmodell
### 3.1 Bedrohungsmodell und Grundsätze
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

### 3.2 Freischaltung
- Aktionen gibt es nur, wenn der Daemon mit **`--allow-actions`** gestartet wurde **und** eine nicht leere Prozess-Allowlist hat
  (`--allow-process` ein- oder mehrfach, sonst `actions.allowedProcesses` aus `config.json` bzw. `--policy <datei>`). Fehlt die
  Allowlist, endet der Start mit Exit-Code 2 und einer Meldung auf stderr.
- `config.json` allein schaltet **nie** frei. Der Autostart (`uix daemon --background` aus `Uix.Client`, Python, `uix mcp`, Inspector)
  übergibt `--allow-actions` nie.
- Die Policy ist für die Lebensdauer des Daemons fest. Es gibt kein RPC, das sie ändert oder lockert. Clients können pro Aufruf nur
  verengen (`processScope`, §3.4).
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

### 3.3 Policy-Format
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
  schreibung. Ein `!` am Ende bestätigt einen Prozess der Stufe `guarded` (§3.5); ohne `!` bleibt er gesperrt. Kein Platzhalter
  (`*`), keine Muster.
- **`modes`:** erlaubte Ausführungsarten (Default beide). Ohne `hardware` scheitern Aktionen, die nur per Hardware gehen, mit
  `ActionDenied modeNotAllowed`; `auto` wählt dann nie Hardware.
- **`techs`:** Treiber, für die Aktionen erlaubt sind (Default alle).
- **`sensitiveInput`:** `"deny"` (Default) oder `"allow"` (§3.6).
- **`allowedOrigins`** (nur `cdp`, optional): leer = alle Seiten des erlaubten Browser-Prozesses; sonst Präfixe der Dokument-URL
  (`http://127.0.0.1:` = beliebiger Port, `http://127.0.0.1:5000/`, `https://intranet.example/` = Standardport). Verglichen wird
  strukturell, nie als roher Textpräfix: Schema und Host exakt (ohne Groß-/Kleinschreibung), Port exakt bzw. Standardport, Pfad als
  Präfix (mit Groß-/Kleinschreibung); URLs mit Benutzerinfo (`http://127.0.0.1:x@andere.example/`) passen nie, Einträge mit
  Benutzerinfo, Query oder ungültigem Port lehnt der Start ab. **Beide** URLs müssen passen: die der Seite
  (Top-Level-Dokument) und die des Dokuments, in dem das Element liegt (Frame, auch Out-of-Process-iframe). Dokumentierte Grenze:
  Hardware-Aktionen auf UIA-Elemente in Chromium prüfen den Origin nicht.
- **`audit`:** Pfad (Default `%LOCALAPPDATA%\Uix\logs\actions.log`), Rotation, `logText` (§3.6).
- **CLI-Flags** (`--allow-process`, `--no-hardware`, `--allow-sensitive-input`, `--audit-log`, `--no-action-flash`) **ersetzen** den
  jeweiligen Wert aus der Datei. Unbekannte Schlüssel oder ungültige Werte → Start bricht mit Exit 2 ab (lieber kein Daemon als eine
  falsch verstandene Policy).

### 3.4 ActionGuard – Prüfreihenfolge
Für jeden `action.*`-Aufruf, in dieser Reihenfolge (der erste Verstoß entscheidet):
1. **Freigeschaltet?** Nein → `ActionsDisabled` (bei `dryRun`: Ergebnis mit `policy: "actionsDisabled"`, §3.7).
2. **Client:** Integritätsstufe (IL) des Client-Prozesses (`GetNamedPipeClientProcessId` → Token) ≥ IL des Daemons und kein
   AppContainer-Token; sonst `ActionDenied clientIntegrity`. Nicht ermittelbar → verweigert.
3. **Ziel auflösen** (Auto-Waiting, §4) – Mehrdeutigkeit, Nichtfinden usw. → `NotActionable`.
4. **Zielprozess bestimmen** (§3.5 „Welcher Prozess zählt“); `blocked` → `ActionDenied protectedProcess`.
5. **Allowlist ∩ `processScope`:** nicht enthalten → `ActionDenied notAllowlisted`; `guarded` ohne `!` → `ActionDenied
   protectedProcess`.
6. **Integrität des Ziels** ≤ min(Client-IL, Daemon-IL); sonst `AccessDenied` (UIPI, Meldung mit Hinweis).
7. **Tech und Modus** erlaubt (`techs`, `modes`, `allowedOrigins`); sonst `ActionDenied techNotAllowed|modeNotAllowed|originNotAllowed`.
8. **Sensible Eingabe** (§3.6): `type` in ein sensibles Feld bei `sensitiveInput: "deny"` → `ActionDenied sensitiveTarget`.
9. **Tastenkombinationen** (§5.4): gesperrter Chord → `ActionDenied blockedChord` (schon vor dem Warten, weil statisch).
10. **Hardware-Vorbedingungen** (unmittelbar vor dem Dispatch): kein aktiver Picker (`PickerBusy`), Sitzung nicht gesperrt
   (`ActionFailed desktopLocked`), Vordergrund und Hit-Test (§5.9).

Tatsächliche Auswertung: 1, 2 und 9 vor dem Auflösen; 4–8 in jeder Prüfrunde für das aufgelöste Ziel (ein Selektor kann beim Warten
ein anderes Element treffen). Der erste Verstoß in dieser Folge ist der gemeldete Grund – auch als `policy` eines `dryRun`.

`processScope` (optional in jedem Aufruf) ist eine Liste in demselben Format wie `allowedProcesses` (ohne `!`); der Daemon wertet die
Schnittmenge **mit dem aufgelösten Ziel** aus. Ein Eintrag in `processScope`, der nicht in der Allowlist steht, erweitert nichts.
Ein `guarded`-Prozess bleibt auch im `processScope` nur erlaubt, wenn die Allowlist ihn mit `!` führt.

Die Prüfungen 4–8 laufen nach jedem erfolgreichen Auflösen erneut, auch wenn sich das Ziel während des Wartens geändert hat (ein
Selektor kann im Lauf des Wartens ein anderes Element treffen).

### 3.5 Geschützte Prozesse
- **Welcher Prozess zählt:** der Prozess des **Top-Level-Fensters** des Ziels; bei UWP (`ApplicationFrameHost.exe`) der Prozess des
  App-Content-Fensters darunter (wie im Generator, SPEC §5.5). Zusätzlich darf der Prozess des Elements selbst nicht `blocked` sein.
  Beispiel WebView2: Die Elemente gehören `msedgewebview2.exe`, entscheidend ist der Host (`ms-teams.exe`); der Inspector ist so
  automatisch gesperrt. CDP-Elemente: der Browser-Prozess des Fensters, an dem die Seite andockt.
- **`blocked`** (fest, durch keine Konfiguration aufhebbar):
  - Uix selbst: der Daemon, jede `uix.exe`, `Uix.Inspector.exe` und die `msedgewebview2.exe`-Prozesse, deren Elternkette zu einem
    Inspector führt;
  - Sicherheits- und Anmelde-UI: `consent.exe`, `LogonUI.exe`, `winlogon.exe`, `csrss.exe`, `lsass.exe`, `CredentialUIBroker.exe`,
    `SecHealthUI.exe`.
- **`guarded`** (nur mit `!` in der Allowlist): Terminals und Shells (`WindowsTerminal.exe`, `OpenConsole.exe`, `conhost.exe`,
  `cmd.exe`, `powershell.exe`, `pwsh.exe`, `wsl.exe`, `bash.exe`, `mintty.exe`), `explorer.exe`, `Taskmgr.exe`, `regedit.exe`,
  `mmc.exe`, `ShellExperienceHost.exe`, `StartMenuExperienceHost.exe`, `SearchHost.exe`; seit S25 (SPEC-PHASE5 §4.6) außerdem
  Remote-Desktop- und VM-Clients (`mstsc.exe`, `msrdc.exe`, `vmconnect.exe`); seit S30b (SPEC-PHASE6 §11.8) SAP Logon, SAP Logon
  Pad und SAP GUI (`saplogon.exe`, `saplgpad.exe`, `sapgui.exe`). Grund: Eingaben dort sind Code-Ausführung, wirken auf die Shell, auf einem anderen Rechner
  bzw. starten Transaktionen in einem Geschäftssystem.
- Die Listen stehen im Code (`ProtectedProcesses`) und in dieser Spezifikation; ein Contract-Test vergleicht beide.

### 3.6 Sensible Eingaben, Audit-Log und Redaction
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
  true` steht der Text bei **nicht** sensiblen Zielen im Audit-Log. `sendKeys` besteht nur aus benannten Tasten (§5.4) und wird
  geloggt. `itemText` von `select` wird geloggt (Listeneinträge sind keine Geheimnisse; sensible Ziele haben kein `select`).
- `uix type --text-stdin` liest den Text aus stdin, damit er nicht in Kommandozeilen oder Shell-History landet.

### 3.7 `dryRun`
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
  Ist der geplante semantische Weg einer mit Blockade-Risiko (§5.8, z. B. `mode: semantic` auf WinForms ohne HWND), enthält
  `warnings` den Eintrag `TargetMayBlock` (die echte Ausführung kann dann `dispatched: true` + `TargetBusy` liefern).
- `NotActionable` (Ziel nicht eindeutig usw.) bleibt auch bei `dryRun` ein Fehler, damit Skripte dasselbe Verhalten sehen.

### 3.8 Sichtbarkeit
- Vor jeder ausgeführten Aktion zeigt der Daemon für 500 ms ein Highlight mit dem Label `uix · click` (bzw. `type`, …) auf dem Ziel
  (Default an, `flash: false` bzw. `--no-action-flash` schaltet ab). Es blockiert nichts: Overlays sind `WS_DISABLED`, klick-
  durchlässig und für Screenshots ausgeschlossen. Ein laufendes Highlight eines Clients wird dafür nicht ersetzt (eigene Overlay-Instanz).
- `uix status` und `system.hello.actionPolicy` zeigen die Policy; der Inspector zeigt „Actions enabled for …“ bzw. „Read-only“.

## 4. Auto-Waiting
### 4.1 Ablauf
```
auflösen (count == 1) → Prüfungen (§4.2) → [scrollIntoView] → stabil → Guard 4–10 → Flash → ausführen → verifizieren
```
- **Ziel:** genau eines von `elementId` oder `selector`. Nur ein Selektor kann auf das Erscheinen warten; eine veraltete `elementId`
  ergibt sofort `ElementStale` (Ids sind an die Identität gebunden).
- Der Selektor wird pro Poll vollständig ausgewertet (wie `selector.validate` mit `StopAfter = 2`); syntaktische und semantische
  Fehler kommen sofort (`SelectorSyntax` bzw. `NotActionable` mit Grund `invalidSelector` und den Diagnosen).
- Gewartet wird **nur vor** dem Dispatch. Nach dem Dispatch gibt es keinen Retry und keinen Moduswechsel (Invariante 17).

### 4.2 Prüfungen pro Aktion und Modus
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
  (§5.5) und braucht deshalb wie dieser `visible` und `receivesEvents`.
- Mit `mode: auto` werden die Prüfungen des geplanten Modus verwendet (§5.8).

### 4.3 Zeitverhalten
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

### 4.4 Fehlercodes
| Code | Name | `data.reason` |
|---|---|---|
| -32009 | `ActionsDisabled` | – (Meldung nennt den Startbefehl `uix daemon --allow-actions --allow-process <exe> --replace`) |
| -32010 | `ActionDenied` | `notAllowlisted`, `protectedProcess`, `clientIntegrity`, `sensitiveTarget`, `modeNotAllowed`, `techNotAllowed`, `originNotAllowed`, `okCodeNotAllowed` (ab S30b), `blockedChord` |
| -32011 | `NotActionable` | `notFound`, `ambiguous`, `notVisible`, `notEnabled`, `notEditable`, `notStable`, `occluded`, `noSemanticEquivalent`, `unsupported`, `invalidSelector` |
| -32012 | `ActionFailed` | `foregroundDenied`, `userInput`, `desktopLocked`, `pickerActive`, `driverError`, `cancelled`, `verifyFailed` (nur wo ausdrücklich verlangt) |

`data` ist ein flaches DTO `ActionErrorData { reason, count?, waitedMs?, process?, unmet?: string[], partial?: bool, matches?:
NodeSummary[] }`. Bestehende Codes: `ElementStale` (veraltete `elementId`), `Timeout` (Ziel-App hängt), `AccessDenied` (UIPI),
`PickerBusy` (Hardware-Aktion während eines Picks), `InvalidParams`, `SelectorSyntax`.

## 5. Aktionen
### 5.1 Ziel und gemeinsame Parameter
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
  modalen Dialog öffnet, §6). Das ist **kein** Fehler; `warnings` enthält `TargetBusy` (der Zielprozess ist per UIA bzw. – bei
  Java – die ganze Access Bridge bis zum Ende der Aktion womöglich nicht erreichbar, Probe P2).
- `verified`: Ergebnis einer Nachprüfung, wo sie möglich ist (`type`: Wert gleich dem erwarteten; `select`: Item ausgewählt; `focus`:
  Element fokussiert). Fehlt, wenn nicht prüfbar (z. B. Passwortfeld). Eine fehlgeschlagene Verifikation ist eine Warnung
  (`VerifyMismatch`), kein Fehler.

### 5.2 `action.click`
`ClickParams + button?: MouseButton = "left", clickCount?: int = 1 (1–2), modifiers?: string[] ("ctrl" | "shift" | "alt"),
offset?: Point (physische Pixel relativ zur linken oberen Ecke des Elements; Default: Mitte)`.
- **semantisch** (nur Links, einfach, ohne `modifiers`/`offset`): UIA in der Reihenfolge `Invoke` → `Toggle` → `SelectionItem.Select`
  → `ExpandCollapse` (umschalten) → `LegacyIAccessible.DoDefaultAction`; MSAA `accDoDefaultAction`; Java Default-Aktion; CDP Maus-
  Events im Seitenkontext (`Input.dispatchMouseEvent`, ohne OS-Maus).
- **hardware:** `SendInput` an der Klickstelle (§5.9).
- Rechts-, Mittel- und Doppelklick sowie `modifiers`/`offset` gibt es nur per Hardware bzw. CDP-Input.

### 5.3 `action.type`
`TypeParams + text: string (1–65536 UTF-16-Einheiten), replace?: bool = true, sensitive?: bool = false`.
- `replace: true` ersetzt den Inhalt: semantisch `Value.SetValue(text)` (UIA), `put_accValue` (MSAA), `setTextContents` (Java),
  CDP `DOM.focus` + `Input.dispatchKeyEvent` mit dem Kommando `selectAll` + `Delete` + `Input.insertText`; Hardware: Fokus, `Ctrl+A`,
  `Delete`, danach Tippen. Ist der Wert lesbar, wird nach dem Leeren auf leer geprüft (sonst `ActionFailed driverError`).
- `replace: false` hängt an: Hardware `Ctrl+End` und Tippen; semantisch nur bei lesbarem, nicht sensiblem Wert (`aktueller Wert +
  text`), sonst ist der semantische Weg nicht möglich (`auto` → Hardware).
- Hardware-Tippen: `KEYEVENTF_UNICODE` pro UTF-16-Einheit (Surrogatpaare als zwei Einheiten), `\n` als `Enter`, `\t` als `Tab`;
  in Häppchen von höchstens 32 Zeichen mit Prüfung von Vordergrund und Nutzereingabe dazwischen.
- `verified` aus dem neu gelesenen Wert (nicht bei sensiblen Zielen).

### 5.4 `action.sendKeys`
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

### 5.5 `action.invoke`
Immer semantisch (`mode: hardware` → `InvalidParams`): UIA `Invoke` (ohne Fallback auf andere Patterns), MSAA `accDoDefaultAction`,
Java Default-Aktion (erste Aktion von `getAccessibleActions`), CDP – ein `click()` ohne JS gibt es nicht, deshalb wie der semantische
Klick (`Input.dispatchMouseEvent`). Nicht unterstützt → `NotActionable unsupported`.

### 5.6 `action.select`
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
  `addAccessibleSelectionFromContext`. CDP über den festen Katalog-Eintrag `selectOption` (§6.2).
- Hardware-Fallback (`auto`): nur für Items (Klick auf das Item, ggf. nach Aufklappen per Klick auf den Container).

### 5.7 `action.focus`
UIA `SetFocus`, CDP `DOM.focus`, MSAA `accSelect(SELFLAG_TAKEFOCUS)`, Java `requestFocus`. Kein Hardware-Weg (`mode: hardware` →
`InvalidParams`). `verified` über das fokussierte Element.

### 5.8 Moduswahl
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
| click links ×1 | Pattern-Kette (§5.2); WinForms: MSAA-Default-Aktion (HWND) bzw. Hardware | `Input.dispatchMouseEvent` | `accDoDefaultAction` | Hardware (`semantic`: Default-Aktion) |
| click rechts/doppelt/Modifier/Offset | Hardware | `Input.dispatchMouseEvent` | Hardware | Hardware |
| type | `Value.SetValue` | `insertText` | `put_accValue` | `setTextContents` |
| sendKeys | Hardware | `Input.dispatchKeyEvent` | Hardware | Hardware |
| invoke | `Invoke`; WinForms mit HWND: MSAA-Default-Aktion | wie click | `accDoDefaultAction` | Default-Aktion (`TargetBusy` möglich) |
| select | Selection-Patterns | `selectOption` | `accSelect` | Selection-API |
| focus | `SetFocus` | `DOM.focus` | `accSelect(TAKEFOCUS)` | `requestFocus` |

Bei CDP gilt der Weg über `Input.*` als **semantisch** (keine OS-Maus, kein Vordergrund nötig); `mode: hardware` nutzt auch dort
`SendInput` an der physischen Stelle.

### 5.9 Hardware-Input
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
- **UIPI:** `SendInput` scheitert bei erhöhten Zielen still; deshalb prüft der Guard die Integritätsstufe vorher (§3.4 Schritt 6).
- **Gesperrte Sitzung / sicherer Desktop:** `ActionFailed desktopLocked`.

## 6. Treiber
### 6.1 UIA (S20)
- Semantische Aktionen laufen auf einem **eigenen MTA-Action-Worker** pro Aktion (nicht auf der Lane des Prozesses). Kehrt der Aufruf
  nicht innerhalb von 1 s zurück, antwortet der Daemon mit `dispatched: true` und `TargetBusy`; der Worker läuft bis zur Rückkehr
  weiter (höchstens 4 gleichzeitig, danach `ActionFailed driverError` mit Hinweis).
- **Probe P2:** Ein UIA `Invoke` auf einen WinForms-Button, der einen modalen Dialog öffnet, blockiert bis zum Schließen, und der ganze
  Prozess beantwortet solange **keine** UIA-Anfrage (auch nicht für den Dialog). Native Win32-Buttons (UIA-Proxy) und WPF kehren sofort
  zurück. Deshalb wählt `auto` für WinForms den MSAA-Weg bzw. Hardware (§5.8). `uia.msaaDefaultAction`:
  `AccessibleObjectFromWindow(hwnd, OBJID_CLIENT)` → `accDoDefaultAction(CHILDID_SELF)` auf einem eigenen STA-Thread mit Pump (kehrte im
  Probe nach ~1 s zurück, der Prozess blieb erreichbar, der Dialog per UIA bedienbar); vorher Prüfung, dass `get_accDefaultAction` nicht
  leer ist (sonst Hardware bzw. `unsupported`). Die MSAA-Aufrufe liegen im Aktions-Ausführer, nicht im Lesepfad des UIA-Treibers.
- Zustände: `IsEnabled`, `IsOffscreen`, `BoundingRectangle`, `IsKeyboardFocusable`, `HasKeyboardFocus`, `IsPassword`, unterstützte
  Patterns, `Value.IsReadOnly`, `ExpandCollapse.State` in **einem** CacheRequest (S19 für `dryRun`).
- Fehler: `E_ACCESSDENIED` → `AccessDenied`. Meldet UIA erst im Ausführer `ElementNotEnabled` bzw. `ElementNotAvailable`, kommt
  sofort `NotActionable notEnabled` bzw. `ElementStale` – der Ausführer wartet **nicht** erneut und löst nicht neu auf: Der Waiter
  hat unmittelbar davor „aktiviert“/„vorhanden“ festgestellt, und ein Retry nach begonnener Ausführung widerspräche Invariante 17.
  Vor dem Dispatch gilt unverändert §4 (nicht aktiviert → weiter warten, veraltetes Selektor-Ziel → in der nächsten Runde neu
  auflösen).

### 6.2 CDP (S21a)
- **Zweistufige Allowlist** (Invariante 13): Die Lese-Allowlist aus SPEC-PHASE3 §6 bleibt unverändert. Zusätzlich gibt es eine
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
  bzw. Text eines `contenteditable`; einzeilige Felder ohne Zeilenumbrüche). Werte sensibler Felder (§3.6) speichert die Aufnahme nie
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

### 6.3 MSAA/IA2 (S21b)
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

### 6.4 Java Access Bridge (S21b)
- `doAccessibleActions` (Default-Aktion), `setTextContents`, `requestFocus`, `addAccessibleSelectionFromContext`,
  `clearAccessibleSelectionFromContext` über `IJabApi` auf dem Aufruf-Thread mit 1-s-Wächter. Ein Aufruf, der länger braucht (z. B.
  weil die Aktion einen modalen Dialog öffnet), ergibt `dispatched: true` mit `TargetBusy`; die Bridge gilt bis zur Rückkehr als
  „busy“ (alle weiteren Java-Aufrufe → sofort `Timeout`, wie in S17), andere Treiber sind nicht betroffen.
- **Probe P5:** Aktionsnamen sind lokalisiert (`Klicken`); die Default-Aktion ist der erste Name aus `getAccessibleActions`, nie ein
  fester String. `doAccessibleActions` mit modalem Dialog blockiert die ganze DLL → `auto` klickt Java per Hardware (§5.8).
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

## 7. Protokoll-Delta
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
- Capability `actions` (S19). Fehlercodes -32009 … -32012 (§4.4).
- Jede Änderung folgt Invariante 11 (DTO → `tools/SchemaExport` → TS und Python → Protokoll-Tabelle → Contract-Snapshots) – schon in
  S19, damit die Contract-Tests grün bleiben; S22 ergänzt in Python nur die ergonomische Schicht.

## 8. CLI (S22)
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

## 9. MCP (S22)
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

## 10. Python (S22)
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

## 11. Inspector (S23)
- Kompakte Leiste „Test action“ unter dem Selektor-Editor: Aktion (`click`, `invoke`, `focus`, `type`, `send keys`, `select`), Ziel
  (Selektor im Editor – mit Auto-Waiting – oder das im Baum gewählte Element), Modus (`invoke`/`focus` ohne `hardware`), Wartezeit
  (`timeoutMs`, Default 5000) und die Parameter der Aktion (Maustaste/Doppelklick; Text mit `replace`/`append`, „Sensitive“ und
  „Show text“; Tasten; Auswahl per Text, Position oder „the target is the item“, „Add to the selection“).
- **Zwei getrennte Knöpfe** statt Checkbox + „Run“ (mit dem User abgestimmt, S23): „Dry run“ (immer verfügbar, auch auf einem
  read-only-Daemon, §3.7) und „Execute“ (nur bei `actionPolicy.enabled: true`, nie während eines Picks, Invariante 20). Es läuft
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

## 12. Akzeptanzkriterien Phase 4
- **AK-G1 Default-Deny (S19):** Ein Daemon ohne `--allow-actions` beantwortet jede echte Aktion mit `ActionsDisabled`; `dryRun`
  liefert `policy: "actionsDisabled"`. `config.json` mit `actions` allein schaltet nicht frei. `uix mcp` ohne Flag: `tools/list`
  byte-gleich zu Phase 3. Ohne Freischaltung existiert kein Ausführer (Vertragstest über die Daemon-Komposition).
- **AK-G2 Guard (S19):** Allowlist, `processScope` (verengt nur), `blocked` (auch wenn auf der Allowlist), `guarded` (nur mit `!`),
  Client-Integrität und Ziel-Integrität (`AccessDenied`) greifen in der Reihenfolge von §3.4.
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

## 13. Nicht-funktionale Anforderungen
- Ohne Freischaltung keine Mehrlast: Daemon-Start ≤ 1 s, RAM < 150 MB, keine Hooks außer dem Picker, Overlay-Update p95 ≤ 50 ms.
- Overhead einer Aktion ohne Warten (Guard, Planung, Audit): ≤ 30 ms. Hardware-Klick von „bereit“ bis zum injizierten Batch p95
  ≤ 100 ms.
- Polling belastet die Ziel-App höchstens mit einer Auswertung pro Intervall (§4.3).

## 14. Teststrategie
- Die Logik (Guard, Policy, Wait-Engine, Moduswahl, Tastenzuordnung, Batches, Key-Up-Garantie, Redaction) wird deterministisch getestet:
  `FakeActionDriver` (veränderlicher Zustand: aktiviert nach N Polls, erscheint nach t, bewegt sich, wird verdeckt) mit manueller Uhr,
  `FakeInputInjector` (zeichnet `INPUT`-Strukturen auf).
- Semantische Desktop-Tests (`Category=Desktop`) laufen ohne Mausbewegung gegen die TestApps.
- **Hardware-Input-Tests** tragen zusätzlich `Category=Input` und laufen nur mit `UIX_TEST_INPUT=1`, nach Ankündigung an den User.
  Vorher: Sitzung nicht gesperrt, User seit ≥ 5 s inaktiv (`GetLastInputInfo`); ein Low-Level-Hook im Testprozess bricht bei
  physischer Eingabe mit „user interfered – rerun“ ab. Ziele sind nur TestApps mit `--topmost`, verifiziert wird über ihr Action-Log.
- Daemons mit Aktionen laufen in Tests nur auf einer privaten Pipe mit `--exit-with <testhost-pid>`.

## 15. Definition of Done Phase 4
Alle Slices S19–S23 (mit S21a/S21b) umgesetzt, AK-G1 … AK-T3 automatisiert abgesichert, soweit möglich (Hardware-Tests mit `UIX_TEST_INPUT=1` einmal
pro Slice nach Ankündigung); Unit-, Contract-, Desktop- und CLI-Tests grün; rein visuelle bzw. umgebungsabhängige Prüfungen (UIPI mit
einer erhöhten App, Multi-Monitor/DPI für Hardware-Klicks) in `docs/manual-tests.md`; SPEC-PHASE4, ARCHITECTURE und CLAUDE.md entsprechen
dem Code.

**Stand (2026-12-04, nach S23):** erfüllt bis auf den gesammelten manuellen Endtest. Alle Slices S19–S23 umgesetzt; AK-G1, AK-G3,
AK-W1, AK-U1, AK-C4, AK-MS2, AK-J3, AK-P3, AK-MC1, AK-I1 automatisiert (Unit/Contract, Desktop, CLI, Python, MCP, Inspector); AK-G2 mit
Fakes automatisiert, echtes UIPI manuell (S19-01); AK-H1 als `Category=Input`-Tests (nur mit `UIX_TEST_INPUT=1`, Abbruch durch
physische Eingabe gegen den Fake-Hook) plus manuell S20-02/S20-03; AK-T3: kompletter Lauf grün (1369 Unit/Contract inkl. Python,
298 Web, 287 Desktop/CLI mit 4 übersprungenen `Input`-Tests), NFRs aus §13 als Tests (`ActionRpcTests.NFR_…`,
`HardwareExecutorTests.NFR_…`; ohne Freischaltung keine Ausführer und keine Eingabe-Hooks). Die Cross-Tech-Akzeptanz (F22) läuft über
die Desktop-Tests pro Treiber (CLI: CDP, MSAA, Java; Python: UIA, MSAA); die Inspector-Leiste ist tech-neutral.

## 16. Offene Fragen
- ~~Vordergrund für Hardware-Tastatur und Moduswahl bei modalen Dialogen~~ – nach den Probes P1–P5 (`docs/ARCHITECTURE.md` §15.1)
  entschieden: D1 (§5.9), D2 (§5.8, §6.1, §6.4).
- Später: `force`, Ablaufzeit der Freischaltung, benannte Aktionen (Java/MSAA), Drag-and-Drop, `sendKeys` mit Satzzeichen über das
  Tastaturlayout des Ziels.
