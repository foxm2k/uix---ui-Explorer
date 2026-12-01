"""AK-P1 end to end: the real daemon (auto-started from ``UIX_EXE``) and the WPF TestApp (``UIX_TEST_DESKTOP=1``, set by
``PythonClientDesktopTests`` in ``tests/Uix.Cli.Tests``, which stops any daemon first and starts the TestApp)."""

from __future__ import annotations

import os
import time
import unittest

import uix

DESKTOP = os.environ.get("UIX_TEST_DESKTOP") == "1"
APP = 'window[process="Uix.TestApp.Wpf.exe"]'
FORM = f'{APP} >> group[aid="AnchorForm"]'


@unittest.skipUnless(DESKTOP, "needs UIX_TEST_DESKTOP=1 (PythonClientDesktopTests: real daemon and WPF TestApp)")
class DesktopTests(unittest.TestCase):
    def test_script_against_the_testapp(self) -> None:
        began = time.monotonic()
        with uix.connect(timeout=15) as client:  # autostart: the test host stopped every daemon before
            self.assertTrue(client.daemon_started, "the daemon should have been started by this client")
            self.assertLess(time.monotonic() - began, 15)
            self.assertTrue({"screenshot", "fuzzy", "spatial"} <= client.capabilities)

            # validate + wait_for
            window = client.wait_for(APP, unique=True, timeout=10)
            self.assertEqual(window.name, "Uix TestApp (WPF)")
            button = client.wait_for(f'{APP} >> button[aid="ClickTargetButton"]', timeout=5)
            self.assertEqual(button.name, "Click me")
            result = client.selector_validate(f'{APP} >> button[aid="ClickTargetButton"]')
            self.assertEqual(result.count, 1)
            self.assertEqual([s.candidates for s in result.segments], [1, 1])

            # fuzzy (S11): a typo still finds the button
            fuzzy = client.selector_validate(f'{APP} >> button[name~="Clik me"]')
            self.assertEqual([m.element_id for m in fuzzy.matches], [button.element_id])

            # spatial anchors (S12a): the unnamed edit right of its label, anchor counts per segment
            first_name = client.wait_for(f'{FORM} >> edit:right-of(text[name="Vorname:"]):nth(1)', unique=True)
            self.assertIsNone(first_name.name or None)
            anchored = client.selector_validate(f'{FORM} >> edit:right-of(text[name="Vorname:"])')
            anchors = anchored.segments[-1].anchors
            assert anchors is not None
            self.assertEqual(anchors[0].candidates, 1)
            self.assertEqual(anchored.matches[0].element_id, first_name.element_id)
            generated = client.selector_generate(first_name.element_id)
            self.assertTrue(generated.unique)
            self.assertIn(":right-of(", generated.text)

            # screenshot (S10)
            shot = client.element_screenshot(element_id=button.element_id, padding=4)
            png = shot.png_bytes()
            self.assertEqual(png[:8], b"\x89PNG\r\n\x1a\n")
            size = (int.from_bytes(png[16:20], "big"), int.from_bytes(png[20:24], "big"))  # IHDR
            self.assertEqual(size, (shot.width, shot.height))
            assert button.rect is not None
            self.assertEqual(shot.rect.width, button.rect.width + 8)
            self.assertEqual(shot.scale, 1.0)

            # typed exceptions
            with self.assertRaises(uix.SelectorSyntaxError) as syntax:
                client.selector_validate(f"{APP} >> button[name=")
            self.assertEqual(syntax.exception.start, len(f"{APP} >> button[name="))
            with self.assertRaises(uix.ElementStaleError):
                client.element_properties("e:999999")
            with self.assertRaises(uix.WaitTimeoutError):
                client.wait_for(f'{APP} >> button[name="Gibt es nicht"]', timeout=0.5)

        # A second client finds the running daemon without starting another one.
        with uix.connect(timeout=5) as second:
            self.assertFalse(second.daemon_started)
            self.assertEqual(second.hello.protocol_version, uix.PROTOCOL_VERSION)


if __name__ == "__main__":
    unittest.main()
