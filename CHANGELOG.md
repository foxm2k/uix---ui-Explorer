# Changelog

All notable changes to Uix are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [Semantic Versioning](https://semver.org/). The JSON-RPC protocol has its own version (`protocolVersion`,
still 1); new functions arrive as capabilities. Section numbers refer to [`SPEC.md`](SPEC.md).

## [Unreleased]

Findings of the manual end test against `1.0.0-rc.1` will be listed here.

### Fixed
- Under load the daemon or a .NET client could read the parameters or result of a JSON-RPC message from a buffer that already
  belonged to another message: a valid request failed with `InvalidParams`, or in the worst case ran with the parameters of
  another request. Every message now owns its bytes (`UixWire`).

## [1.0.0-rc.1] – 2026-12-09

First release candidate: everything from phases 1–6, consolidated specification, open-source documentation and release
packaging. All automated tests are green; the manual end test against the release package is still open (`docs/manual-tests.md`).

### Added – Release 1.0 (S31)
- One authoritative specification `SPEC.md` v1.0 (merged from `SPEC.md` v0.8 and the phase specifications, which remain in
  `docs/archive/`; appendix A maps old to new section numbers).
- `README.md`, `LICENSE` (MIT), `THIRD-PARTY-NOTICES.md` (generated and checked by `tools/third_party.py`), `SECURITY.md`,
  `CONTRIBUTING.md`, this changelog.
- One product version in `Directory.Build.props`, mirrored to Python, npm and the extension manifest (`version` 1.0.0 plus
  `version_name` 1.0.0-rc.1) by `tools/version.ps1 -Check|-Set`.
- `tools/package.ps1`: `uix-<v>-win-x64.zip` (CLI, daemon, MCP server, Inspector, native host, extension in one folder),
  `uix-extension-<v>.zip`, the Python wheel and sdist, `SHA256SUMS.txt`; optional `-SelfContained`. `tools/smoke-release.ps1`
  tests the packed artifacts (versions, `uix ext install` into a private registry hive, native host, Inspector assets,
  extension manifest, wheel in a fresh venv).
- GitHub Actions: `ci.yml` (build, generated-code/version/license checks, web, extension, Python, unit and contract tests,
  packaging with smoke tests) and `release.yml` (tags `v*` → draft release with all artifacts).

### Added – Phase 6: browser extension and SAP GUI (S28–S30)
- Chrome/Edge extension (Manifest V3) with the native host `Uix.NativeHost` as driver `web::` – same vocabulary as `cdp::`,
  pages are read only after the user grants site access in the popup; works without remote debugging (§8.6).
- `uix ext install|uninstall|status` registers the native host for Edge and Chrome (Chromium with
  `--browser chromium`; HKCU only).
- `web::` actions through the content script (`SyntheticEvents` warning), with mandatory `allowedOrigins` checked against the
  page and frame URL (§8.6.6, §11.9).
- `page.snapshot` and Set-of-Mark for `web::` content; the recorder prefers `cdp::`, then `web::`.
- SAP GUI Scripting driver `sap::` (read-only, explicit use only, fixed member allowlist, password fields never read) and SAP
  actions behind the guard (`press`, `select`, `setText`, `sendVKey`, …; OK-code field only with `actions.sap.allowOkCode`;
  SAP Logon is `guarded`) (§8.7).

### Added – Phase 5: events, OCR, AI vision, recorder (S24–S27)
- `tree.watch`/`tree.unwatch` with debounced `tree.changed` notifications (UIA events, polling fallback, storm protection,
  hang detection); "Live refresh" in the Inspector; Python `tree_watch` (§12).
- Local OCR driver `ocr::` on `Windows.Media.Ocr` (regions, lines, words; explicit use only; hardware click/focus) (§8.5).
- `page.snapshot` (compact, LLM-friendly outline with `e:N` ids for interactive elements, never sensitive values) and
  `page.annotatedScreenshot` (Set-of-Mark); CLI `uix snapshot`, `uix screenshot --annotate`; MCP tools 13 and 14 (§13).
- Action recorder (`recorder.start/pause/resume/stop`, `● REC` overlay) with stateless `code.export` to Python, C# and
  PowerShell; Inspector "Recorder" view; no replay engine (§14).

### Added – Phase 4: actions and security model (S19–S23)
- `action.click/type/sendKeys/invoke/select/focus` with auto-waiting (visible, enabled, stable, receives events, editable),
  `dryRun`, semantic and hardware modes (§10).
- Default-deny security model: `uix daemon --allow-actions --allow-process …`, policy file, `ActionGuard` (allowlist,
  `processScope`, `blocked`/`guarded` processes, integrity levels, sensitive fields), audit log with redaction, action flash
  (§11).
- Drivers: UIA patterns and Win32 hardware input, CDP input with a second allowlist stage, MSAA default action, Java Access
  Bridge actions (§8.1.1–§8.4.1).
- CLI `uix click|type|send-keys|invoke|select|focus`, Python actions and the `uix_actions` pytest fixture, six opt-in MCP
  action tools, Inspector "Test action" (§7).

### Added – Phase 3: multi-tech (S14–S18)
- Driver router with claims, tree stitching and `tech::` switches in selectors, `attr.*` namespaces, presence filters `[key]`,
  `driverStatus` in `system.hello` (§4, §5).
- Drivers `cdp::` (Chromium DevTools Protocol, read-only allowlist, shadow DOM, frames), `msaa::` (MSAA/IAccessible2) and
  `java::` (Java Access Bridge) (§8.2–§8.4).
- Inspector: driver status, tech badges, "Pick driver", "Inspect with …"; the generator offers a CDP alternative for Chromium
  content.

### Added – Phase 2: screenshots, fuzzy matching, anchors, Python (S10–S13)
- `element.screenshot`, `uix screenshot`, MCP tool `uix_element_screenshot`, preview in the Inspector (§9).
- Fuzzy operator `~=` with threshold, spatial anchors `:right-of/left-of/above/below/near(…)`, UIA key `labeledby`,
  `selector.anchor` (§5.7–§5.9).
- Python client `uix-client` (standard library only, generated types, autostart, cancellation, `wait_for`, pytest plugin)
  (§7.7).

### Added – Phase 1 and 1.5: explorer and MCP (S1–S9)
- Daemon with UIA driver (per-process worker lanes, watchdog, hang isolation), handle registry and JSON-RPC 2.0 over a named
  pipe (NDJSON) (§6).
- Live picker with highlight overlay, visual tree with views and filter, properties, multi-highlight.
- Selector language (CSS-like, offline parser with diagnostics), matcher, generator and `SelectorModel` (§5).
- CLI `uix` (`daemon`, `pick`, `tree`, `path`, `props`, `at`, `validate`, `highlight`, `generate`, `status`, `stop`).
- Inspector (WPF + WebView2 + React) with CodeMirror selector editor, attribute panel, validate and highlight.
- MCP server `uix mcp` over stdio with read-only tools (§7.1–§7.3).

[Unreleased]: #unreleased
[1.0.0-rc.1]: #100-rc1--2026-12-09
