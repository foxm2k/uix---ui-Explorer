"""Exceptions of the Uix client (SPEC-PHASE2 §9.4).

``UixError`` is the base of everything. One class per daemon error code is generated from ``methods.json``
(``InvalidParamsError``, ``SelectorSyntaxError``, ``ElementStaleError``, ``UixTimeoutError``, ``AccessDeniedError``,
``PickerBusyError``, ``NotFoundError``, ``UnsupportedTechError``, ``NotCapturableError`` and, for actions (SPEC-PHASE4
§10), ``ActionsDisabledError``, ``ActionDeniedError``, ``NotActionableError``, ``ActionFailedError`` with ``reason``,
``count``, ``waited_ms``, ``partial``, …); the rest are client-side. No exception ever contains typed text.
``UixTimeoutError`` deliberately does not shadow Python's built-in ``TimeoutError``.
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from ._errors_base import UixError
from ._generated.errors import (
    ERROR_CLASSES,
    AccessDeniedError,
    ActionDeniedError,
    ActionFailedError,
    ActionsDisabledError,
    ElementStaleError,
    InvalidParamsError,
    NotActionableError,
    NotCapturableError,
    NotFoundError,
    PickerBusyError,
    SelectorSyntaxError,
    UixTimeoutError,
    UnsupportedTechError,
)

if TYPE_CHECKING:
    from ._generated.protocol import SelectorValidateResult

__all__ = [
    "AccessDeniedError",
    "ActionDeniedError",
    "ActionFailedError",
    "ActionsDisabledError",
    "ConnectionLostError",
    "DaemonNotFoundError",
    "ElementStaleError",
    "InvalidParamsError",
    "NotActionableError",
    "NotCapturableError",
    "NotFoundError",
    "PickerBusyError",
    "ProtocolVersionError",
    "RequestCancelledError",
    "SelectorSyntaxError",
    "UixError",
    "UixTimeoutError",
    "UnsupportedTechError",
    "WaitTimeoutError",
    "error_from_response",
]

#: JSON-RPC code StreamJsonRpc answers with when the daemon cancelled a request (e.g. after ``$/cancelRequest``).
REQUEST_CANCELLED_CODE = -32800


class RequestCancelledError(UixError):
    """The call was cancelled (``cancel`` event set, Ctrl+C, or the daemon cancelled it)."""

    code_name = "RequestCancelled"


class ConnectionLostError(UixError):
    """The connection to the daemon ended (daemon stopped or crashed, or the client was closed)."""

    code_name = "ConnectionLost"


class DaemonNotFoundError(UixError):
    """No daemon is reachable and none could be started (autostart off, ``uix.exe`` not found or not starting)."""

    code_name = "DaemonNotFound"


class ProtocolVersionError(UixError):
    """The daemon speaks another protocol version than this client was generated for."""

    code_name = "ProtocolVersion"


class WaitTimeoutError(UixTimeoutError):
    """``wait_for``/``wait_for_gone`` gave up. The message names the last result; the attributes keep it."""

    code_name = "WaitTimeout"

    def __init__(
        self,
        message: str,
        *,
        selector: str,
        expected: str,
        elapsed: float,
        last_result: SelectorValidateResult | None,
        last_error: UixError | None,
    ) -> None:
        super().__init__(message)
        self.client_side = True
        self.selector = selector
        self.expected = expected
        self.elapsed = elapsed
        self.last_result = last_result
        self.last_error = last_error


def error_from_response(error: Any) -> UixError:
    """The exception for a JSON-RPC ``error`` object; unknown codes give a plain ``UixError``."""
    if not isinstance(error, dict):
        return UixError(f"Malformed error response: {error!r}")
    code = error.get("code")
    message = str(error.get("message", ""))
    data = error.get("data")
    if code == REQUEST_CANCELLED_CODE:
        return RequestCancelledError(message or "The daemon cancelled the request.", code=code, data=data)
    cls = ERROR_CLASSES.get(code) if isinstance(code, int) else None
    if cls is None:
        failure = UixError(message, code=code if isinstance(code, int) else None, data=data)
        failure.code_name = f"Error {code}"
        return failure
    return cls(message, code=code, data=data)
