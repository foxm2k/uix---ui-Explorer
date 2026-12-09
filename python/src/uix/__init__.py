"""Python client for the Uix daemon (SPEC-PHASE2 §9).

    import uix

    with uix.connect() as client:                       # starts the daemon if needed
        button = client.wait_for('window[aid="MainWindow"] >> button[name~="Speichern"]')
        shot = client.element_screenshot(element_id=button.element_id)
        open("button.png", "wb").write(shot.png_bytes())
        print(client.snapshot('window[aid="MainWindow"]').text)   # LLM-friendly outline with e:N ids
        marks = client.annotated_screenshot("e:7")                  # PNG with mark N on element e:N
        print(marks.legend())

    # Actions need a daemon started with `uix daemon --allow-actions --allow-process app.exe` (never auto-started):
    with uix.connect(pipe="my-pipe") as client:
        client.click('window[aid="MainWindow"] >> button[name="OK"]')
        client.type_text("e:42", secret, sensitive=True)  # the text never appears in exceptions or logs

Pure standard library (Python 3.11+, Windows). The protocol types and the typed method wrappers are generated from the
protocol schema (``uix._generated``); ``uix.pytest`` is an opt-in pytest plugin (``pytest_plugins = ["uix.pytest"]``).
"""

from __future__ import annotations

from ._actions import parse_target
from ._client import Client, Notification, UixClient, connect
from ._generated.methods import ERROR_CODES, METHODS, NOTIFICATIONS, PROTOCOL_VERSION
from ._generated.protocol import *  # noqa: F403 - the protocol types are the public API
from ._generated.protocol import __all__ as _protocol_types
from .errors import (
    AccessDeniedError,
    ActionDeniedError,
    ActionFailedError,
    ActionsDisabledError,
    ConnectionLostError,
    DaemonNotFoundError,
    ElementStaleError,
    InvalidParamsError,
    NotActionableError,
    NotCapturableError,
    NotFoundError,
    PickerBusyError,
    ProtocolVersionError,
    RequestCancelledError,
    SelectorSyntaxError,
    UixError,
    UixTimeoutError,
    UnsupportedTechError,
    WaitTimeoutError,
)
from .waiting import describe_result

__version__ = "1.0.0rc1"

__all__ = [
    "ERROR_CODES",
    "METHODS",
    "NOTIFICATIONS",
    "PROTOCOL_VERSION",
    "AccessDeniedError",
    "ActionDeniedError",
    "ActionFailedError",
    "ActionsDisabledError",
    "Client",
    "ConnectionLostError",
    "DaemonNotFoundError",
    "ElementStaleError",
    "InvalidParamsError",
    "NotActionableError",
    "NotCapturableError",
    "NotFoundError",
    "Notification",
    "PickerBusyError",
    "ProtocolVersionError",
    "RequestCancelledError",
    "SelectorSyntaxError",
    "UixClient",
    "UixError",
    "UixTimeoutError",
    "UnsupportedTechError",
    "WaitTimeoutError",
    "__version__",
    "connect",
    "describe_result",
    "parse_target",
    *_protocol_types,
]
