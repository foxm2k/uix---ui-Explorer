"""Finding and starting ``uix.exe`` when no daemon runs (SPEC-PHASE2 §9.2).

Search order: the ``uix_exe`` argument, ``UIX_EXE``, ``uix`` on ``PATH``, then
``artifacts/bin/Uix.Cli/debug/uix.exe`` (or ``release``) in a Uix repository – the ``repo`` argument, else the checkout
this package lives in or one above the current directory (a directory with ``Uix.slnx``).
"""

from __future__ import annotations

import os
import subprocess
import warnings
from collections.abc import Iterator
from pathlib import Path

from .errors import DaemonNotFoundError

#: Environment variable with the full path of ``uix.exe``.
EXE_ENV = "UIX_EXE"

_REPO_MARKER = "Uix.slnx"
_BUILD_OUTPUTS = (
    ("artifacts", "bin", "Uix.Cli", "debug", "uix.exe"),
    ("artifacts", "bin", "Uix.Cli", "release", "uix.exe"),
)

# The daemon must not keep anything of this process: no console, no inherited handles, own process group.
DETACHED_PROCESS = 0x00000008
CREATE_NEW_PROCESS_GROUP = 0x00000200
CREATE_NO_WINDOW = 0x08000000


def _repo_roots(repo: str | os.PathLike[str] | None) -> Iterator[Path]:
    if repo is not None:
        yield Path(repo)
        return
    seen: set[Path] = set()
    for start in (Path(__file__).resolve().parent, Path.cwd()):
        for directory in (start, *start.parents):
            if directory in seen:
                break
            seen.add(directory)
            if (directory / _REPO_MARKER).is_file():
                yield directory
                break


def _on_path() -> Path | None:
    """``uix.exe`` in a ``PATH`` directory. Unlike ``shutil.which`` on Windows, this never looks into the current
    directory first and never picks a ``uix.cmd``/``uix.bat``."""
    for directory in os.environ.get("PATH", "").split(os.pathsep):
        directory = directory.strip().strip('"')
        if directory:
            candidate = Path(directory) / "uix.exe"
            if candidate.is_file():
                return candidate
    return None


def find_uix_exe(uix_exe: str | os.PathLike[str] | None = None, repo: str | os.PathLike[str] | None = None) -> Path:
    """The ``uix.exe`` to start; raises ``DaemonNotFoundError`` naming the places it looked at."""
    if uix_exe is not None:
        path = Path(uix_exe)
        if not path.is_file():
            raise DaemonNotFoundError(f"uix_exe does not exist: {path}")
        return path
    from_env = os.environ.get(EXE_ENV)
    if from_env:
        path = Path(from_env)
        if not path.is_file():
            raise DaemonNotFoundError(f"{EXE_ENV} points to {path}, which does not exist.")
        return path
    on_path = _on_path()
    if on_path is not None:
        return on_path
    searched = []
    for root in _repo_roots(repo):
        for parts in _BUILD_OUTPUTS:
            candidate = root.joinpath(*parts)
            searched.append(str(candidate))
            if candidate.is_file():
                return candidate
    where = "; ".join(searched) if searched else "no Uix repository (Uix.slnx) found"
    raise DaemonNotFoundError(
        f"No Uix daemon is running and uix.exe was not found ({EXE_ENV}, PATH, repository build: {where}). "
        f"Set {EXE_ENV}, put uix.exe on PATH, pass repo=… or start `uix daemon` yourself."
    )


def start_daemon(exe: Path) -> None:
    """Starts ``uix daemon --background`` detached; returns at once (the caller waits for the pipe)."""
    try:
        process = subprocess.Popen(
            [str(exe), "daemon", "--background"],
            cwd=str(exe.parent),
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            close_fds=True,
            creationflags=DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP | CREATE_NO_WINDOW,
        )
    except OSError as error:
        raise DaemonNotFoundError(f"Could not start {exe}: {error}") from error
    # The daemon outlives this client on purpose; drop the handle without a "still running" ResourceWarning.
    with warnings.catch_warnings():
        warnings.simplefilter("ignore", ResourceWarning)
        del process
