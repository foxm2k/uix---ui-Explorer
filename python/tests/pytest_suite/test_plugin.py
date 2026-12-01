"""``uix.pytest``: fixtures ``uix_client``, ``wait_for`` and ``wait_for_gone``; opt-in only."""

from __future__ import annotations

import pytest

import uix

WINDOW = 'window[aid="FakeWindow"]'


def test_uix_client_is_one_connection_per_session(uix_client: uix.Client, request: pytest.FixtureRequest) -> None:
    assert uix_client.hello.protocol_version == uix.PROTOCOL_VERSION
    assert uix_client.hello.server_version == "9.9.9-test"
    assert request.getfixturevalue("uix_client") is uix_client


def test_same_client_in_the_next_test(uix_client: uix.Client) -> None:
    assert not uix_client.closed
    assert uix_client.tree_roots().nodes[0].element_id == "e:1"


def test_wait_for_fixture(wait_for, wait_for_gone) -> None:  # type: ignore[no-untyped-def]
    node = wait_for(f'{WINDOW} >> button[name="Element 2"]', timeout=5)
    assert isinstance(node, uix.NodeSummary)
    assert node.name == "Element 2"
    wait_for_gone(f'{WINDOW} >> button[name="Element 99"]', timeout=1)
    with pytest.raises(uix.WaitTimeoutError, match="Element 99"):
        wait_for(f'{WINDOW} >> button[name="Element 99"]', timeout=0.3)


def test_plugin_is_not_registered_without_opt_in(pytester: pytest.Pytester) -> None:
    pytester.makepyfile(
        """
        def test_needs_uix(uix_client):
            pass
        """
    )
    result = pytester.runpytest("-p", "no:cacheprovider")
    result.assert_outcomes(errors=1)
    result.stdout.fnmatch_lines(["*fixture 'uix_client' not found*"])


def test_options_are_registered(pytestconfig: pytest.Config) -> None:
    assert pytestconfig.getoption("uix_pipe")
    assert pytestconfig.getoption("uix_connect_timeout") == 10.0
