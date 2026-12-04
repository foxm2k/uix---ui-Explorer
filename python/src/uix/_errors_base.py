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


class ActionErrorDetails:
    """``error.data`` of ``ActionDenied``, ``NotActionable`` and ``ActionFailed`` (SPEC-PHASE4 §4.4,
    ``ActionErrorData``).

    ``reason`` is e.g. ``notAllowlisted``, ``ambiguous``, ``occluded`` or ``foregroundDenied``; ``count`` the number of
    matches (``notFound``: 0, ``ambiguous``: 2 or more), ``waited_ms`` how long the daemon waited, ``process`` the image
    name that decided the policy, ``unmet`` the checks that did not pass, ``partial`` whether part of the action was
    done, ``matches`` the first matches (``NodeSummary``) of an ambiguous selector. Typed text is never part of an
    action error.
    """

    data: Any

    @property
    def reason(self) -> str | None:
        value = self.data.get("reason") if isinstance(self.data, Mapping) else None
        return value if isinstance(value, str) else None

    @property
    def count(self) -> int | None:
        return _data_int(self.data, "count")

    @property
    def waited_ms(self) -> int | None:
        return _data_int(self.data, "waitedMs")

    @property
    def process(self) -> str | None:
        value = self.data.get("process") if isinstance(self.data, Mapping) else None
        return value if isinstance(value, str) else None

    @property
    def unmet(self) -> tuple[str, ...]:
        value = self.data.get("unmet") if isinstance(self.data, Mapping) else None
        return tuple(str(v) for v in value) if isinstance(value, list) else ()

    @property
    def partial(self) -> bool:
        return bool(self.data.get("partial")) if isinstance(self.data, Mapping) else False

    @property
    def matches(self) -> tuple[Any, ...]:
        """The first matches of an ambiguous target as ``uix.NodeSummary``."""
        value = self.data.get("matches") if isinstance(self.data, Mapping) else None
        if not isinstance(value, list):
            return ()
        from ._generated.protocol import NodeSummary  # the generated module imports this one

        return tuple(NodeSummary.from_dict(m) for m in value if isinstance(m, Mapping))

    def __str__(self) -> str:
        details = [self.reason] if self.reason else []
        if self.count is not None and self.reason in ("ambiguous", "notFound"):
            details.append("1 match" if self.count == 1 else f"{self.count} matches")
        if self.process:
            details.append(self.process)
        if self.unmet:
            details.append("unmet: " + ", ".join(self.unmet))
        if self.partial:
            details.append("partly done")
        name = getattr(self, "code_name", None) or "ActionError"
        suffix = f" ({', '.join(details)})" if details else ""
        return f"{name}{suffix}: {getattr(self, 'message', '')}"


class TimeoutDetails:
    """``client_side``: ``True`` if this client gave up (``timeout=``), ``False`` for the daemon-side ``Timeout``."""

    client_side: bool = False


def _data_int(data: Any, key: str) -> int | None:
    value = data.get(key) if isinstance(data, Mapping) else None
    return value if isinstance(value, int) else None
