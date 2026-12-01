"""Base exception and the mixins the generated error classes build on (``_generated/errors.py``)."""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any


class UixError(Exception):
    """Base of all Uix client errors.

    ``code`` is the JSON-RPC error code (``None`` for purely client-side errors without one), ``message`` the daemon's
    message and ``data`` the raw ``error.data`` object, if any. Unknown daemon error codes raise ``UixError`` itself.
    """

    code: int | None = None
    code_name: str | None = None

    def __init__(self, message: str, *, code: int | None = None, data: Any = None) -> None:
        super().__init__(message)
        self.message = message
        if code is not None:
            self.code = code
        self.data = data

    def __str__(self) -> str:
        return f"{self.code_name}: {self.message}" if self.code_name else self.message


class SelectorSyntaxDetails:
    """Position of a selector error in the selector text (UTF-16 offsets, end exclusive) and the expected tokens."""

    data: Any

    @property
    def start(self) -> int | None:
        return _data_int(self.data, "start")

    @property
    def end(self) -> int | None:
        return _data_int(self.data, "end")

    @property
    def expected(self) -> tuple[str, ...]:
        value = self.data.get("expected") if isinstance(self.data, Mapping) else None
        return tuple(str(v) for v in value) if isinstance(value, list) else ()

    def __str__(self) -> str:
        text = f"SelectorSyntax: {getattr(self, 'message', '')}"
        if self.start is not None:
            span = f"{self.start}-{self.end}" if self.end is not None and self.end != self.start else f"{self.start}"
            text += f" (at {span})"
        if self.expected:
            text += f"; expected: {', '.join(self.expected)}"
        return text


class TimeoutDetails:
    """``client_side``: ``True`` if this client gave up (``timeout=``), ``False`` for the daemon-side ``Timeout``."""

    client_side: bool = False


def _data_int(data: Any, key: str) -> int | None:
    value = data.get(key) if isinstance(data, Mapping) else None
    return value if isinstance(value, int) else None
