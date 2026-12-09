# Uix – UI explorer and selector daemon for Windows

Uix inspects the user interface of Windows applications across technologies and turns any element into a robust, readable
selector. A local daemon talks to the applications (UI Automation, Chromium, MSAA/IAccessible2, Java, OCR, a browser
extension, SAP GUI); the Inspector GUI, the `uix` CLI, a Python and a C# client and an MCP server for AI agents all speak the
same JSON-RPC protocol to it.

- **Inspect** – live picker with a highlight overlay, visual tree, properties, element screenshots, an LLM-friendly page
  snapshot and Set-of-Mark screenshots.
- **Select** – a CSS-like selector language with technology switches (`cdp::`, `java::`, …), fuzzy matching (`~=`) and
  spatial anchors (`:right-of(…)`), plus a generator that writes stable selectors for you.
- **Act, safely** – `click`, `type`, `sendKeys`, `invoke`, `select`, `focus` with auto-waiting, only on a daemon that was
  explicitly unlocked for named processes. Read-only by default.
- **Record** – capture what a user does and export it as Python, C# or PowerShell code (no replay engine, no workflow format).

Uix is a clean-room implementation: no code, documentation, syntax or assets of commercial RPA tools were used.

> **Status:** `1.0.0-rc.1` – release candidate. The authoritative specification is [`SPEC.md`](SPEC.md) (German), the
> architecture is described in [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md), the changes in [`CHANGELOG.md`](CHANGELOG.md).

<!-- Screenshots: add images under docs/images/ and reference them here. -->
| Inspector | Selector editor | Set-of-Mark |
|---|---|---|
| *screenshot placeholder* | *screenshot placeholder* | *screenshot placeholder* |

## Architecture

```mermaid
flowchart LR
    subgraph Clients
        INS["Inspector<br/>(WPF + WebView2 + React)"]
        CLI["uix CLI"]
        PY["Python client<br/>uix-client"]
        CS["C# client<br/>Uix.Client"]
        MCP["uix mcp<br/>(MCP server, stdio)"]
    end
    subgraph Daemon["uix daemon (per user session)"]
        RPC["JSON-RPC 2.0 / NDJSON<br/>\\.\pipe\uix.v1.&lt;session&gt;"]
        ROUTER["Driver router<br/>claims · stitching · tech::"]
        GUARD["ActionGuard<br/>default deny"]
        RPC --> ROUTER
        RPC --> GUARD --> ROUTER
    end
    subgraph Drivers
        UIA["uia<br/>UI Automation"]
        CDP["cdp<br/>Chromium DevTools"]
        MSAA["msaa<br/>MSAA / IA2"]
        JAVA["java<br/>Java Access Bridge"]
        OCR["ocr<br/>Windows.Media.Ocr"]
        WEB["web<br/>browser extension"]
        SAP["sap<br/>SAP GUI Scripting"]
    end
    INS & CLI & PY & CS & MCP --> RPC
    ROUTER --> UIA & CDP & MSAA & JAVA & OCR & WEB & SAP
    WEB -.bridge pipe.- NH["Uix.NativeHost<br/>(native messaging)"] -.stdio.- EXT["Chrome/Edge extension<br/>(Manifest V3)"]
```

Clients only know the protocol; elements leave the daemon as opaque ids (`e:42`). Coordinates are physical screen pixels.

## Drivers and features

| Tech | Technology | Read | Actions | Needs |
|---|---|---|---|---|
| `uia` | UI Automation (WPF, WinForms, Win32, UWP, Qt, …) | always | patterns + hardware input | – |
| `cdp` | Chromium DevTools Protocol (Chrome, Edge, Electron, WebView2) | loopback only | page input events | browser started with `--remote-debugging-port=0` and its own profile |
| `msaa` | MSAA / IAccessible2 (Firefox, Thunderbird, LibreOffice, legacy apps) | explicit `msaa::` | default action, select, value | – |
| `java` | Java Access Bridge (Swing/AWT) | yes | JAB actions, clicks via hardware | 64-bit JVM with the Access Bridge enabled |
| `ocr` | Windows OCR, fully local | explicit `ocr::` | hardware click/focus only | an installed OCR language |
| `web` | Chrome/Edge extension + native messaging | after granting site access | content-script events (`allowedOrigins` required) | `uix ext install`, extension loaded |
| `sap` | SAP GUI Scripting (COM) | explicit `sap::` | allowlisted methods, guarded | SAP GUI with scripting enabled |

| Feature | CLI | Python | C# | MCP | Inspector |
|---|---|---|---|---|---|
| Tree, properties, hit-test | `tree`, `props`, `at` | ✓ | ✓ | ✓ | ✓ |
| Live picker | `pick` | ✓ | ✓ | `uix_pick` | ✓ |
| Validate / highlight / generate selectors | `validate`, `highlight`, `generate` | ✓ | ✓ | ✓ | ✓ |
| Element screenshot, Set-of-Mark | `screenshot [--annotate]` | ✓ | ✓ | ✓ | ✓ |
| LLM snapshot | `snapshot` | ✓ | ✓ | ✓ | – |
| Live tree events | – | `tree_watch` | ✓ | – | "Live refresh" |
| Actions (opt-in) | `click`, `type`, … | ✓ | ✓ | `--allow-actions` | "Test action" |
| Recorder + code export | – | ✓ | ✓ | – | ✓ |

A selector example:

```text
window[process="msedge.exe"] >> cdp::button[attr.data-testid="save"]
window[name~="Rechnung"] >> edit:right-of(text[name="Betrag:"])
```

## Security model

Uix reads by default and never acts on its own. In short (details in [`SPEC.md`](SPEC.md) §11 and [`SECURITY.md`](SECURITY.md)):

- **Read-only by default.** Actions exist only on a daemon started with
  `uix daemon --allow-actions --allow-process <exe>…`. Auto-started daemons (CLI, Python, MCP, Inspector) are always read-only,
  and no configuration file can unlock actions.
- **Allowlists everywhere.** Processes must be on the allowlist; clients can only narrow it (`processScope`). Uix itself and
  logon/UAC UI are never reachable; terminals, shells, Explorer, RDP/VM clients and SAP Logon only with an explicit `!`. Web
  actions need `allowedOrigins`, checked for the page and the frame.
- **Integrity levels.** A client never acts above its own level; elevated targets are refused.
- **Secrets stay secret.** Typed text never appears in logs, errors, results or MCP output; password/OTP fields are refused by
  default and never read by snapshots, the recorder, the extension or the SAP driver.
- **Visible.** Every action flashes `uix · <action>` on the target and is written to an audit log; a recording shows `● REC`.
- **Local only.** The daemon listens on a named pipe restricted to the current user; CDP is loopback only; OCR is on-device.
- **Browser extension.** Pinned extension id, no external messaging, no `eval`, no `chrome.debugger`, reads a site only after the
  user granted access in its popup. The native host is registered only by `uix ext install` (HKCU) and never starts a daemon.
- **MCP.** 14 read-only tools; the six action tools appear only with `uix mcp --allow-actions --allow-process …`.

## Quickstart

Requirements: Windows 11 x64 and the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (not
needed for a `-SelfContained` package). Unzip `uix-<version>-win-x64.zip` and put the folder on `PATH`, or use a source build
(below).

### Inspector

```powershell
.\Uix.Inspector.exe            # starts a read-only daemon if none is running
```

Click **Pick**, hover over any application and click the element: the tree reveals it, the properties panel shows it, the
selector editor gets a generated selector you can validate, refine in the attribute panel and highlight.

### CLI

```powershell
uix tree --depth 2                                   # top-level windows
uix at 800 400                                       # element at a physical screen point
uix validate 'window[name~="Editor"] >> button' --highlight
uix generate e:12                                    # robust selector for an element id
uix screenshot e:12 --out button.png
uix snapshot 'window[process="myapp.exe"]'           # compact outline with e:N ids
uix status                                           # version, drivers, action policy
```

Actions, only against a daemon you started yourself for named processes:

```powershell
uix daemon --allow-actions --allow-process myapp.exe   # keep it running in a separate terminal
uix click 'window[process="myapp.exe"] >> button[name="OK"]' --dry-run
uix type 'window[process="myapp.exe"] >> edit[aid="Search"]' "hello"
```

### Python

```powershell
pip install uix_client-<version>-py3-none-any.whl     # or, from a checkout: pip install ./python
```

```python
import uix

with uix.connect() as client:                      # starts a read-only daemon if needed
    button = client.wait_for('window[process="myapp.exe"] >> button[name~="Save"]', timeout=10)
    open("button.png", "wb").write(client.element_screenshot(element_id=button.element_id).png_bytes())
    print(client.snapshot('window[process="myapp.exe"]').text)
```

Pure standard library, Python ≥ 3.11. Actions (`client.click`, `type_text`, `send_keys`, `invoke`, `select`, `focus`) and a pytest
plugin (`uix.pytest`) are described in [`python/README.md`](python/README.md).

### Claude Code / MCP

```json
{
  "mcpServers": {
    "uix": { "type": "stdio", "command": "C:\\Tools\\uix\\uix.exe", "args": ["mcp"] }
  }
}
```

Put this into `.mcp.json` (Claude Code) or the MCP configuration of your client. The server offers 14 read-only tools (tree,
properties, selectors, highlight, pick, screenshots, snapshot, Set-of-Mark). Action tools need
`"args": ["mcp", "--allow-actions", "--allow-process", "myapp.exe"]` and a daemon started with the same allowlist.

### Browser extension (`web::`)

```powershell
uix ext install                 # registers the native host for Edge and Chrome (HKCU only)
```

Then load the unpacked extension from the `extension\` folder of the package (`edge://extensions` or `chrome://extensions`,
developer mode, "Load unpacked"; or use `uix-extension-<version>.zip`), open its popup and grant access to the sites Uix may
read. `uix ext status` shows the registration and the connected browser sessions; `uix ext uninstall` removes it. For Chromium
with remote debugging, the `cdp` driver works without the extension.

## Build, test, develop

Prerequisites: .NET SDK 10 (see `global.json`), Node.js ≥ 22.12 (CI uses 24), Python 3.11+ (3.12 recommended), Windows 11 x64.

```powershell
dotnet build Uix.slnx                    # also builds the Inspector frontend and the extension via npm
dotnet test --solution Uix.slnx --filter-not-trait "Category=Desktop"          # unit and contract tests
dotnet test --solution Uix.slnx --filter-trait "Category=Desktop" --max-parallel-test-modules 1 --ignore-exit-code 8
npm --prefix src/inspector-web run test ; npm --prefix src/browser-extension run test
cd python; python -m unittest discover -s tests -t .; cd ..   # Python client (daemon tests skip themselves)
dotnet run --project tools/SchemaExport -- --check          # generated protocol types are current
pwsh tools/version.ps1 -Check                               # one version everywhere
pwsh tools/package.ps1                                      # release artifacts + smoke tests → artifacts/release/
```

Desktop tests open small test applications and need an unlocked interactive session; tests that inject real input or write
the real registry are opt-in (`UIX_TEST_INPUT=1`, `UIX_TEST_REGISTRY=1`). See [`CONTRIBUTING.md`](CONTRIBUTING.md) for the test
categories, the clean-room rules and the pull request checklist, and [`docs/manual-tests.md`](docs/manual-tests.md) for the
visual checks.

Repository layout: `src/` (daemon, drivers, clients, Inspector, native host, extension), `tests/`, `python/`, `protocol/schema/`
(exported JSON schemas), `tools/` (schema export, versioning, packaging), `docs/`.

## License

MIT – see [`LICENSE`](LICENSE). Third-party components: [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
