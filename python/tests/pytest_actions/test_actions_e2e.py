"""End to end through ``uix.pytest``'s ``uix_actions``: a private daemon with actions (own pipe, ``--exit-with`` this
process, ``--no-hardware``) acts semantically on two techs – UIA (WPF TestApp) and MSAA (MSAA TestApp)."""

from __future__ import annotations

import os
import time
import traceback
from pathlib import Path

import pytest

import uix

WPF = 'window[process="Uix.TestApp.Wpf.exe"] >> '
MSAA = 'window[name="Uix MSAA Actions"] >> '
SECRET = "S3cr3t-Pytest-E2E"


def wait_for_line(variable: str, line: str, timeout: float = 5.0) -> None:
    path = Path(os.environ[variable])
    deadline = time.monotonic() + timeout
    lines: list[str] = []
    while time.monotonic() < deadline:
        if path.exists():
            lines = path.read_text(encoding="utf-8").splitlines()
            if line in lines:
                return
        time.sleep(0.05)
    pytest.fail(f"{variable}: no line {line!r} in {lines!r}")


def test_the_private_daemon_allows_only_the_test_apps(uix_actions: uix.Client) -> None:
    policy = uix_actions.hello.action_policy
    assert policy is not None and policy.enabled
    assert sorted(p.lower() for p in policy.processes) == ["uix.testapp.msaa.exe", "uix.testapp.wpf.exe"]
    assert "hardware" not in policy.modes
    assert "actions" in uix_actions.capabilities


def test_uia_click_type_and_select(uix_actions: uix.Client) -> None:
    click = uix_actions.click(WPF + 'button[aid="InvokeButton"]')
    assert click.executed and click.mode == "semantic" and click.method == "uia.invoke"
    wait_for_line("UIX_TEST_WPF_LOG", "click InvokeButton")

    typed = uix_actions.type_text(WPF + 'edit[aid="TextInput"]', "Grüße äöü", timeout=3)
    assert typed.executed and typed.verified and typed.method == "uia.setValue"
    properties = uix_actions.element_properties(typed.target.element_id).properties
    assert {p.name: p.value for p in properties}.get("Value.Value") == "Grüße äöü"

    selected = uix_actions.select(WPF + 'combobox[aid="ModeCombo"]', "Experte")
    assert selected.verified
    wait_for_line("UIX_TEST_WPF_LOG", "select ModeCombo=Experte")


def test_msaa_default_action_value_and_selection(uix_actions: uix.Client) -> None:
    click = uix_actions.click(MSAA + 'msaa::push-button[name="Ausführen"]')
    assert click.method == "msaa.doDefaultAction"
    wait_for_line("UIX_TEST_MSAA_LOG", "click Ausführen")

    typed = uix_actions.type_text(MSAA + 'msaa::text[name="Name"]', "Hallo")
    assert typed.method == "msaa.putValue" and typed.verified
    wait_for_line("UIX_TEST_MSAA_LOG", "value Name length 5")

    uix_actions.select(MSAA + 'msaa::list[name="Farben"]', item_nth=2)
    wait_for_line("UIX_TEST_MSAA_LOG", "select Farben=Grün")


def test_typed_errors(uix_actions: uix.Client) -> None:
    with pytest.raises(uix.NotActionableError) as ambiguous:
        uix_actions.click(WPF + "button", timeout=0.5)
    assert ambiguous.value.reason == "ambiguous"
    assert (ambiguous.value.count or 0) >= 2
    assert ambiguous.value.matches

    with pytest.raises(uix.ActionDeniedError) as scoped:
        uix_actions.click(WPF + 'button[aid="InvokeButton"]', process_scope=["Uix.TestApp.Msaa.exe"])
    assert scoped.value.reason == "notAllowlisted"

    for target in (WPF + 'edit[aid="PasswordInput"]', MSAA + 'msaa::text[name="Kennwort"]'):
        with pytest.raises(uix.ActionDeniedError) as sensitive:
            uix_actions.type_text(target, SECRET)
        assert sensitive.value.reason == "sensitiveTarget"
        assert SECRET not in "".join(traceback.format_exception(sensitive.value)) + repr(sensitive.value.data)

    with pytest.raises(uix.ActionDeniedError) as hardware:  # --no-hardware
        uix_actions.click(WPF + 'button[aid="InvokeButton"]', mode="hardware", timeout=0)
    assert hardware.value.reason == "modeNotAllowed"


def test_dry_run_does_nothing(uix_actions: uix.Client) -> None:
    before = Path(os.environ["UIX_TEST_WPF_LOG"]).read_text(encoding="utf-8")
    result = uix_actions.invoke(WPF + 'button[aid="InvokeButton"]', dry_run=True)
    assert result.dry_run and not result.executed and result.policy is None
    time.sleep(0.3)
    assert Path(os.environ["UIX_TEST_WPF_LOG"]).read_text(encoding="utf-8") == before
