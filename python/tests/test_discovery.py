"""Pipe discovery, finding/starting uix.exe and connect failures – no daemon needed."""

from __future__ import annotations

import json
import os
import subprocess
import tempfile
import time
import unittest
import uuid
from pathlib import Path
from unittest import mock

import uix
from uix import _autostart, _discovery


class DiscoveryTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        environment = {k: v for k, v in os.environ.items() if k not in ("UIX_PIPE", "UIX_EXE")}
        environment["LOCALAPPDATA"] = self.temp.name
        patcher = mock.patch.dict(os.environ, environment, clear=True)
        patcher.start()
        self.addCleanup(patcher.stop)

    def write_discovery(self, content: str) -> None:
        folder = Path(self.temp.name, "Uix")
        folder.mkdir(exist_ok=True)
        (folder / "daemon.json").write_text(content, encoding="utf-8")

    def test_argument_beats_environment_beats_discovery_file_beats_session_default(self) -> None:
        session = _discovery.session_pipe_name()
        self.assertRegex(session, r"^uix\.v1\.\d+$")
        self.assertEqual(_discovery.resolve_pipe().name, session)
        self.assertFalse(_discovery.resolve_pipe().explicit)

        self.write_discovery(json.dumps({"pipe": session.upper(), "pid": 1, "protocolVersion": 1}))
        choice = _discovery.resolve_pipe()
        self.assertEqual((choice.name, choice.explicit), (session.upper(), False))
        self.assertTrue(choice.source.endswith("daemon.json"))

        os.environ["UIX_PIPE"] = "uix.from-env"
        choice = _discovery.resolve_pipe()
        self.assertEqual((choice.name, choice.explicit, choice.source), ("uix.from-env", True, "UIX_PIPE"))

        choice = _discovery.resolve_pipe("\\\\.\\pipe\\uix.argument")
        self.assertEqual((choice.name, choice.explicit), ("uix.argument", True))

    def test_broken_discovery_file_falls_back_to_the_session_pipe(self) -> None:
        self.write_discovery("{ half written")
        self.assertEqual(_discovery.resolve_pipe().name, _discovery.session_pipe_name())
        session = _discovery.session_pipe_name()
        self.write_discovery("﻿" + json.dumps({"pipe": session, "protocolVersion": 1}))  # UTF-8, maybe with BOM
        self.assertTrue(_discovery.resolve_pipe().source.endswith("daemon.json"))

    def test_a_daemon_of_another_session_or_protocol_version_is_ignored(self) -> None:
        session = _discovery.session_pipe_name()
        other_session = f"uix.v1.{int(session.rsplit('.', 1)[1]) + 1}"
        for content in (
            {"pipe": other_session, "protocolVersion": 1},  # same user over RDP and on the console
            {"pipe": session.replace("uix.v1.", "uix.v2."), "protocolVersion": 2},  # a newer daemon
            {"pipe": session},  # no version: not trusted
        ):
            with self.subTest(content=content):
                self.write_discovery(json.dumps(content))
                choice = _discovery.resolve_pipe()
                self.assertEqual((choice.name, choice.source), (session, "session default"))


class FindExeTests(unittest.TestCase):
    def setUp(self) -> None:
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        environment = {k: v for k, v in os.environ.items() if k not in ("UIX_EXE",)}
        environment["PATH"] = str(self.root / "empty-path")
        patcher = mock.patch.dict(os.environ, environment, clear=True)
        patcher.start()
        self.addCleanup(patcher.stop)

    def touch(self, *parts: str) -> Path:
        path = self.root.joinpath(*parts)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(b"")
        return path

    def test_path_search_takes_only_uix_exe_and_never_the_current_directory(self) -> None:
        scripts = self.touch("scripts", "uix.cmd")
        cwd_exe = self.touch("cwd", "uix.exe")
        os.environ["PATH"] = str(scripts.parent)
        previous = os.getcwd()
        os.chdir(cwd_exe.parent)
        try:
            with self.assertRaises(uix.DaemonNotFoundError):
                _autostart.find_uix_exe(repo=self.root / "nothing")
        finally:
            os.chdir(previous)

    def test_search_order_is_argument_env_path_repository(self) -> None:
        repo_exe = self.touch("repo", "artifacts", "bin", "Uix.Cli", "debug", "uix.exe")
        self.touch("repo", "Uix.slnx")
        self.assertEqual(_autostart.find_uix_exe(repo=self.root / "repo"), repo_exe)

        path_exe = self.touch("on-path", "uix.exe")
        os.environ["PATH"] = str(path_exe.parent)
        self.assertEqual(_autostart.find_uix_exe(repo=self.root / "repo").resolve(), path_exe.resolve())

        env_exe = self.touch("from-env", "uix.exe")
        os.environ["UIX_EXE"] = str(env_exe)
        self.assertEqual(_autostart.find_uix_exe(repo=self.root / "repo"), env_exe)

        arg_exe = self.touch("argument", "uix.exe")
        self.assertEqual(_autostart.find_uix_exe(arg_exe, repo=self.root / "repo"), arg_exe)

    def test_release_build_and_missing_files(self) -> None:
        release = self.touch("repo", "artifacts", "bin", "Uix.Cli", "release", "uix.exe")
        self.assertEqual(_autostart.find_uix_exe(repo=self.root / "repo"), release)
        with self.assertRaisesRegex(uix.DaemonNotFoundError, "uix.exe was not found"):
            _autostart.find_uix_exe(repo=self.root / "nothing")
        os.environ["UIX_EXE"] = str(self.root / "missing.exe")
        with self.assertRaisesRegex(uix.DaemonNotFoundError, "UIX_EXE points to"):
            _autostart.find_uix_exe(repo=self.root / "repo")

    def test_daemon_is_started_detached_without_inherited_handles(self) -> None:
        exe = self.touch("bin", "uix.exe")
        with mock.patch.object(subprocess, "Popen") as popen:
            _autostart.start_daemon(exe)
        args, kwargs = popen.call_args
        self.assertEqual(args[0], [str(exe), "daemon", "--background"])
        self.assertTrue(kwargs["close_fds"])
        for stream in ("stdin", "stdout", "stderr"):
            self.assertIs(kwargs[stream], subprocess.DEVNULL)
        flags = kwargs["creationflags"]
        self.assertTrue(flags & _autostart.DETACHED_PROCESS)
        self.assertTrue(flags & _autostart.CREATE_NEW_PROCESS_GROUP)
        self.assertTrue(flags & _autostart.CREATE_NO_WINDOW)
        self.assertEqual(kwargs["cwd"], str(exe.parent))

    def test_a_failing_start_is_reported(self) -> None:
        exe = self.touch("bin", "uix.exe")  # empty file: not a valid program
        with self.assertRaisesRegex(uix.DaemonNotFoundError, "Could not start"):
            _autostart.start_daemon(exe)


class ConnectFailureTests(unittest.TestCase):
    def test_an_explicit_pipe_without_daemon_fails_fast_and_never_autostarts(self) -> None:
        pipe = f"uix.test.none.{uuid.uuid4().hex}"
        with mock.patch.object(_autostart, "start_daemon") as start:
            began = time.monotonic()
            with self.assertRaisesRegex(uix.DaemonNotFoundError, pipe):
                uix.connect(pipe=pipe, timeout=5)
            self.assertLess(time.monotonic() - began, 1.0)
        start.assert_not_called()

    def test_autostart_without_uix_exe_names_the_search(self) -> None:
        environment = {k: v for k, v in os.environ.items() if k not in ("UIX_PIPE",)}
        environment["UIX_EXE"] = str(Path(tempfile.gettempdir(), f"missing-{uuid.uuid4().hex}.exe"))
        with (
            mock.patch.dict(os.environ, environment, clear=True),
            mock.patch.object(
                _discovery,
                "resolve_pipe",
                return_value=_discovery.PipeChoice(f"uix.test.none.{uuid.uuid4().hex}", False, "test"),
            ),
            self.assertRaisesRegex(uix.DaemonNotFoundError, "UIX_EXE points to"),
        ):
            uix.connect(timeout=2)

    def test_pipe_errors_after_the_autostart_become_daemon_not_found(self) -> None:
        from uix import _client

        choice = _discovery.PipeChoice(f"uix.test.none.{uuid.uuid4().hex}", False, "test")
        with (
            mock.patch.object(_discovery, "resolve_pipe", return_value=choice),
            mock.patch.object(_autostart, "find_uix_exe", return_value=Path("uix.exe")),
            mock.patch.object(_autostart, "start_daemon"),
            mock.patch.object(_client, "open_pipe", side_effect=[FileNotFoundError(), PermissionError(13, "denied")]),
            self.assertRaisesRegex(uix.DaemonNotFoundError, "its pipe cannot be opened"),
        ):
            uix.connect(timeout=2)

    def test_other_pipe_errors_become_daemon_not_found(self) -> None:
        from uix import _client

        with (
            mock.patch.object(_client, "open_pipe", side_effect=PermissionError(13, "Access is denied")),
            self.assertRaisesRegex(uix.DaemonNotFoundError, "Could not open the pipe 'uix.test.denied'.*denied"),
        ):
            uix.connect(pipe="uix.test.denied", timeout=1)

    def test_started_daemon_that_never_listens_ends_at_the_budget(self) -> None:
        choice = _discovery.PipeChoice(f"uix.test.none.{uuid.uuid4().hex}", False, "test")
        with (
            mock.patch.object(_discovery, "resolve_pipe", return_value=choice),
            mock.patch.object(_autostart, "find_uix_exe", return_value=Path("uix.exe")),
            mock.patch.object(_autostart, "start_daemon") as start,
        ):
            began = time.monotonic()
            with self.assertRaisesRegex(uix.DaemonNotFoundError, "did not accept connections within 0.5 s"):
                uix.connect(timeout=0.5)
            elapsed = time.monotonic() - began
        start.assert_called_once()
        self.assertGreaterEqual(elapsed, 0.45)
        self.assertLess(elapsed, 2.0)


if __name__ == "__main__":
    unittest.main()
