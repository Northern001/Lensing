"""Windows smoke test for the published desktop app (and optionally the installer).

Starts a private copy of lensing-gui.exe, drives it through the local API
(download / pause / resume / cancel) and closes it like a user would.

Quit Lensing first (the app is single-instance). The installer part also needs
a machine without an installed Lensing, because it shares the uninstall entry,
shortcuts and browser registration with the real installation.

Usage:  py tests/smoke_gui.py dist/app-<version>/lensing-gui.exe [dist/Lensing-<version>-setup.exe]
"""
import contextlib
import ctypes
import hashlib
import io
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import threading
import time
import urllib.parse
import urllib.request
import zipfile
from http.server import ThreadingHTTPServer
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from range_server import Handler, Scenario  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
VERSION = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
API_PORT = 18765
EXT_ID = "nccabneokjklhpbchcnmfofhhngipjhp"
RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
UNINSTALL_KEY = (r"Software\Microsoft\Windows\CurrentVersion\Uninstall"
                 r"\{6E1B6D3A-6C7B-4A0E-9D3E-6B0F2E4A7C11}_is1")


def check(ok, name, info=""):
    print(("PASS " if ok else "FAIL ") + name + (f"  [{info}]" if info else ""), flush=True)
    if not ok:
        raise SystemExit(1)


def api(path, **params):
    url = f"http://127.0.0.1:{API_PORT}{path}"
    if params:
        url += "?" + urllib.parse.urlencode(params)
    with urllib.request.urlopen(url, timeout=10) as r:
        return json.load(r)


def wait(predicate, seconds=40):
    end = time.time() + seconds
    while time.time() < end:
        try:
            value = predicate()
            if value:
                return value
        except OSError:
            pass
        time.sleep(0.2)
    return None


def same_path(a, b):
    """Compare paths robustly: Windows runners hand out 8.3 short temp paths (RUNNER~1)."""
    try:
        return os.path.samefile(str(a), str(b))
    except OSError:
        return os.path.normcase(os.path.abspath(str(a))) == os.path.normcase(os.path.abspath(str(b)))


def task(task_id):
    return api(f"/api/tasks/{task_id}")["task"]


def wait_state(task_id, state):
    ok = wait(lambda: task(task_id)["state"] == state)
    t = task(task_id)
    check(bool(ok), f"task reaches {state}", t["message"])
    return t


def read_user_value(key, name):
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, key) as k:
            return winreg.QueryValueEx(k, name)[0]
    except FileNotFoundError:
        return None


def lensing_running():
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    kernel32.OpenMutexW.restype = ctypes.c_void_p
    handle = kernel32.OpenMutexW(0x00100000, False, "LensingAppGUI")  # SYNCHRONIZE
    if handle:
        kernel32.CloseHandle(ctypes.c_void_p(handle))
        return True
    return ctypes.get_last_error() != 2  # ERROR_FILE_NOT_FOUND


def preflight(with_installer):
    if lensing_running():
        raise SystemExit("Lensing is running: quit it from the tray icon, then run this again.")
    if with_installer:
        installed = read_user_value(UNINSTALL_KEY, "InstallLocation")
        if installed is not None:
            raise SystemExit(
                f"Lensing is already installed in {installed}\n"
                "The installer smoke test would overwrite and then remove its registration.\n"
                "Uninstall it first, use a clean machine, or leave out the setup argument.")


@contextlib.contextmanager
def keep_autostart():
    """The private copy syncs its own (off) autostart setting on launch, which
    deletes the Run entry of an installed Lensing."""
    import winreg
    saved = read_user_value(RUN_KEY, "Lensing")
    try:
        yield
    finally:
        if saved is not None:
            with winreg.CreateKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
                winreg.SetValueEx(k, "Lensing", 0, winreg.REG_SZ, saved)


def smoke_app(exe, work):
    app = work / "app"
    files = work / "files"
    out = work / "out"
    for d in (app, files, out):
        d.mkdir()
    shutil.copy2(exe, app)
    data = os.urandom(8 * 1024 * 1024)
    (files / "smoke.bin").write_bytes(data)
    data_mp4 = os.urandom(512 * 1024)
    (files / "smoke.mp4").write_bytes(data_mp4)
    (app / "Lensing.ini").write_text(
        f"dir={out}\nport={API_PORT}\nthreads=4\ncloseToTray=0\nlang=en\n"
        f"autoCategorize=1\ncategoryRules=Video: mp4\n", encoding="utf-8")

    scenario = Scenario()
    scenario.root = str(files)
    scenario.throttle = 400 * 1024
    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    server.scenario = scenario
    threading.Thread(target=server.serve_forever, daemon=True).start()
    url = f"http://127.0.0.1:{server.server_address[1]}/smoke.bin"

    proc = subprocess.Popen([str(app / "lensing-gui.exe")], cwd=app)
    try:
        ping = wait(lambda: api("/api/ping"), 60)
        check(ping and ping["version"] == VERSION, "app starts and answers ping", str(ping))
        check((app / "Lensing.db").is_file(), "SQLite state database created next to the exe")
        check((app / "Lensing.ini").is_file(), "legacy ini kept as backup")
        import sqlite3
        con = sqlite3.connect(str(app / "Lensing.db"))
        try:
            rows = dict(con.execute("SELECT key, value FROM settings").fetchall())
            check(rows.get("port") == str(API_PORT) and rows.get("lang") == "en",
                  "settings imported from Lensing.ini into SQLite", str(rows.get("port")))
        finally:
            con.close()
        try:
            os.remove(app / "Lensing.ini")  # further saves must come from the database, not the ini
        except OSError:
            pass

        tid = api("/api/download", url=url)["id"]
        check(bool(wait(lambda: task(tid)["done"] > 1024 * 1024)), "download makes progress")
        api(f"/api/tasks/{tid}/pause")
        paused = wait_state(tid, "paused")
        scenario.throttle = 0
        api(f"/api/tasks/{tid}/resume")
        done = wait_state(tid, "done")
        check(done["sha256"] == hashlib.sha256(data).hexdigest() and
              Path(done["output"]).read_bytes() == data, "resumed file is intact",
              f"paused at {paused['done']}")
        check(same_path(done["output"], out / "smoke.bin"), "unmatched file stays in the download folder",
              done["output"])

        mp4_url = f"http://127.0.0.1:{server.server_address[1]}/smoke.mp4"
        tid = api("/api/download", url=mp4_url)["id"]
        done_mp4 = wait_state(tid, "done")
        want_mp4 = out / "Video" / "smoke.mp4"
        check(same_path(done_mp4["output"], want_mp4) and want_mp4.is_file() and
              want_mp4.read_bytes() == data_mp4 and not (out / "smoke.mp4").exists(),
              "finished download is auto-categorized into a subfolder", done_mp4["output"])
        check("Categorized: Video" in done_mp4.get("message", ""),
              "task message notes the category", done_mp4.get("message", ""))

        scenario.throttle = 400 * 1024
        tid = api("/api/download", url=url)["id"]
        check(bool(wait(lambda: task(tid)["done"] > 0)), "second download starts")
        api(f"/api/tasks/{tid}/pause")
        wait_state(tid, "paused")
        api(f"/api/tasks/{tid}/cancel")
        wait_state(tid, "cancelled")
        check(not list(out.glob("*.lensing")), "cancelling a paused task removes its parts")

        subprocess.run(["taskkill", "/PID", str(proc.pid)], check=True)
        check(proc.wait(20) == 0, "app closes cleanly")
        con = sqlite3.connect(str(app / "Lensing.db"))
        try:
            rows = con.execute("SELECT data FROM tasks ORDER BY pos").fetchall()
        finally:
            con.close()
        parsed = [json.loads(r[0]) for r in rows]
        check(len(parsed) == 3, "API/extension tasks are persisted to SQLite", f"{len(parsed)} rows")
        check(all(d.get("IsApi") is True for d in parsed), "persisted API tasks keep IsApi=true")
        check(any(str(d.get("OutputPath", "")).replace("/", "\\").endswith(r"Video\smoke.mp4")
                  for d in parsed), "categorized task path is synced to the state database")
        log = (app / "app.log").read_text(encoding="utf-8", errors="replace")
        check(not any(k in log for k in ("dispatcher:", "domain:")), "no unhandled errors in app.log", "")
        jlog = (app / "Lensing.log.jsonl").read_text(encoding="utf-8", errors="replace").splitlines()
        entries = [json.loads(ln) for ln in jlog if ln.strip()]
        check(len(entries) >= 2 and all({"ts", "level", "cat", "msg"} <= set(e) for e in entries),
              "structured jsonl log written", f"{len(entries)} entries")
        check(any(e["cat"] == "app" and e["msg"].startswith("start pid=") for e in entries),
              "startup logged with category app")
    finally:
        if proc.poll() is None:
            proc.kill()
        server.shutdown()


def crx_version(path):
    data = path.read_bytes()
    header = struct.unpack("<I", data[8:12])[0]
    with zipfile.ZipFile(io.BytesIO(data[12 + header:])) as z:
        return json.loads(z.read("manifest.json"))["version"]


def check_extension(target, when):
    want = crx_version(target / "extension" / "Lensing.crx")
    for browser in (r"Microsoft\Edge", r"Google\Chrome"):
        got = read_user_value(rf"Software\{browser}\Extensions\{EXT_ID}", "version")
        # 浏览器会核对注册版本与 CRX 内部版本，不一致就拒绝安装扩展。
        check(got == want, f"{browser} registration matches the CRX after {when}", f"{got} / {want}")


def smoke_installer(setup, work):
    target = work / "installed"
    silent = ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]
    # 故意不传 /TASKS=：默认勾选项和升级时沿用的勾选项正是要测的内容。
    install = [str(setup), *silent, f"/DIR={target}"]
    try:
        subprocess.run(install, check=True, timeout=300)
        check((target / "lensing-gui.exe").is_file(), "installer installs the app")
        check_extension(target, "install")
        subprocess.run(install, check=True, timeout=300)
        check_extension(target, "upgrade")
    finally:
        uninstaller = target / "unins000.exe"
        if uninstaller.is_file():
            subprocess.run([str(uninstaller), *silent], check=True, timeout=300)


def main():
    preflight(with_installer=len(sys.argv) > 2)
    work = Path(tempfile.mkdtemp(prefix="lensing-smoke-"))
    try:
        with keep_autostart():
            smoke_app(Path(sys.argv[1]).resolve(), work)
        if len(sys.argv) > 2:
            smoke_installer(Path(sys.argv[2]).resolve(), work)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    print("smoke test passed")


if __name__ == "__main__":
    main()
