"""Synchronous client for the Uix daemon (SPEC-PHASE2 §9.3, §9.4)."""

from __future__ import annotations

import contextlib
import itertools
import json
import logging
import queue
import threading
import time
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from types import TracebackType
from typing import Any, Protocol, Self

from . import _autostart, _discovery, waiting
from ._generated.methods import NOTIFICATIONS, PROTOCOL_VERSION
from ._generated.protocol import HelloResult, NodeSummary
from ._pages import PageMethods
from ._pipe import PipeTransport, open_pipe
from .errors import (
    ConnectionLostError,
    DaemonNotFoundError,
    InvalidParamsError,
    ProtocolVersionError,
    RequestCancelledError,
    UixError,
    UixTimeoutError,
    error_from_response,
)

_log = logging.getLogger("uix")

#: How often a waiting call looks at its ``cancel`` event, deadline and Ctrl+C (seconds).
_POLL_SLICE = 0.02
#: ``system.hello`` gets at least this long, even if discovery/autostart used up most of the connect budget.
_MIN_HELLO_TIMEOUT = 2.0


class _ToDict(Protocol):
    def to_dict(self) -> dict[str, Any]: ...


@dataclass(frozen=True, slots=True)
class Notification:
    """A notification from the daemon. ``params`` is the generated type (e.g. ``PickerPickedNotification``) or, for a
    notification this client does not know, the raw dict (``raw`` always holds the wire form)."""

    method: str
    params: Any
    raw: Any


class _Pending:
    __slots__ = ("error", "event", "result")

    def __init__(self) -> None:
        self.event = threading.Event()
        self.result: Any = None
        self.error: UixError | None = None


class Client(PageMethods):
    """One persistent connection to the Uix daemon.

    Create it with ``Client.connect()`` (alias ``uix.connect()``), ideally as a context manager. Every protocol method
    has a typed wrapper (``client.selector_validate(text, max_results=5)`` → ``SelectorValidateResult``), plus the
    generic ``call``. All methods are thread-safe and take ``timeout`` (seconds, client-side) and ``cancel`` (a
    ``threading.Event``): when either fires, the client sends ``$/cancelRequest`` and raises at once
    (``UixTimeoutError(client_side=True)`` or ``RequestCancelledError``) without waiting for the daemon.

    Actions (SPEC-PHASE4 §10, only against a daemon started with ``uix daemon --allow-actions``; ``dry_run`` works on
    any): ``click``, ``type_text``, ``send_keys``, ``invoke``, ``select`` and ``focus`` take the target as ``"e:42"`` or
    a selector (see ``uix._actions.ActionMethods``). Unlike the per-call ``timeout`` of the generated methods, their
    ``timeout`` is how long the daemon waits for an actionable target; the client-side deadline is that plus 5 s.

    Pages (SPEC-PHASE5 §5, read-only): ``snapshot(target)`` – compact text of a subtree with ``e:N`` ids on the
    interactive elements – and ``annotated_screenshot(target)`` – a PNG whose mark ``N`` is ``e:N`` (see
    ``uix._pages.PageMethods``).
    """

    def __init__(self, handle: int, pipe_name: str, *, daemon_started: bool = False) -> None:
        """Internal: use ``Client.connect()``."""
        self._lock = threading.Lock()
        self._pending: dict[int, _Pending] = {}
        self._ids = itertools.count(1)
        self._callbacks: list[Callable[[Notification], None]] = []
        self._queues: dict[int, Callable[[], None]] = {}
        self._closed = False
        self._close_reason: str | None = None
        self._hello: HelloResult | None = None
        self.pipe_name = pipe_name
        self.daemon_started = daemon_started
        self._transport = PipeTransport(handle, self._on_line, self._on_closed)

    # ------------------------------------------------------------------ connecting

    @classmethod
    def connect(
        cls,
        *,
        autostart: bool = True,
        timeout: float = 10.0,
        pipe: str | None = None,
        client_name: str = "uix-python",
        uix_exe: str | None = None,
        repo: str | None = None,
    ) -> Self:
        """Connects to the daemon of this Windows session and calls ``system.hello``.

        ``pipe``/``UIX_PIPE`` select another pipe (then nothing is auto-started). Without a running daemon and with
        ``autostart`` the client starts ``uix daemon --background`` (``uix_exe`` → ``UIX_EXE`` → ``PATH`` → repository
        build, see ``repo``) and waits for it within ``timeout`` seconds.

        Raises ``DaemonNotFoundError``, ``ProtocolVersionError`` or ``UixTimeoutError``.
        """
        deadline = time.monotonic() + timeout
        choice = _discovery.resolve_pipe(pipe)
        started = False
        try:
            handle = open_pipe(choice.name, deadline)
        except FileNotFoundError:
            if not autostart or choice.explicit:
                hint = "" if choice.explicit else " Start it with `uix daemon` or connect with autostart=True."
                raise DaemonNotFoundError(
                    f"No Uix daemon is listening on pipe '{choice.name}' ({choice.source}).{hint}"
                ) from None
            handle = cls._start_and_open(deadline, timeout, uix_exe, repo)
            started = True
            choice = _discovery.resolve_pipe(None)
        except TimeoutError as error:
            raise UixTimeoutError(f"Could not connect: {error}") from None
        except OSError as error:  # e.g. access denied: a pipe of another user or a stale server
            raise DaemonNotFoundError(f"Could not open the pipe '{choice.name}' ({choice.source}): {error}") from error

        client = cls(handle, choice.name, daemon_started=started)
        try:
            remaining = max(deadline - time.monotonic(), _MIN_HELLO_TIMEOUT)
            try:
                hello = client.system_hello(client_name, PROTOCOL_VERSION, timeout=remaining)
            except InvalidParamsError as error:
                if "protocol version" in error.message.lower():
                    raise ProtocolVersionError(error.message, data=error.data) from None
                raise
            if hello.protocol_version != PROTOCOL_VERSION:
                raise ProtocolVersionError(
                    f"The daemon speaks protocol version {hello.protocol_version}; "
                    f"this client was generated for version {PROTOCOL_VERSION}."
                )
            client._hello = hello
        except BaseException:
            client.close()
            raise
        return client

    @staticmethod
    def _start_and_open(deadline: float, timeout: float, uix_exe: str | None, repo: str | None) -> int:
        exe = _autostart.find_uix_exe(uix_exe, repo)
        _log.info("uix: starting daemon (%s)", exe)
        _autostart.start_daemon(exe)
        while True:
            try:
                return open_pipe(_discovery.resolve_pipe(None).name, deadline)
            except (FileNotFoundError, TimeoutError):
                if time.monotonic() >= deadline:
                    raise DaemonNotFoundError(
                        f"The daemon was started ({exe}) but did not accept connections within {timeout:g} s. "
                        "See %LOCALAPPDATA%\\Uix\\logs\\daemon.log."
                    ) from None
                time.sleep(0.05)
            except OSError as error:  # e.g. access denied
                raise DaemonNotFoundError(
                    f"The daemon was started ({exe}) but its pipe cannot be opened: {error}"
                ) from error

    # ------------------------------------------------------------------ properties

    @property
    def hello(self) -> HelloResult:
        """The ``system.hello`` result (server version, drivers, capabilities)."""
        if self._hello is None:
            raise ConnectionLostError("The client is not connected.")
        return self._hello

    @property
    def capabilities(self) -> frozenset[str]:
        """Capabilities of the daemon, e.g. ``screenshot``, ``fuzzy``, ``spatial`` (SPEC-PHASE2 §2)."""
        return frozenset(self.hello.capabilities)

    def has_capability(self, name: str) -> bool:
        return name in self.capabilities

    @property
    def closed(self) -> bool:
        """``True`` after ``close()`` or once the daemon connection ended."""
        return self._closed

    # ------------------------------------------------------------------ calls

    def call(
        self,
        method: str,
        params: Mapping[str, Any] | _ToDict | None = None,
        *,
        timeout: float | None = None,
        cancel: threading.Event | None = None,
    ) -> Any:
        """Calls any protocol method with wire-form ``params`` (a dict or a generated params object) and returns the raw
        ``result``. ``timeout`` in seconds; ``cancel`` aborts the call when set."""
        if params is None:
            wire: dict[str, Any] = {}
        elif isinstance(params, Mapping):
            wire = dict(params)
        else:
            wire = params.to_dict()
        return self._request(method, wire, timeout, cancel)

    def _request(
        self, method: str, params: dict[str, Any], timeout: float | None, cancel: threading.Event | None
    ) -> Any:
        if timeout is not None and timeout < 0:
            raise ValueError("timeout must not be negative")
        if threading.current_thread() is self._transport.reader_thread:
            # Only the reader thread could deliver the answer: waiting here would deadlock.
            raise RuntimeError(
                "Calls are not allowed in a notification callback (it runs on the reader thread); "
                "hand the work over to another thread, e.g. with client.notifications()."
            )
        pending = _Pending()
        with self._lock:
            if self._closed:
                raise ConnectionLostError(self._close_reason or "The connection to the Uix daemon is closed.")
            request_id = next(self._ids)
            self._pending[request_id] = pending
        message = {"jsonrpc": "2.0", "id": request_id, "method": method, "params": params}
        try:
            self._transport.send(_encode(message))
        except BrokenPipeError:
            self._forget(request_id)
            raise ConnectionLostError(self._close_reason or "The connection to the Uix daemon is closed.") from None

        deadline = None if timeout is None else time.monotonic() + timeout
        try:
            while not pending.event.wait(_POLL_SLICE):
                if cancel is not None and cancel.is_set():
                    if self._abandon(request_id, pending):
                        raise RequestCancelledError(f"{method} was cancelled.")
                    break
                if deadline is not None and time.monotonic() >= deadline:
                    if self._abandon(request_id, pending):
                        failure = UixTimeoutError(f"{method}: no answer within {timeout:g} s (client-side timeout).")
                        failure.client_side = True
                        raise failure
                    break
        except KeyboardInterrupt:
            self._abandon(request_id, pending)
            raise
        # Set at once if the loop ended because the answer won a race against cancel/timeout (the reader sets it
        # right after taking the call out of the pending map).
        pending.event.wait()
        if pending.error is not None:
            raise pending.error
        return pending.result

    def _forget(self, request_id: int) -> None:
        with self._lock:
            self._pending.pop(request_id, None)

    def _abandon(self, request_id: int, pending: _Pending) -> bool:
        """Stops waiting for a request; ``False`` if its answer arrived meanwhile (then that answer counts)."""
        with self._lock:
            if self._pending.pop(request_id, None) is None or pending.event.is_set():
                return False
        # Best effort: the daemon stops working on it; a late answer is dropped by _on_line.
        with contextlib.suppress(BrokenPipeError):
            self._transport.send(_encode({"jsonrpc": "2.0", "method": "$/cancelRequest", "params": {"id": request_id}}))
        return True

    # ------------------------------------------------------------------ notifications

    def on_notification(self, callback: Callable[[Notification], None]) -> Callable[[], None]:
        """Registers ``callback`` for every notification; returns a function that unregisters it.

        Callbacks run on the reader thread: keep them short and never call the client from them (hand work over to
        another thread, e.g. with ``notifications()``). Exceptions are logged and ignored.
        """
        with self._lock:
            self._callbacks.append(callback)

        def unsubscribe() -> None:
            with self._lock:
                if callback in self._callbacks:
                    self._callbacks.remove(callback)

        return unsubscribe

    def notifications(self) -> queue.Queue[Notification]:
        """A queue that receives every notification from now on, until ``remove_notifications(queue)`` or ``close()``.

        Remove queues you no longer read: ``picker.hover`` alone can produce many notifications.
        """
        inbox: queue.Queue[Notification] = queue.Queue()
        unsubscribe = self.on_notification(inbox.put)
        with self._lock:
            self._queues[id(inbox)] = unsubscribe
        return inbox

    def remove_notifications(self, inbox: queue.Queue[Notification]) -> None:
        """Stops feeding a queue returned by ``notifications()``."""
        with self._lock:
            unsubscribe = self._queues.pop(id(inbox), None)
        if unsubscribe is not None:
            unsubscribe()

    # ------------------------------------------------------------------ waiting

    def wait_for(
        self,
        selector: str,
        *,
        count: int = 1,
        timeout: float = 10.0,
        interval: float = 0.1,
        max_interval: float = 1.0,
        unique: bool = False,
        cancel: threading.Event | None = None,
    ) -> NodeSummary:
        """Polls ``selector.validate`` until the selector matches (``uix.waiting.wait_for``); returns the 1st match."""
        return waiting.wait_for(
            self,
            selector,
            count=count,
            timeout=timeout,
            interval=interval,
            max_interval=max_interval,
            unique=unique,
            cancel=cancel,
        )

    def wait_for_gone(
        self,
        selector: str,
        *,
        timeout: float = 10.0,
        interval: float = 0.1,
        max_interval: float = 1.0,
        cancel: threading.Event | None = None,
    ) -> None:
        """Polls ``selector.validate`` until the selector matches nothing (see ``uix.waiting.wait_for_gone``)."""
        waiting.wait_for_gone(
            self, selector, timeout=timeout, interval=interval, max_interval=max_interval, cancel=cancel
        )

    # ------------------------------------------------------------------ lifetime

    def close(self) -> None:
        """Closes the connection (the daemon keeps running). Pending calls raise ``ConnectionLostError``."""
        self._fail_all("The client was closed.")
        self._transport.close()

    def __enter__(self) -> Self:
        return self

    def __exit__(
        self, exc_type: type[BaseException] | None, exc: BaseException | None, traceback: TracebackType | None
    ) -> None:
        self.close()

    def __repr__(self) -> str:
        state = "closed" if self._closed else "open"
        return f"<uix.Client pipe={self.pipe_name!r} {state}>"

    # ------------------------------------------------------------------ reader thread

    def _on_closed(self, error: BaseException | None) -> None:
        detail = f": {error}" if error is not None else ""
        self._fail_all(f"The connection to the Uix daemon was lost{detail}.")

    def _fail_all(self, reason: str) -> None:
        with self._lock:
            if not self._closed:
                self._closed = True
                self._close_reason = reason
            pending = list(self._pending.values())
            self._pending.clear()
        for item in pending:
            item.error = ConnectionLostError(self._close_reason or reason)
            item.event.set()

    def _on_line(self, line: bytes) -> None:
        try:
            message = json.loads(line)
        except ValueError:
            _log.warning("uix: ignoring a message that is not JSON: %.200r", line)
            return
        if not isinstance(message, dict):
            return
        if "id" in message and ("result" in message or "error" in message):
            self._on_response(message)
        elif "method" in message and "id" not in message:
            self._on_notification(message)

    def _on_response(self, message: dict[str, Any]) -> None:
        request_id = message.get("id")
        if request_id is None:
            # An error without id (e.g. the daemon could not parse a request): no call to match, so fail them all.
            error = error_from_response(message.get("error"))
            with self._lock:
                pending = list(self._pending.values())
                self._pending.clear()
            for item in pending:
                item.error = error
                item.event.set()
            return
        with self._lock:
            item = self._pending.pop(request_id, None) if isinstance(request_id, int) else None
        if item is None:
            return  # late answer of an abandoned call
        if "error" in message:
            item.error = error_from_response(message["error"])
        else:
            item.result = message.get("result")
        item.event.set()

    def _on_notification(self, message: dict[str, Any]) -> None:
        method = str(message.get("method"))
        raw = message.get("params")
        params: Any = raw
        known = NOTIFICATIONS.get(method)
        if known is not None and isinstance(raw, dict):
            try:
                params = known.from_dict(raw)
            except (KeyError, TypeError, ValueError):
                params = raw
        notification = Notification(method, params, raw)
        with self._lock:
            callbacks = list(self._callbacks)
        for callback in callbacks:
            try:
                callback(notification)
            except Exception:
                _log.exception("uix: notification callback failed")


UixClient = Client
"""Alias of ``Client``."""


def connect(
    *,
    autostart: bool = True,
    timeout: float = 10.0,
    pipe: str | None = None,
    client_name: str = "uix-python",
    uix_exe: str | None = None,
    repo: str | None = None,
) -> Client:
    """``Client.connect(...)``."""
    return Client.connect(
        autostart=autostart, timeout=timeout, pipe=pipe, client_name=client_name, uix_exe=uix_exe, repo=repo
    )


def _encode(message: dict[str, Any]) -> bytes:
    # Compact and without raw line breaks (json escapes them in strings): one NDJSON line per message.
    return json.dumps(message, separators=(",", ":"), ensure_ascii=False).encode("utf-8") + b"\n"
