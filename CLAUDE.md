# CLAUDE.md

Uix ist ein Clean-Room Multi-Tech UI-Explorer & Selector-Daemon für Windows.
Phase 1: UIA-Treiber, Live-Picker mit Highlight-Overlay, Visual Tree, Selektor-Editor mit Attribut-Panel, Validate/Highlight.
Phase 1.5: MCP-Server (`uix mcp`).

- **Was** gebaut wird: `SPEC.md` – verbindlich; Abweichungen erst mit dem User klären.
- **Wie** es gebaut ist: `docs/ARCHITECTURE.md`
- **Manuelle Prüfungen** (Overlay, Picker, GUI, DPI): `docs/manual-tests.md`

> Stand: Es existiert noch kein Anwendungscode. Die Befehle unten sind das Ziel-Layout und werden mit Slice 1 real.

## Befehle
- Build: `dotnet build Uix.slnx`
- Unit- & Contract-Tests: `dotnet test --filter "Category!=Desktop"`
- Desktop-Integrationstests (brauchen interaktive Desktop-Sitzung): `dotnet test --filter "Category=Desktop"`
- Daemon: `dotnet run --project src/Uix.Cli -- daemon`
- Ohne GUI prüfen: `dotnet run --project src/Uix.Cli -- pick` / `-- tree --depth 2` / `-- validate "<selector>"` / `-- highlight "<selector>"`
- MCP-Server (Phase 1.5): `dotnet run --project src/Uix.Cli -- mcp`
- Web-UI: `npm --prefix src/inspector-web run dev | build | test | lint`
- Protokoll-Typen regenerieren: `dotnet run --project tools/SchemaExport`
- Protokoll-Smoke: `python tools/smoke.py`

## Architektur-Invarianten – nicht verletzen
1. `Uix.Core` hat keine Abhängigkeit zu Windows, FlaUI oder COM. Treiber implementieren `IDriver`/`INode`.
2. Im Selektor-AST sind `role`, Attribut-Keys und `tech` **offene Strings** – keine UIA-Enums in `Uix.Core`. Die Bedeutung (bekannte Rollen/Keys, Mapping auf ControlType) liegt ausschließlich im Treiber.
3. Alle FlaUI-/UIA-Aufrufe laufen über den UIA-Worker (`UiaDispatcher`) – nie im RPC-Handler direkt, nie auf dem Win32-UI-Thread, nie in Hook-Callbacks.
4. Low-Level-Hook-Callbacks schreiben nur in den Koordinaten-Slot und kehren sofort zurück.
5. Inspector (Shell + Web) kennt nur das Protokoll. Keine Projekt-Referenz von `Uix.Inspector` oder `Uix.Mcp` auf Core/Driver/Daemon.
6. Elemente werden nur als opake `elementId` nach außen gegeben. Veraltete Elemente → Fehler `ElementStale`, niemals Crash.
7. Koordinaten sind immer physische Bildschirmpixel; der Daemon ist PerMonitorV2-aware.
8. Phase 1 ist read-only: keine Klicks/Eingaben in Ziel-Apps (einzige Ausnahme: der vom Picker geschluckte Klick).
9. Wire-Format ist echtes NDJSON: StreamJsonRpc immer mit `NewLineDelimitedMessageHandler` + `SystemTextJsonFormatter` und den gemeinsamen `UixJson.Options`. Kein `HeaderDelimitedMessageHandler`, kein Newtonsoft.
10. Protokoll-DTOs sind flach: keine Union-/Polymorphie-Typen, kein `object`/`JsonElement`, keine Tupel-Arrays. Alternativen werden als optionale Felder modelliert (`{ elementId?, rect? }`), „genau eins gesetzt“ prüft der Server (`InvalidParams`). Enums nur als String-Enums.
11. Protokolländerung = DTO in `Uix.Protocol` ändern → `tools/SchemaExport` laufen lassen → Protokoll-Tabelle in `SPEC.md` aktualisieren → Contract-Snapshots aktualisieren. Breaking Change nur mit Bump von `protocolVersion`.

## Clean-Room-Regeln
- Nichts von UiPath, Ranorex oder anderen proprietären Tools kopieren, dekompilieren oder als Vorlage nutzen (Code, Doku, Icons, Syntax). Erlaubt sind nur allgemein bekannte UX-Konzepte.
- Die Selektor-Syntax ist eigenständig (CSS-artig, siehe SPEC §5). Nicht an UiPath-XML oder RxPath annähern.
- Neue Abhängigkeiten nur mit permissiver Lizenz (MIT/Apache-2.0/BSD) und erst nach Rückfrage.

## Konventionen
- Code, Bezeichner, Kommentare, Commit-Messages: Englisch. Projektdoku und Specs: Deutsch.
- C#: `Nullable` enable, `TreatWarningsAsErrors`, file-scoped namespaces, async bis zum RPC-Rand, `CancellationToken` immer durchreichen. Gemeinsame Einstellungen in `Directory.Build.props`, Paketversionen zentral in `Directory.Packages.props`.
- P/Invoke ausschließlich via CsWin32 (`NativeMethods.txt`), kein handgeschriebenes `DllImport`.
- TypeScript: `strict`, kein `any`; Protokolltypen nur aus `src/inspector-web/src/generated/` (generiert, eingecheckt, nie von Hand editieren).
- Parser, Matcher und Generator werden test-first gegen `FakeTree` entwickelt. Jeder Bugfix bekommt einen Regressionstest.
- Gearbeitet wird in vertikalen Slices (siehe `docs/ARCHITECTURE.md` §9). Ein Slice ist fertig, wenn Build und Tests grün sind und die Einträge in `docs/manual-tests.md` ergänzt sind.

## Verifikation
- Overlay-, Picker- und GUI-Verhalten kannst du nicht selbst visuell prüfen. Sag dann explizit, was der User manuell testen soll, und pflege `docs/manual-tests.md`.
- Treiberlogik verifizierst du über die `uix`-CLI (ab Phase 1.5 auch über den `uix`-MCP-Server) gegen die TestApps (`tests/TestApps`).
- Desktop-Tests laufen nicht in Hintergrund- oder Headless-Sessions.

## Bekannte Fallstricke
- UWP: Das Top-Level-Fenster gehört `ApplicationFrameHost.exe`, nicht der App.
- Elevated Ziele sind durch UIPI blockiert → Fehler `AccessDenied` mit Hinweis.
- Hängende Ziel-Apps blockieren UIA-Aufrufe → Timeouts und Watchdog im `UiaDispatcher`, nicht umgehen.
- RuntimeIds sind nur für die Lebensdauer eines Elements stabil – nie persistieren.
- NDJSON: Nachrichten dürfen keine rohen Zeilenumbrüche enthalten → niemals `WriteIndented = true` auf dem Wire.
