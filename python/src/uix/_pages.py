"""Ergonomic page methods (SPEC-PHASE5 §5) on top of the generated ``page_*`` wrappers.

``snapshot`` returns the compact, LLM-friendly text of an element's subtree; ``annotated_screenshot`` a PNG with
numbered marks on the visible interactive elements. The target is a string like in the action methods – ``"e:42"`` is
an element id, any other string a selector that must match exactly one element (otherwise ``InvalidParamsError`` with
the count) – or a ``NodeSummary``. The ``e:N`` ids in both results work directly in ``click``/``focus``/… and in
``dry_run``.
"""

from __future__ import annotations

import threading

from ._actions import ActionMethods, Target, parse_target
from ._generated.protocol import AnnotatedScreenshotResult, PageSnapshotResult

__all__ = ["PageMethods"]

#: The daemon's snapshot budget is 5 s (then ``Timeout``); the client waits a little longer for the answer itself.
_PAGE_TIMEOUT = 10.0


class PageMethods(ActionMethods):
    """``snapshot`` and ``annotated_screenshot`` (mixed into ``uix.Client``)."""

    __slots__ = ()

    def snapshot(
        self,
        target: Target,
        *,
        max_nodes: int | None = None,
        max_chars: int | None = None,
        include_offscreen: bool = False,
        include_ocr: bool = False,
        timeout: float | None = _PAGE_TIMEOUT,
        cancel: threading.Event | None = None,
    ) -> PageSnapshotResult:
        """The compact text snapshot of ``target`` (``page.snapshot``).

        ``result.text`` is the indented outline (``button "Speichern" e:42``); ``result.nodes`` the same lines as data.
        Budgets: ``max_nodes`` (default 300, 1–2000) and ``max_chars`` (default 12000, 1000–100000); a cut snapshot ends
        with a line naming the ``elementId`` to continue from (``result.truncated``). Values of password and other
        sensitive fields are never read. ``include_ocr`` adds OCR text lines that no element names (``ocr`` driver).
        """
        element_id, selector = parse_target(target)
        return self.page_snapshot(
            element_id=element_id,
            selector=selector,
            max_nodes=max_nodes,
            max_chars=max_chars,
            include_offscreen=include_offscreen or None,
            include_ocr=include_ocr or None,
            timeout=timeout,
            cancel=cancel,
        )

    def annotated_screenshot(
        self,
        target: Target,
        *,
        padding: int | None = None,
        max_dimension: int | None = None,
        max_marks: int | None = None,
        include_ocr: bool = False,
        timeout: float | None = _PAGE_TIMEOUT,
        cancel: threading.Event | None = None,
    ) -> AnnotatedScreenshotResult:
        """A screenshot of ``target`` with numbered marks (``page.annotatedScreenshot``, Set-of-Mark).

        Mark ``N`` is the element ``e:N``; ``result.marks`` lists them with role, name, screen and image rectangle, and
        ``result.legend()`` gives the same text as the CLI. ``result.png_bytes()`` is the image. ``max_marks`` (default
        50, 1–200) keeps the largest elements (``result.truncated`` if more were visible).
        """
        element_id, selector = parse_target(target)
        return self.page_annotated_screenshot(
            element_id=element_id,
            selector=selector,
            padding=padding,
            max_dimension=max_dimension,
            max_marks=max_marks,
            include_ocr=include_ocr or None,
            timeout=timeout,
            cancel=cancel,
        )
