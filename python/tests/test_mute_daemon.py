"""AK-P1: a cancelled call returns within 100 ms even if the daemon never answers.

``UIX_TEST_MUTE_PIPE``: a pipe server of ``tests/Uix.Python.Tests`` that answers ``system.hello`` only and records every
method, including ``$/cancelRequest``.
"""

from __future__ import annotations

import os
import threading
import time
import unittest

import uix

PIPE = os.environ.get("UIX_TEST_MUTE_PIPE")
#: Like the mute daemon, but without any answer, not even to system.hello.
SILENT_PIPE = os.environ.get("UIX_TEST_SILENT_PIPE")


@unittest.skipUnless(PIPE, "needs UIX_TEST_MUTE_PIPE (MuteDaemon of tests/Uix.Python.Tests)")
class MuteDaemonTests(unittest.TestCase):
    def test_timeout_and_cancel_do_not_wait_for_the_daemon(self) -> None:
        with uix.connect(pipe=PIPE, timeout=5) as client:
            self.assertEqual(client.hello.server_version, "mute")

            began = time.monotonic()
            with self.assertRaises(uix.UixTimeoutError) as timeout:
                client.tree_roots(timeout=0.25)
            self.assertTrue(timeout.exception.client_side)
            self.assertLess(time.monotonic() - began, 0.25 + 0.1)

            cancel = threading.Event()
            set_at: list[float] = []

            def fire() -> None:
                set_at.append(time.monotonic())
                cancel.set()

            threading.Timer(0.2, fire).start()
            with self.assertRaises(uix.RequestCancelledError):
                client.selector_validate("window", cancel=cancel)
            self.assertLess(time.monotonic() - set_at[0], 0.1)

            # A parallel caller is not blocked by the unanswered ones, and close() ends a call without timeout.
            failures: list[BaseException] = []

            def forever() -> None:
                try:
                    client.tree_roots()
                except BaseException as error:
                    failures.append(error)

            caller = threading.Thread(target=forever)
            caller.start()
            time.sleep(0.1)
            began = time.monotonic()
            client.close()
            caller.join(2)
            self.assertLess(time.monotonic() - began, 0.5)
            self.assertIsInstance(failures[0], uix.ConnectionLostError)

    @unittest.skipUnless(SILENT_PIPE, "needs UIX_TEST_SILENT_PIPE")
    def test_connect_never_hangs_on_a_daemon_that_does_not_say_hello(self) -> None:
        threads_before = set(threading.enumerate())
        began = time.monotonic()
        with self.assertRaises(uix.UixTimeoutError) as failure:
            uix.connect(pipe=SILENT_PIPE, timeout=0.5)
        elapsed = time.monotonic() - began
        self.assertIn("system.hello", str(failure.exception))
        # The budget, but at least the 2 s that system.hello always gets.
        self.assertGreaterEqual(elapsed, 1.9)
        self.assertLess(elapsed, 2.6)
        leftover = [t for t in set(threading.enumerate()) - threads_before if t.name.startswith("uix-pipe")]
        self.assertEqual(leftover, [], "the failed connect closed its connection")


if __name__ == "__main__":
    unittest.main()
