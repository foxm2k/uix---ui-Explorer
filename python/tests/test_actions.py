"""Action methods (SPEC-PHASE4 §10) against the real daemon RPC host with the action pipeline and a fake driver.

Started by ``tests/Uix.Python.Tests``: ``UIX_TEST_ACTION_PIPE`` allows ``fake.exe`` and ``other.exe`` (fake tree: window
``e:2`` → buttons ``e:100…e:104`` named ``Element 0…4`` of ``fake.exe``; ``e:103`` is editable, ``e:104`` editable and
sensitive), ``UIX_TEST_READONLY_PIPE`` is a daemon without ``--allow-actions``. ``UIX_TEST_SECRET`` is the text the host
searches for in the audit and the daemon log afterwards.
"""

from __future__ import annotations

import os
import threading
import traceback
import unittest

import uix

PIPE = os.environ.get("UIX_TEST_ACTION_PIPE")
READONLY_PIPE = os.environ.get("UIX_TEST_READONLY_PIPE")
SECRET = os.environ.get("UIX_TEST_SECRET", "S3cr3t-Py-Pa55")
BUTTON = 'window >> button[name="Element 1"]'


class TargetTests(unittest.TestCase):
    def test_element_ids_and_selectors_are_told_apart(self) -> None:
        self.assertEqual(uix.parse_target("e:42"), ("e:42", None))
        self.assertEqual(uix.parse_target("window >> button"), (None, "window >> button"))
        self.assertEqual(uix.parse_target("e:42 >> button"), (None, "e:42 >> button"))
        self.assertEqual(uix.parse_target("E:42"), (None, "E:42"))
        # Review finding (S22): only ASCII digits and no trailing line break make an element id.
        self.assertEqual(uix.parse_target("e:5\n"), (None, "e:5\n"))
        self.assertEqual(uix.parse_target("e:\u0663"), (None, "e:\u0663"))
        node = uix.NodeSummary(element_id="e:7", tech="uia", role="button", pid=1, is_offscreen=False)
        self.assertEqual(uix.parse_target(node), ("e:7", None))
        for bad in ("", "   "):
            with self.assertRaises(ValueError):
                uix.parse_target(bad)

    def test_type_params_repr_never_shows_the_text(self) -> None:
        params = uix.TypeParams(text=SECRET, selector=BUTTON, sensitive=True)
        self.assertNotIn(SECRET, repr(params))
        self.assertNotIn(SECRET, str(params))
        self.assertIn(f"text=<redacted {len(SECRET)} chars>", repr(params))
        self.assertIn("sensitive=True", repr(params))
        self.assertEqual(params.to_dict()["text"], SECRET)  # the wire form still carries it
        broken = uix.TypeParams(text=None, selector=BUTTON)  # type: ignore[arg-type]
        self.assertIn("text=<redacted ? chars>", repr(broken))  # a repr never raises

    def test_recorded_step_repr_never_shows_the_text(self) -> None:
        step = uix.RecordedStep(id=1, kind=uix.RecordedStepKind.TYPE, warnings=[], text=SECRET, selector=BUTTON)
        export = uix.CodeExportParams(steps=[step], language=uix.CodeLanguage.PYTHON)
        for text in (repr(step), str(step), repr(export), repr(uix.RecorderStopResult(steps=[step]))):
            self.assertNotIn(SECRET, text)
        self.assertIn(f"text=<redacted {len(SECRET)} chars>", repr(step))
        self.assertIn("kind=", repr(step))
        self.assertEqual(step.to_dict()["text"], SECRET)  # the wire form still carries it

    def test_action_errors_expose_the_error_data(self) -> None:
        error = uix.NotActionableError(
            "The selector is ambiguous.",
            code=-32011,
            data={"reason": "ambiguous", "count": 3, "waitedMs": 120, "unmet": ["unique"], "matches": []},
        )
        self.assertEqual((error.reason, error.count, error.waited_ms, error.unmet), ("ambiguous", 3, 120, ("unique",)))
        self.assertFalse(error.partial)
        self.assertEqual(str(error), "NotActionable (ambiguous, 3 matches, unmet: unique): The selector is ambiguous.")
        failed = uix.ActionFailedError("Dropped.", code=-32012, data={"reason": "inputInterrupted", "partial": True})
        self.assertTrue(failed.partial)
        self.assertEqual(str(failed), "ActionFailed (inputInterrupted, partly done): Dropped.")
        self.assertIsNone(uix.ActionsDisabledError("Off.", code=-32009).data)
        for cls in (uix.ActionDeniedError, uix.NotActionableError, uix.ActionFailedError, uix.ActionsDisabledError):
            self.assertTrue(issubclass(cls, uix.UixError))


@unittest.skipUnless(PIPE and READONLY_PIPE, "needs UIX_TEST_ACTION_PIPE and UIX_TEST_READONLY_PIPE")
class ActionDaemonTests(unittest.TestCase):
    client: uix.Client

    def setUp(self) -> None:
        self.client = uix.connect(pipe=PIPE, timeout=5)
        self.addCleanup(self.client.close)

    def test_the_daemon_announces_actions(self) -> None:
        self.assertIn("actions", self.client.capabilities)
        policy = self.client.hello.action_policy
        self.assertIsNotNone(policy)
        assert policy is not None
        self.assertTrue(policy.enabled)

    def test_click_by_selector_element_id_and_node(self) -> None:
        result = self.client.click(BUTTON)
        self.assertIsInstance(result, uix.ActionResult)
        self.assertTrue(result.executed)
        self.assertFalse(result.dry_run)
        self.assertEqual(result.target.element_id, "e:101")
        self.assertEqual(result.target.name, "Element 1")

        self.assertEqual(self.client.click("e:102").target.element_id, "e:102")
        node = self.client.tree_children("e:2").nodes[0]
        self.assertEqual(self.client.invoke(node).target.element_id, node.element_id)
        self.assertEqual(self.client.focus("e:100", timeout=1, mode="semantic").target.element_id, "e:100")
        self.assertEqual(self.client.invoke("e:100", mode="semantic", dry_run=True).mode, "semantic")

    def test_options_reach_the_daemon(self) -> None:
        result = self.client.click(BUTTON, button="right", double=True, modifiers=["ctrl"], offset=(3, 4), dry_run=True)
        self.assertFalse(result.executed)
        self.assertTrue(result.dry_run)
        self.assertIsNone(result.policy)
        selected = self.client.select("e:2", "Element 3", dry_run=True, timeout=0)
        self.assertTrue(selected.dry_run)
        keys = self.client.send_keys("e:103", "Ctrl+A Delete", dry_run=True)
        self.assertTrue(keys.dry_run)
        with self.assertRaises(ValueError):
            self.client.select("e:2", "Element 3", item_nth=2)
        with self.assertRaises(ValueError):
            self.client.click(BUTTON, timeout=61)
        with self.assertRaises(ValueError):
            self.client.type_text("e:103", "")

    def test_type_text_never_echoes_the_text(self) -> None:
        result = self.client.type_text("e:103", SECRET, timeout=2)
        self.assertTrue(result.executed)
        self.assertNotIn(SECRET, repr(result))

    def test_ambiguous_target_raises_not_actionable_with_count_and_matches(self) -> None:
        with self.assertRaises(uix.NotActionableError) as caught:
            self.client.click("window >> button", timeout=0.5)
        error = caught.exception
        self.assertEqual(error.reason, "ambiguous")
        self.assertEqual(error.count, 5)
        self.assertIsNotNone(error.waited_ms)
        self.assertEqual(error.matches[0].element_id, "e:100")
        self.assertIsInstance(error.matches[0], uix.NodeSummary)
        self.assertTrue(str(error).startswith("NotActionable (ambiguous, 5 matches"), str(error))

        with self.assertRaises(uix.NotActionableError) as missing:
            self.client.click('window >> button[name="Nope"]', timeout=0)
        self.assertEqual((missing.exception.reason, missing.exception.count), ("notFound", 0))

    def test_process_scope_narrows_and_denies_without_the_secret(self) -> None:
        with self.assertRaises(uix.ActionDeniedError) as caught:
            self.client.type_text(BUTTON, SECRET, process_scope=["other.exe"])
        error = caught.exception
        self.assertEqual(error.reason, "notAllowlisted")
        self.assertEqual(error.process, "fake.exe")
        self.assert_no_secret(error)
        # Within the scope it works.
        self.assertTrue(self.client.click(BUTTON, process_scope=["fake.exe"]).executed)

    def test_a_sensitive_target_is_refused_and_the_secret_stays_out_of_the_exception(self) -> None:
        with self.assertRaises(uix.ActionDeniedError) as caught:
            self.client.type_text("e:104", SECRET)
        self.assertEqual(caught.exception.reason, "sensitiveTarget")
        self.assert_no_secret(caught.exception)

    def test_cancel_event_aborts_while_waiting(self) -> None:
        cancel = threading.Event()
        threading.Timer(0.3, cancel.set).start()
        with self.assertRaises(uix.RequestCancelledError):
            self.client.click('window >> button[name="Nope"]', timeout=10, cancel=cancel)

    def test_a_read_only_daemon_raises_actions_disabled_and_dry_runs_name_the_policy(self) -> None:
        with uix.connect(pipe=READONLY_PIPE, timeout=5) as client:
            with self.assertRaises(uix.ActionsDisabledError) as caught:
                client.type_text(BUTTON, SECRET)
            self.assertIn("--allow-actions", str(caught.exception))
            self.assert_no_secret(caught.exception)
            dry = client.click(BUTTON, dry_run=True)
            self.assertFalse(dry.executed)
            self.assertEqual(dry.policy, "actionsDisabled")

    def assert_no_secret(self, error: BaseException) -> None:
        text = "".join(traceback.format_exception(error)) + repr(error) + repr(getattr(error, "data", None))
        self.assertNotIn(SECRET, text)


if __name__ == "__main__":
    unittest.main()
