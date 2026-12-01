"""Tests of the opt-in pytest plugin. Run by tests/Uix.Python.Tests with ``--uix-pipe <TestDaemon pipe>``."""

import os
import sys

if os.environ.get("UIX_TEST_INSTALLED") != "1":
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "src"))

pytest_plugins = ["uix.pytest", "pytester"]
