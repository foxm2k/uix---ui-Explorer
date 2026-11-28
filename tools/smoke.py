"""Uix protocol smoke test - Python standard library only (SPEC AK6).

Connects to the running Uix daemon over its named pipe (JSON-RPC 2.0 as NDJSON),
calls system.hello and selector.validate and prints both results.

    python tools/smoke.py ["<selector>"]

The pipe name comes from %LOCALAPPDATA%\\Uix\\daemon.json (written by the daemon).
Start the daemon first, e.g. with `uix status` / `uix tree --depth 0` or `uix daemon`.
Optional environment: UIX_PIPE (pipe name, overrides the discovery file), UIX_SMOKE_DEADLINE (seconds, default 30).
Exit codes: 0 = ok, 1 = error (no daemon, RPC error, no answer in time).
"""

import json
import os
import sys
import threading
import time

DEFAULT_SELECTOR = "window"
# The whole run; reads on a pipe cannot time out, so a watchdog ends a stuck run.
DEADLINE_SECONDS = float(os.environ.get("UIX_SMOKE_DEADLINE", "30"))


def pipe_path():
    name = os.environ.get("UIX_PIPE")
    if not name:
        discovery = os.path.join(os.environ["LOCALAPPDATA"], "Uix", "daemon.json")
        with open(discovery, encoding="utf-8-sig") as f:
            name = json.load(f)["pipe"]
    return "\\\\.\\pipe\\" + name


def connect(path, timeout=5.0):
    # A daemon pipe instance can be briefly busy while the server opens the next one: retry.
    deadline = time.monotonic() + timeout
    while True:
        try:
            return open(path, "r+b", buffering=0)
        except OSError:
            if time.monotonic() > deadline:
                raise
            time.sleep(0.05)


class Rpc:
    def __init__(self, pipe):
        self.pipe, self.buffer, self.next_id = pipe, b"", 1

    def call(self, method, params):
        request_id, self.next_id = self.next_id, self.next_id + 1
        line = json.dumps({"jsonrpc": "2.0", "id": request_id, "method": method, "params": params})
        self.pipe.write(line.encode("utf-8") + b"\n")
        while True:
            message = json.loads(self.read_line())
            if "error" in message and message.get("id") is None:  # e.g. parse error: no id to match
                raise RuntimeError(f"{method} failed: {message['error']}")
            if message.get("id") == request_id:  # skip notifications
                if "error" in message:
                    raise RuntimeError(f"{method} failed: {message['error']}")
                return message["result"]

    def read_line(self):
        while b"\n" not in self.buffer:
            chunk = self.pipe.read(65536)
            if not chunk:
                raise ConnectionError("daemon closed the connection")
            self.buffer += chunk
        line, self.buffer = self.buffer.split(b"\n", 1)
        return line.decode("utf-8")


def watchdog():
    print(f"smoke.py: no answer within {DEADLINE_SECONDS:g} s", file=sys.stderr, flush=True)
    os._exit(1)


def main():
    timer = threading.Timer(DEADLINE_SECONDS, watchdog)
    timer.daemon = True
    timer.start()
    selector = sys.argv[1] if len(sys.argv) > 1 else DEFAULT_SELECTOR
    try:
        with connect(pipe_path()) as pipe:
            rpc = Rpc(pipe)
            hello = rpc.call("system.hello", {"client": "smoke.py", "protocolVersion": 1})
            print("hello:", json.dumps(hello, ensure_ascii=False))
            result = rpc.call("selector.validate", {"text": selector})
            print(f"count: {result['count']} ({result['durationMs']} ms)")
            for match in result["matches"]:
                print(f"  {match['role']} {json.dumps(match.get('name', ''), ensure_ascii=False)} {match['elementId']}")
            print("validate:", json.dumps(result, ensure_ascii=False))
    except (OSError, RuntimeError, ConnectionError, KeyError, ValueError) as error:
        print(f"smoke.py: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    sys.exit(main())
