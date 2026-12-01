"""Where the daemon listens (SPEC §6.1, SPEC-PHASE2 §9.2).

``UIX_PIPE``, then ``%LOCALAPPDATA%\\Uix\\daemon.json``, then the pipe of this Windows session (``uix.v1.<sessionId>``,
where an auto-started daemon always listens).
"""

from __future__ import annotations

import json
import os
from dataclasses import dataclass
from pathlib import Path
from typing import Any

from ._generated.methods import PROTOCOL_VERSION
from ._pipe import PIPE_PREFIX, current_session_id

#: Environment variable with a pipe name (without ``\\.\pipe\``) that overrides the discovery file.
PIPE_ENV = "UIX_PIPE"


@dataclass(frozen=True, slots=True)
class PipeChoice:
    """``name`` without the ``\\\\.\\pipe\\`` prefix; ``explicit`` = given by the caller or ``UIX_PIPE``.

    An explicit pipe is never auto-started: a started daemon would listen on the session pipe, not on that one.
    """

    name: str
    explicit: bool
    source: str


def discovery_file() -> Path:
    """``%LOCALAPPDATA%\\Uix\\daemon.json`` (written by a running daemon)."""
    base = os.environ.get("LOCALAPPDATA") or str(Path.home() / "AppData" / "Local")
    return Path(base) / "Uix" / "daemon.json"


def read_discovery(path: Path | None = None) -> dict[str, Any] | None:
    """The discovery file as a dict, or ``None`` if it is missing or unreadable (e.g. half written)."""
    try:
        with open(path or discovery_file(), encoding="utf-8-sig") as file:
            data = json.load(file)
    except (OSError, ValueError):
        return None
    return data if isinstance(data, dict) else None


def session_pipe_name() -> str:
    """The default pipe of this Windows session."""
    return f"uix.v{PROTOCOL_VERSION}.{current_session_id()}"


def strip_prefix(name: str) -> str:
    return name[len(PIPE_PREFIX) :] if name.lower().startswith(PIPE_PREFIX.lower()) else name


def resolve_pipe(explicit: str | None = None) -> PipeChoice:
    """The pipe to connect to: argument → ``UIX_PIPE`` → discovery file → session default."""
    if explicit:
        return PipeChoice(strip_prefix(explicit), True, "argument")
    from_env = os.environ.get(PIPE_ENV)
    if from_env:
        return PipeChoice(strip_prefix(from_env), True, PIPE_ENV)
    session = session_pipe_name()
    info = read_discovery()
    pipe = strip_prefix(info["pipe"]) if info and isinstance(info.get("pipe"), str) else None
    # The file is per user, pipes are per session and protocol version: a daemon of another session (RDP and console)
    # or of another protocol version must not be used – fall back to this session's pipe instead.
    same_version = info is not None and info.get("protocolVersion") == PROTOCOL_VERSION
    if pipe and same_version and pipe.lower() == session.lower():
        return PipeChoice(pipe, False, str(discovery_file()))
    return PipeChoice(session, False, "session default")
