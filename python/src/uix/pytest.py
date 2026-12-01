"""Opt-in pytest plugin (SPEC-PHASE2 §9.5). Enable it in a ``conftest.py`` of your tests:

    pytest_plugins = ["uix.pytest"]

There is no ``pytest11`` entry point: installing ``uix-client`` never changes other pytest runs.

Fixtures:
    ``uix_client``  one ``uix.Client`` for the whole session (starts the daemon if needed, closed at the end)
    ``wait_for``    ``uix_client.wait_for`` – ``wait_for('… >> button[name="OK"]', timeout=5)`` returns the first match
    ``wait_for_gone``  ``uix_client.wait_for_gone``

Options: ``--uix-pipe NAME`` (connect to that pipe, no autostart), ``--uix-no-autostart``, ``--uix-connect-timeout S``.
"""

from __future__ import annotations

from collections.abc import Iterator
from typing import Any, Protocol

import pytest

from ._client import Client
from ._generated.protocol import NodeSummary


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
