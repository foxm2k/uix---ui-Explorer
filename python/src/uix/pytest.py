"""Opt-in pytest plugin (SPEC-PHASE2 §9.5, SPEC-PHASE4 §10). Enable it in a ``conftest.py`` of your tests:

    pytest_plugins = ["uix.pytest"]

There is no ``pytest11`` entry point: installing ``uix-client`` never changes other pytest runs.

Fixtures:
    ``uix_client``  one ``uix.Client`` for the whole session (starts the daemon if needed, closed at the end)
    ``wait_for``    ``uix_client.wait_for`` – ``wait_for('… >> button[name="OK"]', timeout=5)`` returns the first match
    ``wait_for_gone``  ``uix_client.wait_for_gone``
    ``uix_actions`` a ``uix.Client`` of a private daemon *with actions* for the whole session: ``uix daemon
                    --allow-actions`` on its own pipe, only for the processes of ``--uix-allow-process``, with
                    ``--exit-with`` this test process (it never outlives the run) and without hardware input unless
                    ``--uix-allow-hardware``. Skipped without ``--uix-allow-process``.

Options: ``--uix-pipe NAME`` (connect to that pipe, no autostart), ``--uix-no-autostart``, ``--uix-connect-timeout S``;
for ``uix_actions``: ``--uix-allow-process EXE`` (repeatable), ``--uix-actions-policy FILE``, ``--uix-allow-hardware``,
``--uix-exe PATH`` (default: ``UIX_EXE``, ``PATH``, repository build).
"""

from __future__ import annotations

import os
import shutil
import subprocess
import tempfile
import time
import uuid
from collections.abc import Iterator
from pathlib import Path
from typing import Any, Protocol

import pytest

from . import _autostart
from ._client import Client
from ._generated.protocol import NodeSummary
from .errors import DaemonNotFoundError, UixTimeoutError


class WaitFor(Protocol):
    def __call__(self, selector: str, **kwargs: Any) -> NodeSummary: ...


class WaitForGone(Protocol):
    def __call__(self, selector: str, **kwargs: Any) -> None: ...


def pytest_addoption(parser: pytest.Parser) -> None:
    group = parser.getgroup("uix", "Uix daemon client (uix.pytest)")
    group.addoption("--uix-pipe", default=None, help="pipe name of the Uix daemon (default: discovery; no autostart)")
    group.addoption("--uix-no-autostart", action="store_true", default=False, help="never start the Uix daemon")
    group.addoption(
        "--uix-connect-timeout", type=float, default=10.0, help="seconds to connect (and start the daemon), default 10"
    )
    group.addoption(
        "--uix-allow-process",
        action="append",
        default=[],
        help="uix_actions: process the private action daemon may act on (image name or full path); repeatable",
    )
    group.addoption("--uix-actions-policy", default=None, help="uix_actions: policy file passed as --policy")
    group.addoption(
        "--uix-allow-hardware",
        action="store_true",
        default=False,
        help="uix_actions: allow hardware input (SendInput); default --no-hardware",
    )
    group.addoption("--uix-exe", default=None, help="uix_actions: the uix.exe to start (default: UIX_EXE, PATH, build)")


@pytest.fixture(scope="session")
def uix_client(pytestconfig: pytest.Config) -> Iterator[Client]:
    """One connection to the Uix daemon for the test session."""
    client = Client.connect(
        pipe=pytestconfig.getoption("uix_pipe"),
        autostart=not pytestconfig.getoption("uix_no_autostart"),
        timeout=pytestconfig.getoption("uix_connect_timeout"),
        client_name="uix-pytest",
    )
    try:
        yield client
    finally:
        client.close()


@pytest.fixture
def wait_for(uix_client: Client) -> WaitFor:
    """``uix_client.wait_for``: waits until a selector matches and returns the first match."""
    return uix_client.wait_for


@pytest.fixture
def wait_for_gone(uix_client: Client) -> WaitForGone:
    """``uix_client.wait_for_gone``: waits until a selector matches nothing."""
    return uix_client.wait_for_gone


@pytest.fixture(scope="session")
def uix_actions(pytestconfig: pytest.Config) -> Iterator[Client]:
    """A client of a private Uix daemon with actions for ``--uix-allow-process`` (SPEC-PHASE4 §10).

    The daemon runs on its own pipe (never the session's), ends with this test process (``--exit-with``) and is stopped
    at the end of the session; its audit log goes to a temporary directory. Without ``--uix-allow-hardware`` it never
    sends real mouse or keyboard input.
    """
    processes: list[str] = pytestconfig.getoption("uix_allow_process") or []
    if not processes:
        pytest.skip("uix_actions needs --uix-allow-process EXE (the processes the action daemon may act on)")
    exe_option = pytestconfig.getoption("uix_exe")
    exe = _autostart.find_uix_exe(str(Path(exe_option).resolve()) if exe_option else None)
    pipe = f"uix.pytest.{uuid.uuid4().hex}"
    work = Path(tempfile.mkdtemp(prefix="uix-pytest-actions-"))
    arguments = [str(exe), "daemon", "--pipe", pipe, "--exit-with", str(os.getpid()), "--allow-actions"]
    for process in processes:
        arguments += ["--allow-process", process]
    if not pytestconfig.getoption("uix_allow_hardware"):
        arguments.append("--no-hardware")
    policy = pytestconfig.getoption("uix_actions_policy")
    if policy:
        # Resolved here: the daemon runs in the folder of uix.exe, not where pytest runs.
        arguments += ["--policy", str(Path(policy).resolve())]
    arguments += ["--audit-log", str(work / "actions.log")]
    log = work / "daemon.log"
    with open(log, "wb") as stderr:
        daemon = subprocess.Popen(
            arguments,
            cwd=str(exe.parent),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=stderr,
            close_fds=True,
            creationflags=_autostart.CREATE_NO_WINDOW,
        )
    try:
        client = _connect_private(daemon, pipe, pytestconfig.getoption("uix_connect_timeout"), log)
        try:
            yield client
        finally:
            client.close()
    finally:
        if daemon.poll() is None:
            daemon.terminate()
        try:
            daemon.wait(timeout=10)
        except subprocess.TimeoutExpired:
            daemon.kill()
            daemon.wait(timeout=10)
        shutil.rmtree(work, ignore_errors=True)


def _connect_private(daemon: subprocess.Popen[bytes], pipe: str, timeout: float, log: Path) -> Client:
    deadline = time.monotonic() + max(timeout, 5.0)
    while True:
        if daemon.poll() is not None:
            detail = log.read_text(encoding="utf-8", errors="replace").strip()
            raise DaemonNotFoundError(f"The action daemon ended with exit code {daemon.returncode}: {detail}")
        try:
            return Client.connect(pipe=pipe, autostart=False, timeout=2.0, client_name="uix-pytest-actions")
        except (DaemonNotFoundError, UixTimeoutError):
            if time.monotonic() >= deadline:
                raise
            time.sleep(0.1)
