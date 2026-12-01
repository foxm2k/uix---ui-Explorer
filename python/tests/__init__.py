"""Tests of the uix client (SPEC-PHASE2 §9.5).

Run from ``python/``: ``python -m unittest discover -s tests -t .`` – tests that need a daemon skip themselves
unless the .NET test host provides one (``UIX_TEST_PIPE``: TestDaemon with fake platform, ``UIX_TEST_MUTE_PIPE``: a
daemon that only answers ``system.hello``, ``UIX_TEST_DESKTOP=1``: the real daemon and the WPF TestApp).
``tests/Uix.Python.Tests`` and ``tests/Uix.Cli.Tests`` (``PythonClientDesktopTests``) start them.

Without ``UIX_TEST_INSTALLED=1`` the package is imported from ``src/`` of this checkout.
"""

import os
import sys

if os.environ.get("UIX_TEST_INSTALLED") != "1":
    _src = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "src")
    if _src not in sys.path:
        sys.path.insert(0, _src)
