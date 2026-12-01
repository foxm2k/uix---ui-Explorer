"""Named-pipe transport with overlapped I/O via ``ctypes`` (SPEC-PHASE2 §9.2).

A handle opened without ``FILE_FLAG_OVERLAPPED`` serialises all I/O on it: a ``ReadFile`` blocking in the reader thread
would block every ``WriteFile``, so neither further requests nor ``$/cancelRequest`` could go out while waiting for an
answer. With an overlapped handle one reader thread and one writer thread work on the same handle in parallel. Both wait
on their I/O event *and* a shared stop event, so ``close()`` ends them at once (``CancelIoEx``), never leaving a Python
process or a pytest run hanging on a pipe.

Only the standard library is used (no ``_winapi``, no asyncio).
"""

from __future__ import annotations

import ctypes
import logging
import queue
import sys
import threading
import time
from collections.abc import Callable
from ctypes import wintypes
from typing import Any

_log = logging.getLogger("uix")

PIPE_PREFIX = "\\\\.\\pipe\\"

_GENERIC_READ = 0x80000000
_GENERIC_WRITE = 0x40000000
_OPEN_EXISTING = 3
_FILE_FLAG_OVERLAPPED = 0x40000000
# The daemon may identify, but never impersonate, this client.
_SECURITY_SQOS_PRESENT = 0x00100000
_SECURITY_IDENTIFICATION = 0x00010000

_ERROR_FILE_NOT_FOUND = 2
_ERROR_BROKEN_PIPE = 109
_ERROR_PIPE_BUSY = 231
_ERROR_PIPE_NOT_CONNECTED = 233
_ERROR_NO_DATA = 232
_ERROR_OPERATION_ABORTED = 995
_ERROR_IO_PENDING = 997
_ERROR_NOT_FOUND = 1168
_CLOSED_ERRORS = {_ERROR_BROKEN_PIPE, _ERROR_PIPE_NOT_CONNECTED, _ERROR_NO_DATA, _ERROR_OPERATION_ABORTED}

_WAIT_OBJECT_0 = 0
_INFINITE = 0xFFFFFFFF
_INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value

_READ_CHUNK = 64 * 1024
#: How long ``close()`` waits for the I/O threads; they normally end within milliseconds.
_JOIN_TIMEOUT = 2.0
#: How long ``close()`` lets the writer finish queued messages before it cancels the I/O.
_DRAIN_TIMEOUT = 0.2


class _Overlapped(ctypes.Structure):
    _fields_ = (
        ("Internal", ctypes.c_size_t),
        ("InternalHigh", ctypes.c_size_t),
        ("Offset", wintypes.DWORD),
        ("OffsetHigh", wintypes.DWORD),
        ("hEvent", wintypes.HANDLE),
    )


_kernel32: Any = None


def kernel32() -> Any:
    """``kernel32`` with the prototypes this module needs (own ``WinDLL`` instance, so other code is unaffected)."""
    global _kernel32
    if _kernel32 is None:
        if sys.platform != "win32":
            raise OSError("The Uix client needs Windows (named pipes of the Uix daemon).")
        k = ctypes.WinDLL("kernel32", use_last_error=True)
        lp_overlapped = ctypes.POINTER(_Overlapped)
        lp_dword = ctypes.POINTER(wintypes.DWORD)
        prototypes: dict[str, tuple[Any, list[Any]]] = {
            "CreateFileW": (
                wintypes.HANDLE,
                [
                    wintypes.LPCWSTR,
                    wintypes.DWORD,
                    wintypes.DWORD,
                    wintypes.LPVOID,
                    wintypes.DWORD,
                    wintypes.DWORD,
                    wintypes.HANDLE,
                ],
            ),
            "ReadFile": (wintypes.BOOL, [wintypes.HANDLE, wintypes.LPVOID, wintypes.DWORD, lp_dword, lp_overlapped]),
            "WriteFile": (wintypes.BOOL, [wintypes.HANDLE, wintypes.LPCVOID, wintypes.DWORD, lp_dword, lp_overlapped]),
            "GetOverlappedResult": (wintypes.BOOL, [wintypes.HANDLE, lp_overlapped, lp_dword, wintypes.BOOL]),
            "CancelIoEx": (wintypes.BOOL, [wintypes.HANDLE, lp_overlapped]),
            "CreateEventW": (wintypes.HANDLE, [wintypes.LPVOID, wintypes.BOOL, wintypes.BOOL, wintypes.LPCWSTR]),
            "SetEvent": (wintypes.BOOL, [wintypes.HANDLE]),
            "ResetEvent": (wintypes.BOOL, [wintypes.HANDLE]),
            "WaitForMultipleObjects": (
                wintypes.DWORD,
                [wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE), wintypes.BOOL, wintypes.DWORD],
            ),
            "WaitNamedPipeW": (wintypes.BOOL, [wintypes.LPCWSTR, wintypes.DWORD]),
            "CloseHandle": (wintypes.BOOL, [wintypes.HANDLE]),
            "GetCurrentProcessId": (wintypes.DWORD, []),
            "ProcessIdToSessionId": (wintypes.BOOL, [wintypes.DWORD, lp_dword]),
        }
        for name, (restype, argtypes) in prototypes.items():
            function = getattr(k, name)
            function.restype = restype
            function.argtypes = argtypes
        _kernel32 = k
    return _kernel32


def _winerror(code: int, what: str) -> OSError:
    error = ctypes.WinError(code)
    error.strerror = f"{what}: {error.strerror}"
    return error


def pipe_path(name: str) -> str:
    """``\\\\.\\pipe\\<name>``; a name that already is a full path stays as it is."""
    return name if name.lower().startswith(PIPE_PREFIX.lower()) else PIPE_PREFIX + name


def open_pipe(name: str, deadline: float) -> int:
    """Opens the daemon pipe for overlapped I/O.

    A busy pipe (the daemon is between two server instances) is retried until ``deadline`` (``time.monotonic()``).
    Raises ``FileNotFoundError`` if nobody listens on the pipe and ``TimeoutError`` if it stayed busy.
    """
    k = kernel32()
    path = pipe_path(name)
    while True:
        handle = k.CreateFileW(
            path,
            _GENERIC_READ | _GENERIC_WRITE,
            0,
            None,
            _OPEN_EXISTING,
            _FILE_FLAG_OVERLAPPED | _SECURITY_SQOS_PRESENT | _SECURITY_IDENTIFICATION,
            None,
        )
        if handle is not None and handle != _INVALID_HANDLE_VALUE:
            return int(handle)
        error = ctypes.get_last_error()
        if error == _ERROR_FILE_NOT_FOUND:
            raise FileNotFoundError(f"No Uix daemon is listening on {path}.")
        if error != _ERROR_PIPE_BUSY:
            raise _winerror(error, f"Could not open {path}")
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise TimeoutError(f"{path} stayed busy.")
        # Returns as soon as an instance is free (or after the slice); then CreateFileW again.
        k.WaitNamedPipeW(path, max(1, min(int(remaining * 1000), 100)))


def current_session_id() -> int:
    """Windows session of this process (the daemon pipe is per session)."""
    k = kernel32()
    session = wintypes.DWORD()
    if not k.ProcessIdToSessionId(k.GetCurrentProcessId(), ctypes.byref(session)):
        raise _winerror(ctypes.get_last_error(), "ProcessIdToSessionId failed")
    return int(session.value)


class _Closed(Exception):
    """The stop event ended a pending I/O operation."""


class PipeTransport:
    """Duplex NDJSON transport on an overlapped pipe handle.

    ``on_line`` receives every complete line (without the newline) on the reader thread; ``on_closed`` is called exactly
    once when the connection ends, with ``None`` for an orderly end (EOF, ``close()``) or the error that ended it.
    ``send`` only queues: the writer thread writes in order, so a caller never blocks on a full pipe.
    """

    def __init__(
        self,
        handle: int,
        on_line: Callable[[bytes], None],
        on_closed: Callable[[BaseException | None], None],
        name: str = "uix",
    ) -> None:
        k = kernel32()
        self._handle = handle
        self._on_line = on_line
        self._on_closed = on_closed
        self._stop = k.CreateEventW(None, True, False, None)  # manual reset: stays set for both threads
        self._read_event = k.CreateEventW(None, True, False, None)
        self._write_event = k.CreateEventW(None, True, False, None)
        if not self._stop or not self._read_event or not self._write_event:
            error = ctypes.get_last_error()
            for event in (self._stop, self._read_event, self._write_event):
                if event:
                    k.CloseHandle(event)
            k.CloseHandle(handle)
            raise _winerror(error, "CreateEventW failed")
        self._outbox: queue.SimpleQueue[bytes | None] = queue.SimpleQueue()
        self._state_lock = threading.Lock()
        self._closing = False
        self._closed_reported = False
        self._released = False
        self._reader = threading.Thread(target=self._read_loop, name=f"{name}-pipe-reader", daemon=True)
        self._writer = threading.Thread(target=self._write_loop, name=f"{name}-pipe-writer", daemon=True)
        self._reader.start()
        self._writer.start()

    @property
    def closed(self) -> bool:
        return self._closing

    def send(self, line: bytes) -> None:
        """Queues one message (must already end with ``\\n``). Raises ``BrokenPipeError`` after the end."""
        if self._closing:
            raise BrokenPipeError("The connection to the Uix daemon is closed.")
        self._outbox.put(line)

    def close(self) -> None:
        """Ends both I/O threads and closes the handle; safe to call from any thread, repeatedly.

        Messages queued before (e.g. the ``$/cancelRequest`` of a call that just timed out) still go out if the pipe
        takes them within ``_DRAIN_TIMEOUT``; then every pending read and write is cancelled.
        """
        self._shutdown(None, drain=True)

    # ------------------------------------------------------------------ internals

    def _shutdown(self, error: BaseException | None, drain: bool = False) -> None:
        with self._state_lock:
            first = not self._closing
            self._closing = True  # send() refuses from now on
        if first:
            self._outbox.put(None)  # behind everything already queued
            if drain and threading.current_thread() is not self._writer:
                self._writer.join(_DRAIN_TIMEOUT)
            k = kernel32()
            k.SetEvent(self._stop)
            k.CancelIoEx(self._handle, None)  # every pending read/write on the handle, from any thread
        self._report_closed(error)
        if threading.current_thread() in (self._reader, self._writer):
            # Called from an I/O thread (e.g. close() in a notification callback): it cannot join itself, so another
            # thread waits for both and releases the handles once they ended.
            threading.Thread(target=self._join_and_release, name="uix-pipe-shutdown", daemon=True).start()
        else:
            self._join_and_release()

    @property
    def reader_thread(self) -> threading.Thread:
        """The thread that reads answers and runs notification callbacks."""
        return self._reader

    def _join_and_release(self) -> None:
        for thread in (self._reader, self._writer):
            thread.join(_JOIN_TIMEOUT)
        self._release()

    def _report_closed(self, error: BaseException | None) -> None:
        with self._state_lock:
            if self._closed_reported:
                return
            self._closed_reported = True
        try:
            self._on_closed(error)
        except Exception:  # pragma: no cover - callback bug must not break the shutdown
            _log.exception("uix: connection-closed callback failed")

    def _release(self) -> None:
        # Only when both threads are gone: their OVERLAPPED structures and buffers must outlive any pending I/O.
        if self._reader.is_alive() or self._writer.is_alive():
            _log.warning("uix: pipe I/O threads did not stop; the handle is left to process exit")
            return
        with self._state_lock:
            if self._released:
                return
            self._released = True
        k = kernel32()
        for handle in (self._handle, self._stop, self._read_event, self._write_event):
            k.CloseHandle(handle)

    def _wait(self, overlapped: _Overlapped, event: int) -> int:
        """Waits for one overlapped operation; returns the transferred bytes. Raises ``_Closed`` or ``OSError``."""
        k = kernel32()
        handles = (wintypes.HANDLE * 2)(event, self._stop)
        result = k.WaitForMultipleObjects(2, handles, False, _INFINITE)
        wait_error = ctypes.get_last_error() if result not in (_WAIT_OBJECT_0, _WAIT_OBJECT_0 + 1) else 0
        transferred = wintypes.DWORD()
        if result != _WAIT_OBJECT_0:
            # Stop (or a failed wait): cancel this operation and wait until the kernel is done with the buffers.
            k.CancelIoEx(self._handle, ctypes.byref(overlapped))
            k.GetOverlappedResult(self._handle, ctypes.byref(overlapped), ctypes.byref(transferred), True)
            if wait_error:
                raise _winerror(wait_error, "WaitForMultipleObjects failed")
            raise _Closed
        if not k.GetOverlappedResult(self._handle, ctypes.byref(overlapped), ctypes.byref(transferred), False):
            error = ctypes.get_last_error()
            if error in _CLOSED_ERRORS:
                raise _Closed
            raise _winerror(error, "Pipe I/O failed")
        return int(transferred.value)

    def _read_loop(self) -> None:
        k = kernel32()
        buffer = ctypes.create_string_buffer(_READ_CHUNK)
        pending = bytearray()
        error: BaseException | None = None
        try:
            while not self._closing:
                overlapped = _Overlapped()
                overlapped.hEvent = self._read_event
                k.ResetEvent(self._read_event)
                if not k.ReadFile(self._handle, buffer, _READ_CHUNK, None, ctypes.byref(overlapped)):
                    code = ctypes.get_last_error()
                    if code in _CLOSED_ERRORS:
                        break
                    if code != _ERROR_IO_PENDING:
                        raise _winerror(code, "ReadFile failed")
                count = self._wait(overlapped, self._read_event)
                if count == 0:
                    continue
                # Only the new chunk is searched for line ends: large messages (screenshots) stay linear.
                chunk = ctypes.string_at(buffer, count)
                start = 0
                while (end := chunk.find(b"\n", start)) >= 0:
                    pending += chunk[start:end]
                    line = bytes(pending).rstrip(b"\r")
                    pending.clear()
                    start = end + 1
                    if line:
                        self._deliver(line)
                pending += chunk[start:]
        except _Closed:
            pass
        except Exception as failure:
            error = failure
        # EOF, error or close(): end the writer as well and report once.
        if not self._closing:
            threading.Thread(target=self._shutdown, args=(error,), name="uix-pipe-shutdown", daemon=True).start()

    def _deliver(self, line: bytes) -> None:
        try:
            self._on_line(line)
        except Exception:  # pragma: no cover - a handler bug must not kill the reader
            _log.exception("uix: failed to handle a message from the daemon")

    def _write_loop(self) -> None:
        k = kernel32()
        error: BaseException | None = None
        try:
            while True:
                item = self._outbox.get()
                if item is None:
                    return
                data = ctypes.create_string_buffer(item, len(item))
                offset = 0
                while offset < len(item):
                    overlapped = _Overlapped()
                    overlapped.hEvent = self._write_event
                    k.ResetEvent(self._write_event)
                    if not k.WriteFile(
                        self._handle, ctypes.byref(data, offset), len(item) - offset, None, ctypes.byref(overlapped)
                    ):
                        code = ctypes.get_last_error()
                        if code in _CLOSED_ERRORS:
                            raise _Closed
                        if code != _ERROR_IO_PENDING:
                            raise _winerror(code, "WriteFile failed")
                    written = self._wait(overlapped, self._write_event)
                    if written == 0:
                        raise _winerror(_ERROR_NO_DATA, "WriteFile wrote nothing")
                    offset += written
        except _Closed:
            if self._closing:
                return
            error = BrokenPipeError("The Uix daemon closed the connection.")
        except Exception as failure:
            error = failure
        threading.Thread(target=self._shutdown, args=(error,), name="uix-pipe-shutdown", daemon=True).start()
