# Uix – UI-Explorer und Selektor-Daemon für Windows

[![CI](https://github.com/foxm2k/uix---ui-Explorer/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/foxm2k/uix---ui-Explorer/actions/workflows/ci.yml)
[![Version](https://img.shields.io/badge/version-1.0.0--rc.1-orange)](CHANGELOG.md)
[![Lizenz: MIT](https://img.shields.io/badge/Lizenz-MIT-green)](LICENSE)
[![Plattform](https://img.shields.io/badge/Plattform-Windows%2011%20x64-0078D6?logo=windows11&logoColor=white)](#schnellstart)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/download/dotnet/10.0)
[![Python ≥ 3.11](https://img.shields.io/badge/Python-%E2%89%A5%203.11-3776AB?logo=python&logoColor=white)](python/README.md)
[![Node.js ≥ 22.12](https://img.shields.io/badge/Node.js-%E2%89%A5%2022.12-5FA04E?logo=nodedotjs&logoColor=white)](#bauen-testen-entwickeln)
[![TypeScript](https://img.shields.io/badge/TypeScript-strict-3178C6?logo=typescript&logoColor=white)](src/inspector-web)
[![Protokoll](https://img.shields.io/badge/Protokoll-JSON--RPC%202.0%20%2F%20NDJSON-555555)](SPEC.md)
[![MCP](https://img.shields.io/badge/MCP-14%20Lese--Tools-8A2BE2)](#claude-code--mcp)
[![Browser-Extension](https://img.shields.io/badge/Chrome%20%2F%20Edge-Manifest%20V3-4285F4?logo=googlechrome&logoColor=white)](#browser-extension-web)
[![Treiber](https://img.shields.io/badge/Treiber-UIA%20%C2%B7%20CDP%20%C2%B7%20MSAA%20%C2%B7%20Java%20%C2%B7%20OCR%20%C2%B7%20Web%20%C2%B7%20SAP-informational)](#treiber-und-funktionen)

Uix untersucht die Oberfläche von Windows-Anwendungen über Technologiegrenzen hinweg und macht aus jedem Element einen robusten,
lesbaren Selektor. Ein lokaler Daemon spricht mit den Anwendungen (UI Automation, Chromium, MSAA/IAccessible2, Java, OCR, eine
Browser-Extension, SAP GUI); die Inspector-GUI, die `uix`-CLI, ein Python- und ein C#-Client sowie ein MCP-Server für KI-Agenten
sprechen alle dasselbe JSON-RPC-Protokoll mit ihm.

- **Untersuchen** – Live-Picker mit Highlight-Overlay, visueller Baum, Properties, Element-Screenshots, ein LLM-freundlicher
  Seiten-Snapshot und Set-of-Mark-Screenshots.
- **Selektieren** – eine CSS-artige Selektorsprache mit Technologiewechseln (`cdp::`, `java::`, …), unscharfen Treffern (`~=`)
  und räumlichen Ankern (`:right-of(…)`), dazu ein Generator, der stabile Selektoren für dich schreibt.
- **Sicher handeln** – `click`, `type`, `sendKeys`, `invoke`, `select`, `focus` mit Auto-Waiting, nur auf einem Daemon, der
  ausdrücklich für benannte Prozesse freigeschaltet wurde. Standardmäßig nur lesend.
- **Aufzeichnen** – erfassen, was ein Nutzer tut, und als Python-, C#- oder PowerShell-Code exportieren (keine Replay-Engine,
  kein Ablaufformat).

Uix ist eine Clean-Room-Implementierung: Es wurden weder Code noch Dokumentation, Syntax oder Assets kommerzieller RPA-Werkzeuge
verwendet.

> **Status:** `1.0.0-rc.1` – Release Candidate. Die maßgebliche Spezifikation ist [`SPEC.md`](SPEC.md), die Architektur steht in
> [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md), die Änderungen in [`CHANGELOG.md`](CHANGELOG.md).

<!-- Screenshots: Bilder unter docs/images/ ablegen und hier verlinken. -->
| Inspector | Selektor-Editor | Set-of-Mark |
| --- | --- | --- |
| *Platzhalter für Screenshot* | *Platzhalter für Screenshot* | *Platzhalter für Screenshot* |

## Architektur

```mermaid
flowchart LR
    subgraph Clients
        INS["Inspector<br/>(WPF + WebView2 + React)"]
        CLI["uix-CLI"]
        PY["Python-Client<br/>uix-client"]
        CS["C#-Client<br/>Uix.Client"]
        MCP["uix mcp<br/>(MCP-Server, stdio)"]
    end
    subgraph Daemon["uix daemon (pro Benutzersitzung)"]
        RPC["JSON-RPC 2.0 / NDJSON<br/>\\.\pipe\uix.v1.&lt;session&gt;"]
        ROUTER["Treiber-Router<br/>Claims · Stitching · tech::"]
        GUARD["ActionGuard<br/>Default-Deny"]
        RPC --> ROUTER
        RPC --> GUARD --> ROUTER
    end
    subgraph Treiber
        UIA["uia<br/>UI Automation"]
        CDP["cdp<br/>Chromium DevTools"]
        MSAA["msaa<br/>MSAA / IA2"]
        JAVA["java<br/>Java Access Bridge"]
        OCR["ocr<br/>Windows.Media.Ocr"]
        WEB["web<br/>Browser-Extension"]
        SAP["sap<br/>SAP GUI Scripting"]
    end
    INS & CLI & PY & CS & MCP --> RPC
    ROUTER --> UIA & CDP & MSAA & JAVA & OCR & WEB & SAP
    WEB -.Bridge-Pipe.- NH["Uix.NativeHost<br/>(Native Messaging)"] -.stdio.- EXT["Chrome/Edge-Extension<br/>(Manifest V3)"]
```

Clients kennen nur das Protokoll; Elemente verlassen den Daemon als opake IDs (`e:42`). Koordinaten sind physische
Bildschirmpixel.

## Treiber und Funktionen

| Tech | Technologie | Lesen | Aktionen | Voraussetzung |
| --- | --- | --- | --- | --- |
| `uia` | UI Automation (WPF, WinForms, Win32, UWP, Qt, …) | immer | Patterns + Hardware-Input | – |
| `cdp` | Chromium DevTools Protocol (Chrome, Edge, Electron, WebView2) | nur Loopback | Eingabe-Events der Seite | Browser mit `--remote-debugging-port=0` und eigenem Profil gestartet |
| `msaa` | MSAA / IAccessible2 (Firefox, Thunderbird, LibreOffice, Altanwendungen) | explizit `msaa::` | Default-Aktion, Auswahl, Wert | – |
| `java` | Java Access Bridge (Swing/AWT) | ja | JAB-Aktionen, Klicks per Hardware | 64-Bit-JVM mit aktivierter Access Bridge |
| `ocr` | Windows-OCR, vollständig lokal | explizit `ocr::` | nur Hardware-Klick/-Fokus | eine installierte OCR-Sprache |
| `web` | Chrome/Edge-Extension + Native Messaging | nach Freigabe der Website | Events über das Content-Script (`allowedOrigins` Pflicht) | `uix ext install`, Extension geladen |
| `sap` | SAP GUI Scripting (COM) | explizit `sap::` | Methoden aus einer Allowlist, `guarded` | SAP GUI mit aktiviertem Scripting |

| Funktion | CLI | Python | C# | MCP | Inspector |
| --- | --- | --- | --- | --- | --- |
| Baum, Properties, Hit-Test | `tree`, `props`, `at` | ✓ | ✓ | ✓ | ✓ |
| Live-Picker | `pick` | ✓ | ✓ | `uix_pick` | ✓ |
| Selektoren prüfen / hervorheben / erzeugen | `validate`, `highlight`, `generate` | ✓ | ✓ | ✓ | ✓ |
| Element-Screenshot, Set-of-Mark | `screenshot [--annotate]` | ✓ | ✓ | ✓ | ✓ |
| LLM-Snapshot | `snapshot` | ✓ | ✓ | ✓ | – |
| Live-Baum-Events | – | `tree_watch` | ✓ | – | „Live refresh“ |
| Aktionen (opt-in) | `click`, `type`, … | ✓ | ✓ | `--allow-actions` | „Test action“ |
| Recorder + Code-Export | – | ✓ | ✓ | – | ✓ |

Selektor-Beispiele:

```text
window[process="msedge.exe"] >> cdp::button[attr.data-testid="save"]
window[name~="Rechnung"] >> edit:right-of(text[name="Betrag:"])
```

## Sicherheitsmodell

Uix liest standardmäßig nur und handelt nie von sich aus. Kurz gefasst (Details in [`SPEC.md`](SPEC.md) §11 und
[`SECURITY.md`](SECURITY.md)):

- **Standardmäßig nur lesend.** Aktionen gibt es nur auf einem Daemon, der mit
  `uix daemon --allow-actions --allow-process <exe>…` gestartet wurde. Per Autostart gestartete Daemons (CLI, Python, MCP,
  Inspector) sind immer read-only, und keine Konfigurationsdatei kann Aktionen freischalten.
- **Allowlists überall.** Prozesse müssen auf der Allowlist stehen; Clients können sie nur verengen (`processScope`). Uix selbst
  und Anmelde-/UAC-Oberflächen sind nie erreichbar; Terminals, Shells, Explorer, RDP-/VM-Clients und SAP Logon nur mit einem
  ausdrücklichen `!`. Web-Aktionen brauchen `allowedOrigins`, geprüft für Seite und Frame.
- **Integritätsstufen.** Ein Client handelt nie oberhalb seiner eigenen Stufe; erhöhte (elevated) Ziele werden abgelehnt.
- **Geheimnisse bleiben geheim.** Getippter Text erscheint nie in Logs, Fehlern, Ergebnissen oder MCP-Ausgaben; Passwort-/OTP-Felder
  werden standardmäßig abgelehnt und nie von Snapshots, dem Recorder, der Extension oder dem SAP-Treiber gelesen.
- **Sichtbar.** Jede Aktion blendet `uix · <aktion>` am Ziel ein und landet im Audit-Log; eine Aufnahme zeigt `● REC`.
- **Nur lokal.** Der Daemon lauscht auf einer Named Pipe, die auf den aktuellen Benutzer beschränkt ist; CDP nur über Loopback;
  OCR läuft auf dem Gerät.
- **Browser-Extension.** Feste Extension-ID, kein externes Messaging, kein `eval`, kein `chrome.debugger`; sie liest eine Website
  erst, nachdem der Nutzer sie im Popup freigegeben hat. Den Native Host registriert nur `uix ext install` (HKCU), und er startet
  nie einen Daemon.
- **MCP.** 14 Lese-Tools; die sechs Aktions-Tools erscheinen nur mit `uix mcp --allow-actions --allow-process …`.

## Schnellstart

Voraussetzungen: Windows 11 x64 und die [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (für ein
`-SelfContained`-Paket nicht nötig). `uix-<version>-win-x64.zip` entpacken und den Ordner in den `PATH` aufnehmen oder einen
Build aus dem Quellcode nutzen (siehe unten).

### Inspector

```powershell
.\Uix.Inspector.exe            # startet einen read-only Daemon, falls keiner läuft
```

**Pick** anklicken, mit der Maus über eine beliebige Anwendung fahren und das Element anklicken: Der Baum klappt bis zu ihm auf,
das Property-Panel zeigt es, und der Selektor-Editor erhält einen generierten Selektor, den du prüfen, im Attribut-Panel
verfeinern und hervorheben kannst.

### CLI

```powershell
uix tree --depth 2                                   # Top-Level-Fenster
uix at 800 400                                       # Element an einem physischen Bildschirmpunkt
uix validate 'window[name~="Editor"] >> button' --highlight
uix generate e:12                                    # robuster Selektor für eine Element-ID
uix screenshot e:12 --out button.png
uix snapshot 'window[process="myapp.exe"]'           # kompakte Gliederung mit e:N-IDs
uix status                                           # Version, Treiber, Aktions-Policy
```

Aktionen, nur gegen einen selbst gestarteten Daemon für benannte Prozesse:

```powershell
uix daemon --allow-actions --allow-process myapp.exe   # in einem eigenen Terminal laufen lassen
uix click 'window[process="myapp.exe"] >> button[name="OK"]' --dry-run
uix type 'window[process="myapp.exe"] >> edit[aid="Search"]' "hallo"
```

### Python

```powershell
pip install uix_client-<version>-py3-none-any.whl     # oder aus einem Checkout: pip install ./python
```

```python
import uix

with uix.connect() as client:                      # startet bei Bedarf einen read-only Daemon
    button = client.wait_for('window[process="myapp.exe"] >> button[name~="Save"]', timeout=10)
    open("button.png", "wb").write(client.element_screenshot(element_id=button.element_id).png_bytes())
    print(client.snapshot('window[process="myapp.exe"]').text)
```

Nur Standardbibliothek, Python ≥ 3.11. Aktionen (`client.click`, `type_text`, `send_keys`, `invoke`, `select`, `focus`) und ein
pytest-Plugin (`uix.pytest`) sind in [`python/README.md`](python/README.md) beschrieben.

### Claude Code / MCP

```json
{
  "mcpServers": {
    "uix": { "type": "stdio", "command": "C:\\Tools\\uix\\uix.exe", "args": ["mcp"] }
  }
}
```

Das gehört in `.mcp.json` (Claude Code) bzw. in die MCP-Konfiguration deines Clients. Der Server bietet 14 Lese-Tools (Baum,
Properties, Selektoren, Highlight, Pick, Screenshots, Snapshot, Set-of-Mark). Aktions-Tools brauchen
`"args": ["mcp", "--allow-actions", "--allow-process", "myapp.exe"]` und einen Daemon, der mit derselben Allowlist gestartet wurde.

### Browser-Extension (`web::`)

```powershell
uix ext install                 # registriert den Native Host für Edge und Chrome (nur HKCU)
```

Danach die entpackte Extension aus dem Ordner `extension\` des Pakets laden (`edge://extensions` bzw. `chrome://extensions`,
Entwicklermodus, „Entpackte Erweiterung laden“; alternativ `uix-extension-<version>.zip`), ihr Popup öffnen und die Websites
freigeben, die Uix lesen darf. `uix ext status` zeigt die Registrierung und die verbundenen Browser-Sitzungen; `uix ext uninstall`
entfernt sie. Für Chromium mit Remote-Debugging funktioniert der Treiber `cdp` auch ohne Extension.

## Bauen, testen, entwickeln

Voraussetzungen: .NET SDK 10 (siehe `global.json`), Node.js ≥ 22.12 (die CI nutzt 24), Python 3.11+ (3.12 empfohlen),
Windows 11 x64.

```powershell
dotnet build Uix.slnx                    # baut per npm auch das Inspector-Frontend und die Extension
dotnet test --solution Uix.slnx --filter-not-trait "Category=Desktop"          # Unit- und Contract-Tests
dotnet test --solution Uix.slnx --filter-trait "Category=Desktop" --max-parallel-test-modules 1 --ignore-exit-code 8
npm --prefix src/inspector-web run test ; npm --prefix src/browser-extension run test
cd python; python -m unittest discover -s tests -t .; cd ..   # Python-Client (Daemon-Tests überspringen sich selbst)
dotnet run --project tools/SchemaExport -- --check          # generierte Protokolltypen sind aktuell
pwsh tools/version.ps1 -Check                               # überall dieselbe Version
pwsh tools/package.ps1                                      # Release-Artefakte + Smoke-Tests → artifacts/release/
```

Desktop-Tests öffnen kleine Test-Anwendungen und brauchen eine entsperrte, interaktive Sitzung; Tests, die echte Eingaben
injizieren oder in die echte Registry schreiben, sind opt-in (`UIX_TEST_INPUT=1`, `UIX_TEST_REGISTRY=1`). Testkategorien,
Clean-Room-Regeln und die Checkliste für Pull Requests stehen in [`CONTRIBUTING.md`](CONTRIBUTING.md), die visuellen Prüfungen in
[`docs/manual-tests.md`](docs/manual-tests.md).

Aufbau des Repositorys: `src/` (Daemon, Treiber, Clients, Inspector, Native Host, Extension), `tests/`, `python/`,
`protocol/schema/` (exportierte JSON-Schemas), `tools/` (Schema-Export, Versionierung, Packaging), `docs/`.

## Lizenz

MIT – siehe [`LICENSE`](LICENSE). Komponenten Dritter: [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
