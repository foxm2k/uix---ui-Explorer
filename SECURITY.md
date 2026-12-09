# Security policy

Uix reads and, when explicitly unlocked, operates the user interface of other applications. Its security model is part of
the specification ([`SPEC.md`](SPEC.md) §11, German); this page summarizes it and explains how to report a vulnerability.

## Supported versions

| Version | Supported |
|---|---|
| 1.0.x (including release candidates `1.0.0-rc.N`) | yes |
| older development builds | no |

## Reporting a vulnerability

Please **do not open a public issue** for a vulnerability. Use the repository's private vulnerability reporting
("Security" → "Report a vulnerability" on the hosting platform) or contact the maintainers privately, and include:

- the Uix version (`uix --version`) and Windows build,
- the component (daemon, a driver, CLI, Python/C# client, MCP server, Inspector, native host, browser extension),
- steps to reproduce and the impact (e.g. an action without unlock, a bypass of the process/origin allowlist, a secret in a
  log, a way for a web page to reach the daemon).

We aim to acknowledge a report within a week and to publish a fix and an advisory once it is available. Please give us a
reasonable time to fix the issue before disclosing it.

## Threat model in brief

**Trusted:** the interactive user and the programs they run at the same or a higher integrity level.
**Not trusted:** the content of the inspected applications (window titles, web pages, documents), web sites in the browser,
other browser extensions, processes at a lower integrity level or in an AppContainer, other users on the machine and the
network.

| Protection | Rule |
|---|---|
| Read-only by default | Without `uix daemon --allow-actions --allow-process <exe>…` no action executor exists. Auto-started daemons (CLI, Python, MCP, Inspector) are always read-only; `config.json` never unlocks actions. The policy is fixed at start; no RPC can widen it. |
| Local transport | JSON-RPC over a named pipe whose ACL admits only the current user; no network listener. CDP endpoints must be loopback. |
| Process allowlist | Targets must be on the allowlist; clients can only narrow it (`processScope`). Uix itself, the Inspector and logon/UAC UI are `blocked`; terminals, shells, Explorer, system tools, RDP/VM clients and SAP Logon are `guarded` (only with an explicit `!`). |
| Integrity levels | Client IL ≥ daemon IL, no AppContainer clients, target IL ≤ min(client, daemon); elevated targets → `AccessDenied`. |
| Exactly one target, at most one execution | Ambiguous selectors never act; no automatic retry or mode switch after dispatch. |
| Origins | `allowedOrigins` is checked structurally (scheme, host, port; no prefix tricks) for the page and the frame; mandatory for the `web` driver. |
| Secrets | Typed text never appears in logs, audit, errors, results, MCP output, CLI output or Python exceptions; password/OTP fields are refused by default (`--allow-sensitive-input`) and never read by snapshots, the recorder, the extension or the SAP driver. |
| Visibility | Every action flashes `uix · <action>` and is written to the audit log (`%LOCALAPPDATA%\Uix\logs\actions.log`); recording shows `● REC`. |
| Hardware input | Only after foreground, hit-test and stability checks; aborted on physical user input; every pressed key is released; never the Windows key or shell chords; never during a pick. |
| CDP | Read-only method allowlist; input methods only with a per-action grant of the guard; never navigation, free JavaScript, `Overlay.*`, `Emulation.*`. Uix never starts or configures a browser. |
| Browser extension and native host | Pinned extension id, no `externally_connectable`, no `eval`/`new Function`, no `chrome.debugger`, a fixed command list, pages are read only after the user grants site access. The native host is registered only by `uix ext install` (HKCU, own host name), accepts only the Uix extension origins (the daemon also checks that the host runs under that browser), never starts a daemon and never logs message content. |
| OCR | On-device only (`Windows.Media.Ocr`), only on explicit request. |
| SAP GUI Scripting | Only on explicit request; a fixed member allowlist (never transactions, commands, sessions or recording); the OK-code field only with a policy flag. |
| MCP | 14 read-only tools; the six action tools only with `uix mcp --allow-actions --allow-process …`, which narrows the daemon's allowlist; no recorder and no tree watch over MCP. |

## Out of scope

- Attacks by a user against their own session or by malware already running as that user at the same integrity level (it
  could drive UI Automation directly).
- Unlocking actions for broad process lists or for `guarded` processes – that is an explicit decision of the user.
- Vulnerabilities in the inspected applications, the browser, the JVM, SAP GUI or Windows itself.
