"""Waiting for elements by polling ``selector.validate`` (SPEC-PHASE2 §9.5; UIA events are a later roadmap item).

The interval starts at ``interval`` and grows by half each poll up to ``max_interval``. Syntax and semantic errors
of the selector (unknown key, unsupported tech, invalid regex) are raised at once instead of being polled; a daemon-side
``Timeout`` of a single poll only counts as "not yet". When the time is up, ``WaitTimeoutError`` names the last result:
match count, candidates per segment (and per spatial anchor) and diagnostics.
"""

from __future__ import annotations

import threading
import time
from collections.abc import Callable
from typing import TYPE_CHECKING

from ._generated.protocol import DiagnosticSeverity, NodeSummary, SelectorValidateResult
from .errors import (
    InvalidParamsError,
    RequestCancelledError,
    SelectorSyntaxError,
    UixError,
    UixTimeoutError,
    UnsupportedTechError,
    WaitTimeoutError,
)

if TYPE_CHECKING:
    from ._client import Client

__all__ = ["describe_result", "wait_for", "wait_for_gone"]

#: Extra time a single poll may take beyond the wait deadline before the client gives up on it.
_CALL_GRACE = 0.25
#: The daemon's own budget for one evaluation (``timeoutMs``) never exceeds this.
_MAX_POLL_MS = 5000
_MIN_POLL_MS = 50


def wait_for(
    client: Client,
    selector: str,
    *,
    count: int = 1,
    timeout: float = 10.0,
    interval: float = 0.1,
    max_interval: float = 1.0,
    unique: bool = False,
    cancel: threading.Event | None = None,
) -> NodeSummary:
    """Waits until ``selector`` matches at least ``count`` elements (with ``unique=True``: exactly one) and returns
    the first match. Raises ``WaitTimeoutError`` after ``timeout`` seconds, ``RequestCancelledError`` on ``cancel``.
    """
    if count < 1:
        raise ValueError("count must be at least 1 (use wait_for_gone to wait for no match)")
    if unique and count != 1:
        raise ValueError("unique=True waits for exactly one match; count must be 1")
    expected = "exactly one match" if unique else "at least one match" if count == 1 else f"at least {count} matches"
    result = _poll(
        client,
        selector,
        (lambda r: r.count == 1) if unique else (lambda r: r.count >= count),
        expected=expected,
        max_results=2 if unique else 1,
        timeout=timeout,
        interval=interval,
        max_interval=max_interval,
        cancel=cancel,
    )
    return result.matches[0]


def wait_for_gone(
    client: Client,
    selector: str,
    *,
    timeout: float = 10.0,
    interval: float = 0.1,
    max_interval: float = 1.0,
    cancel: threading.Event | None = None,
) -> None:
    """Waits until ``selector`` matches nothing. Raises ``WaitTimeoutError`` after ``timeout`` seconds."""
    _poll(
        client,
        selector,
        lambda r: r.count == 0,
        expected="no match",
        max_results=1,
        timeout=timeout,
        interval=interval,
        max_interval=max_interval,
        cancel=cancel,
    )


def _poll(
    client: Client,
    selector: str,
    satisfied: Callable[[SelectorValidateResult], bool],
    *,
    expected: str,
    max_results: int,
    timeout: float,
    interval: float,
    max_interval: float,
    cancel: threading.Event | None,
) -> SelectorValidateResult:
    if timeout < 0 or interval <= 0 or max_interval < interval:
        raise ValueError("need timeout >= 0 and 0 < interval <= max_interval")
    start = time.monotonic()
    deadline = start + timeout
    delay = interval
    polls = 0
    last_result: SelectorValidateResult | None = None
    last_error: UixError | None = None
    while True:
        remaining = deadline - time.monotonic()
        polls += 1
        try:
            result = client.selector_validate(
                selector,
                max_results=max_results,
                timeout_ms=max(_MIN_POLL_MS, min(_MAX_POLL_MS, int(remaining * 1000))),
                timeout=max(remaining, 0.0) + _CALL_GRACE,
                cancel=cancel,
            )
        except (SelectorSyntaxError, InvalidParamsError, UnsupportedTechError):
            raise
        except UixTimeoutError as error:
            last_error = error  # the daemon's budget for this poll (or ours) ran out: not yet
        else:
            last_error = None
            last_result = result
            _raise_semantic_errors(result)
            if satisfied(result):
                return result

        if time.monotonic() >= deadline:
            elapsed = time.monotonic() - start
            raise WaitTimeoutError(
                _timeout_message(selector, expected, elapsed, polls, last_result, last_error),
                selector=selector,
                expected=expected,
                elapsed=elapsed,
                last_result=last_result,
                last_error=last_error,
            )
        pause = min(delay, max(0.0, deadline - time.monotonic()))
        if cancel is not None:
            if cancel.wait(pause):
                raise RequestCancelledError(f"Waiting for {selector!r} was cancelled.")
        else:
            time.sleep(pause)
        delay = min(delay * 1.5, max_interval)


def _raise_semantic_errors(result: SelectorValidateResult) -> None:
    """``selector.validate`` reports semantic errors (unknown key, unsupported tech, invalid regex) as diagnostics with
    zero matches; polling would never change that."""
    for diagnostic in result.diagnostics:
        if diagnostic.severity == DiagnosticSeverity.ERROR:
            raise SelectorSyntaxError(
                f"{diagnostic.code}: {diagnostic.message}",
                code=SelectorSyntaxError.code,
                data={"start": diagnostic.start, "end": diagnostic.end, "expected": []},
            )


def describe_result(result: SelectorValidateResult) -> str:
    """Multi-line summary of a validate result: count, candidates per segment and anchor, diagnostics."""
    noun = "match" if result.count == 1 else "matches"
    lines = [f"{result.count} {noun} in {result.duration_ms} ms"]
    for segment in result.segments:
        lines.append(f"  segment {segment.index}: {segment.text} → {segment.candidates}")
        for anchor in segment.anchors or ():
            lines.append(f"    anchor {anchor.index}: {anchor.text} → {anchor.candidates}")
    for diagnostic in result.diagnostics:
        lines.append(f"  {diagnostic.severity} {diagnostic.code}: {diagnostic.message}")
    return "\n".join(lines)


def _timeout_message(
    selector: str,
    expected: str,
    elapsed: float,
    polls: int,
    last_result: SelectorValidateResult | None,
    last_error: UixError | None,
) -> str:
    text = f"Waited {elapsed:.1f} s for {expected} of {selector!r} ({polls} polls)."
    if last_result is not None:
        text += "\nLast result: " + describe_result(last_result)
    if last_error is not None:
        text += f"\nLast error: {last_error}"
    return text
