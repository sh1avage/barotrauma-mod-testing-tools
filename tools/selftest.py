#!/usr/bin/env python3
"""Server self-test of Mod Testing Tools (Windows; run with Windows Python: `python -I tools/selftest.py`).

Builds and installs the mod (tools/build.ps1 -Deploy), then starts a private headless DedicatedServer with only this
mod enabled. The server plugin sees MODTESTINGTOOLS_SELFTEST=1, starts a sandbox round and runs the mod's commands
through the server console (dummies, water, fire, full repair, submarine speed, pumps), writing ok/FAIL lines and a
final "SELFTEST PASS" or "SELFTEST FAIL" to logs/selftest-<time>.log. Character speed needs a connected player and
is not covered.

The test temporarily rewrites config_player.xml (mod list = Mod Testing Tools only). Every settings file the game may
touch is backed up to backups/<time>/ first and put back byte for byte afterwards (checked by SHA-256). The server runs
with -public false, a random password and its own ports. Adapted from the SeamlessArrival project's tools/sa.py.

There is one game install per machine, possibly shared with other projects: the test takes the same
machine-wide lock as their tools (a Windows byte-range lock on wartrauma-game.v2.lock in the temp folder) and refuses
to run while another process holds it. The game folder defaults to the Steam path; set BAROTRAUMA_DIR to override.
"""
import argparse
import hashlib
import msvcrt
import os
import re
import secrets
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PACKAGE_NAME = "Mod Testing Tools"
MOD_PACKAGE_PATH = "LocalMods/ModTestingTools/filelist.xml"
GAME_DIR = Path(os.environ.get("BAROTRAUMA_DIR", r"C:\Program Files (x86)\Steam\steamapps\common\Barotrauma"))
GAME_EXE = "Barotrauma.exe"
SERVER_EXE = "DedicatedServer.exe"
GUARDED_FILES = [
    "config_player.xml",
    "serversettings.xml",
    "Data/clientpermissions.xml",
    "Data/bannedplayers.xml",
    "Data/karmasettings.xml",
]
INTERESTING = re.compile(r"error|exception|Mod Testing Tools|ModTestingTools|MTT|plugin|\bCS\d{4}\b", re.I)
# Shared with the other projects' tools on purpose: one game install, one lock.
LOCK_PATH = Path(tempfile.gettempdir()) / "wartrauma-game.v2.lock"
LOCK_BYTE = 1 << 20


def _try_lock(fd: int) -> bool:
    os.lseek(fd, LOCK_BYTE, os.SEEK_SET)
    try:
        msvcrt.locking(fd, msvcrt.LK_NBLCK, 1)
        return True
    except OSError:
        return False


def _unlock(fd: int) -> None:
    os.lseek(fd, LOCK_BYTE, os.SEEK_SET)
    msvcrt.locking(fd, msvcrt.LK_UNLCK, 1)


class GameLock:
    """Machine-wide lock on the shared game install."""

    def __init__(self, purpose: str):
        self.purpose = purpose
        self.fd: int | None = None

    def __enter__(self):
        fd = os.open(LOCK_PATH, os.O_RDWR | os.O_CREAT | getattr(os, "O_BINARY", 0))
        if not _try_lock(fd):
            os.close(fd)
            try:
                holder = LOCK_PATH.read_text(encoding="utf-8", errors="replace").strip()
            except OSError:
                holder = ""
            sys.exit(f"the game is in use by another process: {holder or '(it is just starting)'}\n"
                     f"wait for it to finish; the lock is released automatically when that process ends")
        os.ftruncate(fd, 0)
        os.lseek(fd, 0, os.SEEK_SET)
        os.write(fd, (f"pid={os.getpid()} purpose=mod-testing-tools {self.purpose} "
                      f"since={time.strftime('%Y-%m-%d %H:%M:%S')} worktree={ROOT}\n").encode("utf-8"))
        self.fd = fd
        return self

    def __exit__(self, *exc):
        if self.fd is not None:
            try:
                os.ftruncate(self.fd, 0)
                _unlock(self.fd)
            finally:
                os.close(self.fd)
                self.fd = None
        return False


def running_pids(image: str) -> list[int]:
    out = subprocess.run(["tasklist", "/FI", f"IMAGENAME eq {image}", "/FO", "CSV", "/NH"],
                         capture_output=True, text=True, errors="replace").stdout
    pids = []
    for line in out.splitlines():
        parts = [p.strip().strip('"') for p in line.split('","')]
        if len(parts) >= 2 and parts[0].lower() == image.lower() and parts[1].isdigit():
            pids.append(int(parts[1]))
    return pids


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def make_test_config(original: str) -> str:
    package = f'<package path="{MOD_PACKAGE_PATH}" />'
    block = re.search(r"(<regularpackages\b[^>]*>)(.*?)(</regularpackages>)", original, re.S | re.I)
    if block and not block.group(1).endswith("/>"):
        return original[:block.start(2)] + f"\n      {package}\n    " + original[block.end(2):]
    # With no mods enabled the game writes an empty element instead of a block.
    empty = re.search(r"<regularpackages\b[^>]*/>", original, re.I)
    if empty:
        return original[:empty.start()] + f"<regularpackages>\n      {package}\n    </regularpackages>" + original[empty.end():]
    sys.exit("config_player.xml has no <regularpackages> block; not touching it")


class GuardedSettings:
    """Back up every settings file the game may write, swap in the test config, restore everything on exit."""

    def __init__(self, stamp: str):
        self.backups = ROOT / "backups" / stamp
        self.saved: dict[Path, tuple[Path, str]] = {}
        self.absent: list[Path] = []
        self.problems: list[str] = []

    def __enter__(self):
        self.backups.mkdir(parents=True, exist_ok=True)
        for rel in GUARDED_FILES:
            path = GAME_DIR / rel
            if path.is_file():
                copy = self.backups / rel.replace("/", "__")
                shutil.copy2(path, copy)
                if sha256(copy) != sha256(path):
                    raise OSError(f"backup of {path} does not match the original; nothing was changed")
                self.saved[path] = (copy, sha256(path))
            else:
                self.absent.append(path)
        config = GAME_DIR / "config_player.xml"
        if config not in self.saved:
            sys.exit(f"{config} not found; nothing was changed")
        try:
            config.write_text(make_test_config(config.read_text(encoding="utf-8-sig")), encoding="utf-8-sig")
        except BaseException:
            self.restore()
            raise
        print(f"backed up {len(self.saved)} settings files to {self.backups}; test config: {PACKAGE_NAME} only")
        return self

    def restore(self) -> None:
        for path, (copy, digest) in self.saved.items():
            name = path.relative_to(GAME_DIR)
            try:
                shutil.copy2(copy, path)
                if sha256(path) != digest:
                    raise OSError("content differs from the backup after copying")
                print(f"restored {name}: identical to backup")
            except OSError as error:
                self.problems.append(f"{name}: {error}")
        for path in self.absent:
            try:
                if path.exists():
                    path.unlink()
                    print(f"removed {path.relative_to(GAME_DIR)}: it did not exist before the test")
            except OSError as error:
                self.problems.append(f"{path.relative_to(GAME_DIR)} (did not exist before the test): {error}")
        for problem in self.problems:
            print(f"NOT RESTORED: {problem}")

    def __exit__(self, *exc):
        self.restore()
        return False


def stop_server(proc: subprocess.Popen) -> None:
    """Called from a finally block before the settings are restored, so it must never raise."""
    try:
        if proc.poll() is None:
            print(f"  stopping {SERVER_EXE}, pid {proc.pid}")
            subprocess.run(["taskkill", "/PID", str(proc.pid), "/T", "/F"], capture_output=True)
        proc.wait(timeout=30)
    except Exception as error:
        print(f"  WARNING: could not confirm that the server stopped: {error}")


def read_text(path: Path) -> str:
    return path.read_text(encoding="utf-8", errors="replace") if path.is_file() else ""


def deploy() -> None:
    result = subprocess.run(["pwsh", "-NoProfile", "-File", str(ROOT / "tools" / "build.ps1"), "-Deploy"], cwd=ROOT)
    if result.returncode != 0:
        sys.exit(f"build/install failed (exit code {result.returncode})")


def selftest(load_timeout: float, total_timeout: float, port: int) -> int:
    if running_pids(GAME_EXE) or running_pids(SERVER_EXE):
        sys.exit("Barotrauma or its server is running; close it first (the test swaps your mod list for a few minutes)")
    deploy()
    stamp = time.strftime("%Y%m%d-%H%M%S")
    logs = ROOT / "logs"
    logs.mkdir(exist_ok=True)
    devlog = logs / f"selftest-{stamp}.log"
    stdout_path = logs / f"server-stdout-{stamp}.txt"
    verdict = "NO VERDICT"
    started = time.time()
    with GuardedSettings(stamp) as guard, open(stdout_path, "wb") as stdout_file:
        env = dict(os.environ, MODTESTINGTOOLS_SELFTEST="1", MODTESTINGTOOLS_DEVLOG=str(devlog))
        args = [str(GAME_DIR / SERVER_EXE), "-name", "ModTestingToolsTest", "-public", "false",
                "-password", secrets.token_hex(8), "-port", str(port), "-queryport", str(port + 1), "-maxplayers", "2"]
        proc = subprocess.Popen(args, cwd=str(GAME_DIR), env=env, stdin=subprocess.DEVNULL,
                                stdout=stdout_file, stderr=subprocess.STDOUT)
        print(f"launched {SERVER_EXE} (private, port {port}), pid {proc.pid}; results in {devlog}")
        try:
            loaded, shown = False, 0
            while True:
                time.sleep(2)
                elapsed = time.time() - started
                text = read_text(devlog)
                if not loaded and "plugin initialising" in text:
                    loaded = True
                    print(f"  plugin loaded after {elapsed:.0f}s")
                lines = text.splitlines()
                for line in lines[shown:]:
                    print(f"  {line}")
                shown = len(lines)
                match = re.search(r"SELFTEST (PASS|FAIL)[^\r\n]*", text)
                if match:
                    verdict = match.group(0)
                    break
                if proc.poll() is not None:
                    verdict = f"SERVER EXITED WITHOUT VERDICT (code {proc.returncode})"
                    break
                if not loaded and elapsed > load_timeout:
                    verdict = f"PLUGIN NOT LOADED WITHIN {load_timeout:.0f}s"
                    break
                if elapsed > total_timeout:
                    verdict = f"TIMEOUT {total_timeout:.0f}s"
                    break
        finally:
            stop_server(proc)
            time.sleep(2)

    print(f"\n--- server console ({stdout_path.name}), lines about this mod, plugins and errors ---")
    for line in stdout_path.read_bytes().decode("utf-8", errors="replace").splitlines():
        if INTERESTING.search(line) and "clientpermissions.xml" not in line:
            print(f"  {line[:300]}")
    print(f"\nVERDICT: {verdict}")
    if guard.problems:
        print(f"SETTINGS NOT FULLY RESTORED: copy them back by hand from {guard.backups}")
        return 2
    return 0 if verdict.startswith("SELFTEST PASS") else 1


def main() -> None:
    # The server's lines contain characters such as "…" that a non-UTF-8 console can't show; printing them must not
    # crash the test (and turn a pass into exit code 1).
    for stream in (sys.stdout, sys.stderr):
        stream.reconfigure(errors="replace")
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--load-timeout", type=float, default=120.0, help="seconds to wait for the plugin to load")
    parser.add_argument("--timeout", type=float, default=420.0, help="seconds for the whole test")
    parser.add_argument("--port", type=int, default=27215)
    args = parser.parse_args()
    with GameLock("selftest"):
        sys.exit(selftest(args.load_timeout, args.timeout, args.port))


if __name__ == "__main__":
    main()
