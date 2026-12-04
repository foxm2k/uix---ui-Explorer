"""Ergonomic action methods (SPEC-PHASE4 §10) on top of the generated ``action_*`` wrappers.

Each method takes the target as a string – ``"e:42"`` is an element id, anything else a selector (or a ``NodeSummary``
from another call) – waits on the daemon side up to ``timeout`` seconds for it to be actionable and returns the
``ActionResult``. Failures raise ``ActionsDisabledError`` (read-only daemon),
``ActionDeniedError``/``NotActionableError``/``ActionFailedError`` (with ``reason``, ``count``, ``waited_ms``, …),
``ElementStaleError``, ``UixTimeoutError`` or ``AccessDeniedError``. Typed text never appears in an exception, a
``repr`` or a log (invariant 19).
"""

from __future__ import annotations

import re
import threading
from collections.abc import Sequence

from ._generated.methods import GeneratedMethods
from ._generated.protocol import ActionMode, ActionResult, MouseButton, NodeSummary, Point

__all__ = ["ActionMethods", "Target", "parse_target"]

Target = str | NodeSummary
"""An element id (``"e:42"``), a selector, or a ``NodeSummary`` (its element id is used)."""

_ELEMENT_ID = re.compile(r"e:[0-9]+")

#: Upper bound of the daemon's wait if ``timeout`` is left to the policy (``defaultTimeoutMs`` is at most 60 s).
_MAX_ACTION_TIMEOUT_MS = 60_000
#: Added to the daemon's wait for the client-side deadline (dispatch, verification, transport).
_CLIENT_MARGIN = 5.0


def parse_target(target: Target) -> tuple[str | None, str | None]:
    """``(element_id, selector)``: ``e:N`` (ASCII digits only) is an element id, any other string a selector."""
    if isinstance(target, NodeSummary):
        return target.element_id, None
    if not isinstance(target, str) or not target.strip():
        raise ValueError("target must be an element id ('e:42'), a selector or a NodeSummary")
    return (target, None) if _ELEMENT_ID.fullmatch(target) else (None, target)


def _timeout_ms(timeout: float | None) -> int | None:
    if timeout is None:
        return None
    if timeout < 0 or timeout * 1000 > _MAX_ACTION_TIMEOUT_MS:
        raise ValueError(f"timeout must be between 0 and {_MAX_ACTION_TIMEOUT_MS // 1000} seconds")
    return round(timeout * 1000)


def _deadline(timeout_ms: int | None, extra: float = 0.0) -> float:
    """Client-side deadline: the daemon's wait plus 5 s (SPEC-PHASE4 §10)."""
    return (_MAX_ACTION_TIMEOUT_MS if timeout_ms is None else timeout_ms) / 1000 + _CLIENT_MARGIN + extra


class ActionMethods(GeneratedMethods):
    """``click``, ``type_text``, ``send_keys``, ``invoke``, ``select`` and ``focus`` (mixed into ``uix.Client``).

    Common keyword arguments: ``timeout`` – seconds the daemon waits for an actionable target (0 = check once; default
    from the daemon's policy, else 5); ``mode`` – ``"auto"`` (default), ``"semantic"`` or ``"hardware"``; ``dry_run`` –
    resolve, wait and check, but do nothing (also against a read-only daemon; ``result.policy`` names the rule a real
    action would violate); ``process_scope`` – narrows the daemon's allowlist for this call (never widens it);
    ``cancel`` – a ``threading.Event`` that aborts the call (nothing is executed if it fires while waiting).
    """

    def click(
        self,
        target: Target,
        *,
        button: MouseButton | str | None = None,
        double: bool = False,
        modifiers: Sequence[str] | None = None,
        offset: tuple[int, int] | Point | None = None,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Clicks the target (``action.click``).

        Right/middle button, ``double``, ``modifiers`` and ``offset`` (physical pixels from the top-left corner) need
        hardware input or a CDP page.
        """
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        if isinstance(offset, tuple):
            offset = Point(x=offset[0], y=offset[1])
        return self.action_click(
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            button=button,
            click_count=2 if double else None,
            modifiers=modifiers,
            offset=offset,
            timeout=_deadline(timeout_ms),
            cancel=cancel,
        )

    def type_text(
        self,
        target: Target,
        text: str,
        *,
        replace: bool = True,
        sensitive: bool = False,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Types ``text`` into the target (``action.type``): replaces its content, or appends with ``replace=False``.
        ``sensitive=True`` treats the target like a password field. The text is never logged or echoed."""
        if not isinstance(text, str) or not text:
            raise ValueError("text must be a non-empty string")
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        return self.action_type(
            text,
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            replace=None if replace else False,
            sensitive=True if sensitive else None,
            timeout=_deadline(timeout_ms, extra=len(text) * 0.005),
            cancel=cancel,
        )

    def send_keys(
        self,
        target: Target,
        keys: str,
        *,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Focuses the target and sends key chords (``action.sendKeys``), e.g. ``"Ctrl+A Delete"`` or ``"Tab*2"``."""
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        return self.action_send_keys(
            keys,
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            timeout=_deadline(timeout_ms),
            cancel=cancel,
        )

    def invoke(
        self,
        target: Target,
        *,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Runs the default action semantically (``action.invoke``: UIA Invoke, MSAA/Java default action, CDP click)."""
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        return self.action_invoke(
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            timeout=_deadline(timeout_ms),
            cancel=cancel,
        )

    def select(
        self,
        target: Target,
        item_text: str | None = None,
        *,
        item_nth: int | None = None,
        additive: bool = False,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Selects an item (``action.select``): the target itself (a list item, an option), or – for a container – the
        item named ``item_text`` (exact) or the ``item_nth`` selectable one (1-based). ``additive`` adds to the
        selection."""
        if item_text is not None and item_nth is not None:
            raise ValueError("give item_text or item_nth, not both")
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        return self.action_select(
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            item_text=item_text,
            item_nth=item_nth,
            additive=True if additive else None,
            timeout=_deadline(timeout_ms),
            cancel=cancel,
        )

    def focus(
        self,
        target: Target,
        *,
        mode: ActionMode | str | None = None,
        timeout: float | None = None,
        dry_run: bool = False,
        process_scope: Sequence[str] | None = None,
        cancel: threading.Event | None = None,
    ) -> ActionResult:
        """Gives the target the keyboard focus semantically (``action.focus``)."""
        element_id, selector = parse_target(target)
        timeout_ms = _timeout_ms(timeout)
        return self.action_focus(
            element_id=element_id,
            selector=selector,
            timeout_ms=timeout_ms,
            mode=mode,
            dry_run=dry_run or None,
            process_scope=process_scope,
            timeout=_deadline(timeout_ms),
            cancel=cancel,
        )
