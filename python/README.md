# uix-client – Python-Client für den Uix-Daemon

Reines Python ≥ 3.11 (nur Standardbibliothek, Windows). Spricht das Uix-Protokoll (JSON-RPC 2.0 als NDJSON über die Named
Pipe des Daemons) mit generierten, typisierten Methoden und Datentypen. Spezifikation: `docs/SPEC-PHASE2.md` §9.

```powershell
pip install ./python            # aus dem Repo-Root; keine weiteren Pakete
```

```python
import uix

with uix.connect() as client:                      # startet den Daemon bei Bedarf (uix.exe: UIX_EXE → PATH → artifacts/bin)
    print(client.capabilities)                     # z. B. {'screenshot', 'fuzzy', 'spatial', …}

    app = 'window[process="Uix.TestApp.Wpf.exe"]'
    button = client.wait_for(f'{app} >> button[name~="Clik me"]', timeout=10)   # Fuzzy, wartet bis zu 10 s
    field = client.wait_for(f'{app} >> edit:right-of(text[name="Vorname:"])')   # räumlicher Anker

    result = client.selector_validate(f"{app} >> button", max_results=5)
    print(result.count, [m.name for m in result.matches])

    shot = client.element_screenshot(element_id=button.element_id, padding=4)
    open("button.png", "wb").write(shot.png_bytes())

    try:
        client.selector_validate(f"{app} >> button[name=")
    except uix.SelectorSyntaxError as error:
        print(error.start, error.expected)
```

- **Typen:** `uix.NodeSummary`, `uix.SelectorValidateResult`, … sind eingefrorene Dataclasses mit snake_case-Feldern
  (`element_id`, `class_`); `from_dict`/`to_dict` übersetzen ins camelCase des Protokolls. Unbekannte Felder werden ignoriert,
  unbekannte Enum-Werte bleiben `str`.
- **Methoden:** eine pro Protokollmethode (`tree_children`, `element_properties`, `selector_generate`, `selector_build`, …), dazu
  `client.call(method, params)`. Jede nimmt `timeout=` (Sekunden) und `cancel=` (`threading.Event`); läuft eines ab, schickt der
  Client `$/cancelRequest` und wirft sofort `uix.UixTimeoutError(client_side=True)` bzw. `uix.RequestCancelledError`.
- **Fehler:** `uix.UixError` als Basis; pro Fehlercode `InvalidParamsError`, `SelectorSyntaxError`, `ElementStaleError`,
  `UixTimeoutError` (überdeckt Pythons `TimeoutError` nicht), `AccessDeniedError`, `PickerBusyError`, `NotFoundError`,
  `UnsupportedTechError`, `NotCapturableError`; dazu `ConnectionLostError`, `DaemonNotFoundError`, `ProtocolVersionError`,
  `WaitTimeoutError` (mit dem letzten Validate-Ergebnis).
- **Warten:** `client.wait_for(selector, count=1, unique=False, timeout=10.0, interval=0.1, max_interval=1.0, cancel=None)`
  und `client.wait_for_gone(selector, …)` pollen `selector.validate`.
- **Notifications:** `client.notifications()` (Queue, abmelden mit `client.remove_notifications(queue)`) oder
  `client.on_notification(callback)` (läuft auf dem Leser-Thread; dort keine Client-Aufrufe – sie werfen `RuntimeError`).
- **pytest:** opt-in per `pytest_plugins = ["uix.pytest"]` in einer `conftest.py`; Fixtures `uix_client`, `wait_for`,
  `wait_for_gone`; Optionen `--uix-pipe`, `--uix-no-autostart`, `--uix-connect-timeout`.

Die Dateien unter `src/uix/_generated/` erzeugt `dotnet run --project tools/SchemaExport` aus `protocol/schema/*.json` – nie von
Hand ändern. Tests: `python -m unittest discover -s tests -t .` (aus `python/`; Daemon-Tests laufen über `tests/Uix.Python.Tests`).
