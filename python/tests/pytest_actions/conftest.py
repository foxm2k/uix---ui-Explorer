"""AK-P3 (SPEC-PHASE4 §12): the ``uix_actions`` fixture against real TestApps. Run by ``tests/Uix.Python.Tests``
(``PythonActionDesktopTests``) with ``--uix-allow-process`` for the WPF and the MSAA TestApp and ``UIX_TEST_WPF_LOG`` /
``UIX_TEST_MSAA_LOG`` (their action logs)."""

import os
import sys

if os.environ.get("UIX_TEST_INSTALLED") != "1":
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"))

pytest_plugins = ["uix.pytest"]
