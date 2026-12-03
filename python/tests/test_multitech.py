"""AK-X1 from Python (S18): cross-tech selectors over real drivers. The test host (``PythonMultiTechDesktopTests`` in
``tests/Uix.Python.Tests``) stops any daemon, starts the MSAA TestApp (and the Swing TestApp when a JDK exists), sets
``UIX_TEST_MULTITECH=1``, ``UIX_EXE`` (auto-start of this build) and ``UIX_TEST_JAVA_WINDOW`` (the Swing window's
selector)."""

from __future__ import annotations

import os
import unittest

import uix
from uix import FilterOp, ModelAttribute, ModelSegment, SelectorModel

MULTITECH = os.environ.get("UIX_TEST_MULTITECH") == "1"
JAVA_WINDOW = os.environ.get("UIX_TEST_JAVA_WINDOW") or None
MSAA_WINDOW = 'window[name="Uix MSAA TestApp"]'


@unittest.skipUnless(MULTITECH, "needs UIX_TEST_MULTITECH=1 (PythonMultiTechDesktopTests: real daemon and TestApps)")
class MultiTechTests(unittest.TestCase):
    def test_uia_into_msaa(self) -> None:
        with uix.connect(timeout=15) as client:
            self.assertIn("multitech", client.capabilities)
            status = {s.tech: s.state for s in client.hello.driver_status or ()}
            self.assertEqual(status.get("uia"), uix.DriverState.READY)
            self.assertEqual(status.get("msaa"), uix.DriverState.READY)

            # tech:: switch (uia -> msaa) with a child id; wait_for works across the boundary
            item = client.wait_for(f'{MSAA_WINDOW} >> msaa::list-item[childid="2"]', unique=True, timeout=10)
            self.assertEqual((item.tech, item.role, item.name), ("msaa", "list-item", "Rechnung 2024"))

            # attr.* (IA2 object attributes) and the presence filter [key]
            save = client.selector_validate(f'{MSAA_WINDOW} > msaa::push-button[attr.id="save"]')
            self.assertEqual([m.name for m in save.matches], ["Speichern"])
            self.assertGreaterEqual(client.selector_validate(f"{MSAA_WINDOW} >> msaa::*[attr.data-testid]").count, 1)
            # without a prefix it is UIA (invariant 12)
            self.assertEqual(client.selector_validate(f"{MSAA_WINDOW} >> push-button").count, 0)

            # generator: unique, switches tech once; the model carries the tech per segment
            generated = client.selector_generate(item.element_id)
            self.assertTrue(generated.unique)
            self.assertIn(" msaa::", generated.text)
            techs = [s.tech for s in generated.model.segments]
            self.assertEqual(techs[0], "uia")
            self.assertEqual(techs[-1], "msaa")
            again = client.selector_validate(generated.text)
            self.assertEqual([m.element_id for m in again.matches], [item.element_id])

            # selector.build with a presence filter on the msaa segment (FilterOp.EXISTS round-trips)
            last = generated.model.segments[-1]
            presence = ModelAttribute(
                key="attr.data-testid", op=FilterOp.EXISTS, value="", included=True, case_insensitive=False
            )
            built = client.selector_build(
                SelectorModel(
                    segments=(
                        *generated.model.segments[:-1],
                        ModelSegment(
                            element_id=last.element_id, included=True, tech="msaa", role="*", attributes=(presence,)
                        ),
                    )
                )
            )
            self.assertIn("msaa::*[attr.data-testid]", built.text)
            self.assertEqual([d for d in built.diagnostics if d.severity == uix.DiagnosticSeverity.ERROR], [])

            # the path crosses the boundary; the window lists msaa as alternate tech
            path = client.tree_ancestors(item.element_id).nodes
            self.assertEqual(path[-1].tech, "msaa")
            window = next(n for n in path if n.tech == "uia" and n.role == "window")
            self.assertIn("msaa", window.alternate_techs or ())

            # strict hit test with tech (the TestApp is topmost; checked over the UIA hit like the MCP test)
            assert item.rect is not None
            x, y = item.rect.x + item.rect.width // 2, item.rect.y + item.rect.height // 2
            at_uia = client.element_from_point(x, y).node
            self.assertEqual(at_uia.tech, "uia")
            if at_uia.pid == item.pid:
                self.assertEqual(client.element_from_point(x, y, tech="msaa").node.element_id, item.element_id)
            with self.assertRaises(uix.UnsupportedTechError):
                client.element_from_point(x, y, tech="nope")

    @unittest.skipUnless(JAVA_WINDOW, "needs UIX_TEST_JAVA_WINDOW (Swing TestApp; skipped without a JDK)")
    def test_uia_into_java(self) -> None:
        assert JAVA_WINDOW is not None
        with uix.connect(timeout=15) as client:
            button = client.wait_for(f'{JAVA_WINDOW} >> java::push-button[name="Tief"]', unique=True, timeout=15)
            self.assertEqual((button.tech, button.role), ("java", "push-button"))
            field = client.wait_for(f'{JAVA_WINDOW} >> java::text[vname="Ort:"]', unique=True, timeout=5)
            self.assertEqual(field.tech, "java")
            generated = client.selector_generate(button.element_id)
            self.assertTrue(generated.unique)
            self.assertIn(" java::", generated.text)
            # both foreign technologies in one session: the MSAA content is still reachable
            self.assertEqual(client.selector_validate(f'{MSAA_WINDOW} >> msaa::list-item[childid="2"]').count, 1)


if __name__ == "__main__":
    unittest.main()
