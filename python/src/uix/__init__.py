"""Python client for the Uix daemon (SPEC-PHASE2 §9).

    import uix

    with uix.connect() as client:                       # starts the daemon if needed
        button = client.wait_for('window[aid="MainWindow"] >> button[name~="Speichern"]')
        shot = client.element_screenshot(element_id=button.element_id)
        open("button.png", "wb").write(shot.png_bytes())

Pure standard library (Python 3.11+, Windows). The protocol types and the typed method wrappers are generated from the
protocol schema (``uix._generated``); ``uix.pytest`` is an opt-in pytest plugin (``pytest_plugins = ["uix.pytest"]``).
"""

from __future__ import annotations

from ._client import Client, Notification, UixClient, connect
from ._generated.methods import ERROR_CODES, METHODS, NOTIFICATIONS, PROTOCOL_VERSION
from ._generated.protocol import *  # noqa: F403 - the protocol types are the public API
from ._generated.protocol import __all__ as _protocol_types
from .errors import (
    AccessDeniedError,
    ConnectionLostError,
    DaemonNotFoundError,
    ElementStaleError,
    InvalidParamsError,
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

__version__ = "0.1.0"

__all__ = [
    "ERROR_CODES",
    "METHODS",
    "NOTIFICATIONS",
    "PROTOCOL_VERSION",
    "AccessDeniedError",
    "Client",
    "ConnectionLostError",
    "DaemonNotFoundError",
    "ElementStaleError",
    "InvalidParamsError",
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
    *_protocol_types,
]
