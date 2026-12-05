"""The client against the real daemon RPC host on a fake platform.

``UIX_TEST_PIPE`` is started by ``tests/Uix.Python.Tests``. Fake tree: desktop ``e:1`` → window ``e:2``
(``aid=FakeWindow``) → buttons ``e:100…`` named ``Element 0…`` stacked 100 px apart. Test hooks of the host:
``tree.ancestors`` of ``e:104`` hangs until it is cancelled (the host counts the cancellations), and ``highlight.show``
with the label ``test:children=N`` changes the number of buttons.
"""

from __future__ import annotations

import contextlib
import os
import threading
import time
import unittest

import uix

PIPE = os.environ.get("UIX_TEST_PIPE")
HUNG = "e:104"
WINDOW = 'window[aid="FakeWindow"]'


def set_children(client: uix.Client, count: int) -> None:
    target = uix.HighlightTarget(rect=uix.Rect(x=0, y=0, width=1, height=1))
    client.highlight_show([target], label=f"test:children={count}")


@unittest.skipUnless(PIPE, "needs UIX_TEST_PIPE (TestDaemon of tests/Uix.Python.Tests)")
class FakeDaemonTests(unittest.TestCase):
    client: uix.Client

    def setUp(self) -> None:
        self.client = uix.connect(pipe=PIPE, timeout=5)
        self.addCleanup(self.client.close)
        set_children(self.client, 5)

    # ------------------------------------------------------------------ basics

    def test_connect_says_hello_quickly(self) -> None:
        began = time.perf_counter()
        with uix.connect(pipe=PIPE, client_name="speed-test") as client:
            elapsed = time.perf_counter() - began
            self.assertEqual(client.hello.protocol_version, uix.PROTOCOL_VERSION)
            self.assertEqual(client.hello.server_version, "9.9.9-test")
            self.assertTrue({"screenshot", "fuzzy", "spatial"} <= client.capabilities)
            self.assertTrue(client.has_capability("selectors"))
            self.assertFalse(client.daemon_started)
        self.assertLess(elapsed, 0.2, "SPEC-PHASE2 §11: connect to a running daemon <= 200 ms")
        self.assertTrue(client.closed)

    def test_tree_and_properties_are_typed(self) -> None:
        roots = self.client.tree_roots()
        self.assertEqual(roots.nodes[0].element_id, "e:1")
        children = self.client.tree_children("e:2", view=uix.TreeView.CONTROL, offset=1, limit=2)
        self.assertEqual(children.total, 5)
        self.assertEqual([n.name for n in children.nodes], ["Element 1", "Element 2"])
        self.assertEqual(children.nodes[0].rect, uix.Rect(x=0, y=100, width=80, height=100))
        path = self.client.tree_ancestors("e:103")
        self.assertEqual([n.role for n in path.nodes], ["pane", "window", "button"])
        properties = self.client.element_properties("e:100")
        self.assertIn("Invoke", properties.patterns)
        self.assertIs(properties.properties[1].value_type, uix.PropertyValueType.BOOL)

    def test_daemon_errors_become_typed_exceptions(self) -> None:
        with self.assertRaises(uix.ElementStaleError) as stale:
            self.client.element_properties("e:999")
        self.assertEqual(stale.exception.code, -32002)
        with self.assertRaises(uix.InvalidParamsError):
            self.client.element_properties("bogus")
        with self.assertRaises(uix.SelectorSyntaxError) as syntax:
            self.client.selector_validate("window[name=")
        self.assertIsNotNone(syntax.exception.start)
        self.assertGreater(len(syntax.exception.expected), 0)
        with self.assertRaises(uix.InvalidParamsError):
            self.client.element_screenshot()  # neither elementId nor rect
        with self.assertRaises(uix.NotCapturableError):
            self.client.element_screenshot(rect=uix.Rect(x=5000, y=5000, width=10, height=10))
        # The connection is still fine afterwards.
        self.assertEqual(self.client.tree_roots().nodes[0].element_id, "e:1")

    def test_generic_call_and_unknown_methods(self) -> None:
        result = self.client.call("selector.parse", {"text": "window  >>button"})
        self.assertEqual(result["canonical"], "window >> button")
        parsed = self.client.call("selector.parse", uix.SelectorParseParams(text="button"))
        self.assertTrue(parsed["ok"])
        with self.assertRaises(uix.UixError) as unknown:
            self.client.call("no.such.method")
        self.assertEqual(unknown.exception.code, -32601)

    def test_screenshot_png(self) -> None:
        shot = self.client.element_screenshot(element_id="e:101", padding=2, max_dimension=50)
        png = shot.png_bytes()
        self.assertEqual(png[:8], b"\x89PNG\r\n\x1a\n")
        self.assertEqual(int.from_bytes(png[16:20], "big"), shot.width)
        self.assertEqual(int.from_bytes(png[20:24], "big"), shot.height)
        self.assertLessEqual(max(shot.width, shot.height), 50)
        # Padding 2 on every side, clipped at the left edge of the (fake) virtual screen.
        self.assertEqual(shot.rect, uix.Rect(x=0, y=98, width=82, height=104))

    def test_snapshot_by_id_selector_and_summary(self) -> None:
        snapshot = self.client.snapshot("e:2")
        self.assertEqual(snapshot.text.splitlines()[0], 'window "Fake App" e:2 fake.exe')
        self.assertTrue(snapshot.text.splitlines()[1].startswith('  button "Element 0'))
        self.assertEqual([n.element_id for n in snapshot.nodes], ["e:2", "e:100", "e:101", "e:102", "e:103", "e:104"])
        self.assertFalse(snapshot.truncated)
        by_selector = self.client.snapshot(WINDOW, max_nodes=2)
        self.assertTrue(by_selector.truncated)
        self.assertIn("call again with elementId=e:101", by_selector.text)
        button = self.client.selector_validate(WINDOW + " >> button", max_results=1).matches[0]
        self.assertTrue(self.client.snapshot(button).text.startswith('button "Element 0'))
        with self.assertRaises(uix.InvalidParamsError) as many:
            self.client.snapshot(WINDOW + " >> button")
        self.assertIn("matches 5 elements", str(many.exception))

    def test_annotated_screenshot_with_legend(self) -> None:
        shot = self.client.annotated_screenshot("e:2", max_dimension=200, max_marks=3)
        png = shot.png_bytes()
        self.assertEqual(png[:8], b"\x89PNG\r\n\x1a\n")
        self.assertEqual((shot.width, shot.height), (200, 150))
        self.assertEqual([m.label for m in shot.marks], [100, 101, 102])
        self.assertTrue(shot.truncated)
        self.assertEqual(shot.marks[1].image_rect, uix.Rect(x=0, y=25, width=20, height=25))
        lines = shot.legend().splitlines()
        self.assertTrue(lines[0].startswith('100 → e:100 button "Element 0'))
        self.assertIn("raise max_marks", lines[-1])

    def test_selectors_fuzzy_and_spatial(self) -> None:
        fuzzy = self.client.selector_validate(f'{WINDOW} >> button[name~="Elemnt 3"]')
        self.assertEqual([m.name for m in fuzzy.matches], ["Element 3"])
        anchored = self.client.selector_validate(f'{WINDOW} >> button:below(button[name="Element 1"])')
        self.assertEqual([m.name for m in anchored.matches], ["Element 2", "Element 3", "Element 4"])  # by distance
        anchors = anchored.segments[1].anchors
        assert anchors is not None
        self.assertEqual((anchors[0].text, anchors[0].candidates), ('button[name="Element 1"]', 1))
        self.assertIsNone(anchored.segments[0].anchors)

    def test_generated_model_round_trips_through_build(self) -> None:
        generated = self.client.selector_generate("e:103")
        self.assertTrue(generated.unique)
        built = self.client.selector_build(generated.model)
        self.assertEqual(built.text, generated.text)
        relinked = self.client.selector_model("e:103", text=generated.text)
        self.assertEqual(relinked.model.segments[-1].element_id, "e:103")

    # ------------------------------------------------------------------ overlapped I/O, cancellation, close

    def test_calls_run_in_parallel_while_one_hangs(self) -> None:
        hung_error: list[BaseException] = []

        def hang() -> None:
            try:
                self.client.tree_ancestors(HUNG, timeout=5)
            except BaseException as error:
                hung_error.append(error)

        hanger = threading.Thread(target=hang)
        hanger.start()
        time.sleep(0.1)
        results: list[str] = []
        errors: list[BaseException] = []

        def work(index: int) -> None:
            try:
                for _ in range(10):
                    results.append(self.client.tree_ancestors(f"e:{100 + index}").nodes[-1].element_id)
            except BaseException as error:
                errors.append(error)

        began = time.monotonic()
        workers = [threading.Thread(target=work, args=(i,)) for i in range(4)]
        for worker in workers:
            worker.start()
        for worker in workers:
            worker.join(10)
        self.assertEqual(errors, [])
        self.assertEqual(sorted(set(results)), ["e:100", "e:101", "e:102", "e:103"])
        self.assertEqual(len(results), 40)
        self.assertLess(time.monotonic() - began, 3.0, "requests must not wait behind the hung one")
        self.assertTrue(hanger.is_alive(), "the hung call is still waiting")
        self.client.close()
        hanger.join(2)
        self.assertFalse(hanger.is_alive())
        self.assertIsInstance(hung_error[0], uix.ConnectionLostError)

    def test_client_side_timeout_returns_at_once_and_cancels_on_the_daemon(self) -> None:
        began = time.monotonic()
        with self.assertRaises(uix.UixTimeoutError) as timeout:
            self.client.tree_ancestors(HUNG, timeout=0.3)
        elapsed = time.monotonic() - began
        self.assertTrue(timeout.exception.client_side)
        self.assertNotIsInstance(timeout.exception, uix.WaitTimeoutError)
        self.assertGreaterEqual(elapsed, 0.3)
        self.assertLess(elapsed, 0.4, "AK-P1: back within 100 ms")
        self.assertEqual(self.client.tree_roots().nodes[0].element_id, "e:1")

    def test_cancel_event_returns_within_100_ms(self) -> None:
        cancel = threading.Event()
        set_at: list[float] = []

        def fire() -> None:
            set_at.append(time.monotonic())
            cancel.set()

        threading.Timer(0.2, fire).start()
        with self.assertRaises(uix.RequestCancelledError):
            self.client.tree_ancestors(HUNG, cancel=cancel)
        self.assertLess(time.monotonic() - set_at[0], 0.1, "AK-P1: back within 100 ms")
        self.assertEqual(self.client.tree_roots().nodes[0].element_id, "e:1")

    def test_close_ends_pending_calls_and_threads_at_once(self) -> None:
        threads_before = set(threading.enumerate())
        client = uix.connect(pipe=PIPE)
        failures: list[BaseException] = []
        callers = [
            threading.Thread(target=lambda: self._expect_lost(client, failures), name=f"caller-{i}") for i in range(3)
        ]
        for caller in callers:
            caller.start()
        time.sleep(0.2)
        began = time.monotonic()
        client.close()
        closed_in = time.monotonic() - began
        for caller in callers:
            caller.join(2)
        self.assertLess(closed_in, 0.5)
        self.assertEqual(len(failures), 3)
        self.assertTrue(all(isinstance(f, uix.ConnectionLostError) for f in failures))
        leftover = [t for t in set(threading.enumerate()) - threads_before if t.name.startswith("uix-pipe")]
        self.assertEqual(leftover, [], "the I/O threads of the closed client stopped")
        with self.assertRaises(uix.ConnectionLostError):
            client.tree_roots()
        client.close()  # idempotent

    @staticmethod
    def _expect_lost(client: uix.Client, failures: list[BaseException]) -> None:
        try:
            client.tree_ancestors(HUNG)
        except BaseException as error:
            failures.append(error)

    # ------------------------------------------------------------------ notifications

    def test_notifications_reach_queue_and_callbacks(self) -> None:
        inbox = self.client.notifications()
        seen: list[uix.Notification] = []
        unsubscribe = self.client.on_notification(seen.append)
        self.client.picker_start()
        self.client.picker_cancel()
        note = inbox.get(timeout=5)
        self.assertEqual(note.method, "picker.cancelled")
        self.assertIsInstance(note.params, uix.PickerCancelledNotification)
        self.assertIs(note.params.reason, uix.PickerCancelReason.REQUEST)
        self.assertEqual(note.raw, {"reason": "request"})
        self.assertEqual(seen, [note])
        unsubscribe()
        self.client.picker_start()
        self.client.picker_cancel()
        inbox.get(timeout=5)
        self.assertEqual(len(seen), 1)

    def test_tree_watch_reports_changes_as_tree_changed(self) -> None:
        inbox = self.client.notifications()
        result = self.client.tree_watch(add=["e:2", "e:404"])
        self.assertEqual(result.watched, 1)
        stale = uix.WatchRejection(element_id="e:404", reason=uix.WatchRejectionReason.STALE)
        self.assertEqual(result.rejected, (stale,))
        set_children(self.client, 7)  # the fake tree has no events: the daemon's 1-Hz poll finds the change
        note = inbox.get(timeout=5)
        self.assertEqual(note.method, "tree.changed")
        self.assertIsInstance(note.params, uix.TreeChangedNotification)
        change = note.params.changes[0]
        self.assertEqual((change.element_id, change.kind), ("e:2", uix.TreeChangeKind.CHILDREN))
        self.client.tree_unwatch()
        self.assertEqual(self.client.tree_watch().watched, 0)

    def test_callbacks_may_close_but_not_call_the_client(self) -> None:
        threads_before = set(threading.enumerate())
        client = uix.connect(pipe=PIPE)
        call_errors: list[BaseException] = []
        done = threading.Event()

        def callback(note: uix.Notification) -> None:
            try:
                client.tree_roots()  # would deadlock: only the reader thread could deliver the answer
            except BaseException as error:
                call_errors.append(error)
            client.close()
            done.set()

        client.on_notification(callback)
        client.picker_start()
        # picker.cancelled arrives before the answer to picker.cancel, so the callback may close the client first.
        with contextlib.suppress(uix.ConnectionLostError):
            client.picker_cancel()
        self.assertTrue(done.wait(5))
        self.assertIsInstance(call_errors[0], RuntimeError)
        self.assertIn("notification callback", str(call_errors[0]))
        self.assertTrue(client.closed)
        deadline = time.monotonic() + 3
        while time.monotonic() < deadline:
            leftover = [t for t in set(threading.enumerate()) - threads_before if t.name.startswith("uix-pipe")]
            if not leftover:
                break
            time.sleep(0.05)
        self.assertEqual(leftover, [], "close() in a callback ends both I/O threads and releases the handles")
        self.assertTrue(client._transport._released)  # the handles were closed

    def test_removed_notification_queues_get_nothing(self) -> None:
        inbox = self.client.notifications()
        other = self.client.notifications()
        self.client.remove_notifications(inbox)
        self.client.picker_start()
        self.client.picker_cancel()
        self.assertEqual(other.get(timeout=5).method, "picker.cancelled")
        self.assertTrue(inbox.empty())
        self.client.remove_notifications(inbox)  # idempotent

    def test_large_answers_span_many_reads(self) -> None:
        set_children(self.client, 3000)
        children = self.client.tree_children("e:2", limit=3000)
        self.assertEqual(children.total, 3000)
        self.assertEqual(len(children.nodes), 3000)
        self.assertEqual(children.nodes[-1].name, "Element 2999")
        self.assertEqual(children.nodes[2999].rect, uix.Rect(x=0, y=299900, width=80, height=100))

    # ------------------------------------------------------------------ waiting

    def test_wait_for_returns_the_first_match_once_it_appears(self) -> None:
        selector = f'{WINDOW} >> button[name="Element 7"]'
        timer = threading.Timer(0.5, lambda: set_children(self.client, 8))
        timer.start()
        began = time.monotonic()
        node = self.client.wait_for(selector, timeout=5)
        timer.join()
        self.assertEqual(node.name, "Element 7")
        self.assertGreaterEqual(time.monotonic() - began, 0.45)
        self.assertEqual(self.client.wait_for(f"{WINDOW} >> button", count=8, timeout=1).name, "Element 0")

        threading.Timer(0.3, lambda: set_children(self.client, 5)).start()
        self.client.wait_for_gone(selector, timeout=5)
        self.assertEqual(self.client.selector_validate(selector).count, 0)

    def test_wait_for_timeout_names_the_last_result(self) -> None:
        selector = f'{WINDOW} >> button[name="Element 42"]'
        began = time.monotonic()
        with self.assertRaises(uix.WaitTimeoutError) as failure:
            self.client.wait_for(selector, timeout=0.5, interval=0.05)
        elapsed = time.monotonic() - began
        error = failure.exception
        self.assertGreaterEqual(elapsed, 0.5)
        self.assertLess(elapsed, 1.5)
        self.assertIsInstance(error, uix.UixTimeoutError)
        self.assertTrue(error.client_side)
        assert error.last_result is not None
        self.assertEqual(error.last_result.count, 0)
        self.assertEqual([s.candidates for s in error.last_result.segments], [1, 0])
        message = str(error)
        self.assertIn("at least one match", message)
        self.assertIn('segment 1: button[name="Element 42"] → 0', message)
        self.assertIn("segment 0: window", message)

        with self.assertRaises(uix.WaitTimeoutError) as unique:
            self.client.wait_for(f"{WINDOW} >> button", unique=True, timeout=0.3)
        self.assertIn("exactly one match", str(unique.exception))
        with self.assertRaises(uix.WaitTimeoutError) as gone:
            self.client.wait_for_gone(f"{WINDOW} >> button", timeout=0.3)
        self.assertIn("no match", str(gone.exception))
        self.assertIn("5 matches", str(gone.exception))

    def test_wait_for_raises_selector_errors_at_once(self) -> None:
        began = time.monotonic()
        with self.assertRaises(uix.SelectorSyntaxError):
            self.client.wait_for(f"{WINDOW} >> button[", timeout=5)
        with self.assertRaises(uix.SelectorSyntaxError) as semantic:
            self.client.wait_for(f'{WINDOW} >> button[name=~"("]', timeout=5)  # invalid regex: a semantic error
        self.assertLess(time.monotonic() - began, 1.0)
        self.assertIsNotNone(semantic.exception.start)

    def test_wait_for_can_be_cancelled(self) -> None:
        cancel = threading.Event()
        threading.Timer(0.2, cancel.set).start()
        began = time.monotonic()
        with self.assertRaises(uix.RequestCancelledError):
            self.client.wait_for(f'{WINDOW} >> button[name="Element 42"]', timeout=10, cancel=cancel)
        self.assertLess(time.monotonic() - began, 0.6)

    # ------------------------------------------------------------------ recorder (S27)

    def test_recorder_session_and_code_export(self) -> None:
        states: list[str] = []
        self.client.on_notification(
            lambda n: states.append(str(n.params.state)) if n.method == "recorder.state" else None
        )
        self.assertIn("recorder", self.client.capabilities)
        self.client.recorder_start()
        with uix.connect(pipe=PIPE, timeout=5) as other:
            with self.assertRaises(uix.PickerBusyError):
                other.recorder_start()
            with self.assertRaises(uix.InvalidParamsError):
                other.recorder_stop()
        self.client.recorder_pause()
        self.client.recorder_resume()
        self.assertEqual(self.client.recorder_stop().steps, ())
        deadline = time.monotonic() + 2
        while len(states) < 4 and time.monotonic() < deadline:
            time.sleep(0.01)
        self.assertEqual(
            [s.rsplit(".", 1)[-1].lower() for s in states], ["recording", "paused", "recording", "stopped"]
        )

        steps = [
            uix.RecordedStep(
                id=1, kind=uix.RecordedStepKind.CLICK, warnings=(), selector=WINDOW + ' >> button[name="O\'K"]'
            ),
            uix.RecordedStep(id=2, kind="type", warnings=(), selector=f"{WINDOW} >> edit", redacted=True),
        ]
        exported = self.client.code_export(steps, uix.CodeLanguage.PYTHON, timeout_ms=1500)
        compile(exported.code, "<export>", "exec")  # valid Python
        self.assertIn("client.click(", exported.code)
        self.assertIn("UIX_SECRET_1", exported.code)
        self.assertIn("timeout=1.5", exported.code)
        for language in ("csharp", "cli"):
            self.assertIn("UIX_SECRET_1", self.client.code_export(steps, language).code)


if __name__ == "__main__":
    unittest.main()
