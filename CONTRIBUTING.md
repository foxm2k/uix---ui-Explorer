# Contributing to Uix

Thanks for your interest! Uix is a Windows-only project (.NET 10, TypeScript, Python). The specification ([`SPEC.md`](SPEC.md))
and the architecture ([`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)) are written in German; code, identifiers, comments and
commit messages are in English. [`CLAUDE.md`](CLAUDE.md) collects the architecture invariants, conventions and known pitfalls –
read it before larger changes.

## Prerequisites

- Windows 11 x64 with an interactive desktop session (for the desktop tests)
- .NET SDK 10 (version pinned in `global.json`), Node.js ≥ 22.12 (CI uses 24), Python ≥ 3.11 (3.12 recommended), PowerShell 7
- Optional for some tests: Microsoft Edge (CDP tests), a JDK ≥ 17 with `javac` on `PATH` (Swing tests), Playwright Chromium in
  `%LOCALAPPDATA%\ms-playwright` (extension tests), an installed Windows OCR language (OCR tests). Tests skip themselves when
  something is missing.

## Build

```powershell
dotnet build Uix.slnx                       # Debug; also runs npm for src/inspector-web and src/browser-extension
dotnet build Uix.slnx -c Release            # what CI builds (warnings are errors)
dotnet run --project tools/SchemaExport     # regenerate protocol schema, TypeScript and Python types after a DTO change
```

Outputs land in `artifacts/bin/<Project>/<config>/` (e.g. `artifacts/bin/Uix.Cli/debug/uix.exe`). A Debug build of `Uix.Cli`
also mirrors itself to `artifacts/mcp/` for MCP hosts; `-p:SkipMcpMirror=true` skips that, `-p:SkipInspectorWeb=true` and
`-p:SkipBrowserExtension=true` skip the npm builds.

## Tests

Tests run on Microsoft.Testing.Platform, so filters use traits:

| Category | What | How |
|---|---|---|
| unit/contract (no trait) | pure logic, protocol contracts, fakes, in-process daemons | `dotnet test --solution Uix.slnx --filter-not-trait "Category=Desktop"` |
| `Category=Performance` | wall-clock budgets of the specification, no desktop needed; part of the unit run above, CI runs them in a step of their own | `dotnet test --solution Uix.slnx --filter-trait "Category=Performance" --max-parallel-test-modules 1 --ignore-exit-code 8` |
| `Category=Desktop` | opens test applications, real UI Automation/CDP/MSAA/Java; needs an unlocked interactive session, runs serially | `dotnet test --solution Uix.slnx --filter-trait "Category=Desktop" --max-parallel-test-modules 1 --ignore-exit-code 8` |
| `Category=Input` | injects real mouse/keyboard input into Uix test windows | opt-in: `UIX_TEST_INPUT=1`, keep hands off mouse and keyboard |
| `Category=Registry` | writes the real `HKCU` (one native-messaging test, cleaned up in `finally`) | opt-in: `UIX_TEST_REGISTRY=1` |

```powershell
npm --prefix src/inspector-web run lint ; npm --prefix src/inspector-web run test
npm --prefix src/browser-extension run lint ; npm --prefix src/browser-extension run test
cd python ; ruff check src tests ; ruff format --check src tests ; python -m unittest discover -s tests -t . ; cd ..
dotnet test --project tests/Uix.Python.Tests       # the Python client against test daemons
pwsh tools/version.ps1 -Check                       # one product version everywhere
python tools/third_party.py --check                 # dependency licenses + THIRD-PARTY-NOTICES.md current
pwsh tools/package.ps1                              # release artifacts and smoke tests in artifacts/release/
```

CI (`.github/workflows/ci.yml`) runs the build, the generated-code, version and license checks, the web/extension/Python
checks, the unit and contract tests and the packaging. Desktop, input and registry tests cannot run on hosted runners (no
interactive desktop; they must not inject input or change the registry) – run them locally before a pull request that touches
drivers, the daemon, the CLI or the Inspector. Purely visual checks are listed in [`docs/manual-tests.md`](docs/manual-tests.md).

Test rules: tests only drive the Uix test applications (`tests/TestApps`), never the user's apps; never start Notepad; daemons
with actions only on a private pipe with `--exit-with <own pid>`; browsers only with a temporary profile; `uix ext install`
only with `--registry-hive <temp>.dat --root <temp>`.

## Clean-room rules

- Do not copy, decompile or use as a template anything from UiPath, Ranorex or other proprietary tools – code, documentation,
  selector syntax, icons. Generally known UX concepts are fine.
- The selector syntax is our own (CSS-like, `SPEC.md` §5); do not move it towards UiPath XML or RxPath.
- IAccessible2 interfaces come from the public IA2 IDL (BSD-3-Clause). Never read or reuse other vendors' native-messaging
  hosts or extensions.
- New dependencies only under a permissive license (MIT, Apache-2.0, BSD, ISC) and after discussing them in an issue;
  build-only tools may differ if they never end up in an artifact. Run `python tools/third_party.py --write` afterwards.

## Pull request checklist

- [ ] The change follows `SPEC.md`; deviations are discussed first and the spec is updated in the same PR.
- [ ] Architecture invariants in `CLAUDE.md` hold (e.g. `Uix.Core` stays free of Windows/COM, no UI Automation call outside the
      driver's worker lanes, read-only by default, no secrets in logs).
- [ ] Protocol changes: DTO in `Uix.Protocol` → `tools/SchemaExport` → protocol table in `SPEC.md` → contract snapshots; no
      breaking change without a new `protocolVersion`. MCP `tools/list` snapshots change only on purpose.
- [ ] Tests: new logic test-first against fakes; every bug fix has a regression test; unit/contract tests green; desktop tests
      green locally when drivers, daemon, CLI or Inspector changed.
- [ ] `dotnet build Uix.slnx -c Release` without warnings, lint/format clean (`npm run lint`, `ruff`).
- [ ] Visual behaviour that cannot be automated is added to `docs/manual-tests.md`.
- [ ] User-visible changes are listed in `CHANGELOG.md` under "Unreleased".
- [ ] Commit messages in English, imperative ("Add …", "Fix …").

## Versioning and releases

The product version lives in `Directory.Build.props`; `pwsh tools/version.ps1 -Set <semver>` updates Python, npm and the
extension manifest. A `v*` tag builds the release artifacts through `.github/workflows/release.yml` and creates a **draft**
release that a maintainer publishes after the manual end test.
