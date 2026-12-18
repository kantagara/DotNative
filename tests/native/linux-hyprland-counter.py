"""Run a published Counter on Hyprland 0.57 (Lua), with python-gobject and grim."""
import argparse
import json
import os
import pathlib
import subprocess
import time

import gi

gi.require_version("Atspi", "2.0")
from gi.repository import Atspi, GLib

parser = argparse.ArgumentParser()
parser.add_argument("executable", type=pathlib.Path)
parser.add_argument("output", type=pathlib.Path)
parser.add_argument("--backend", choices=["wayland", "x11"], default="wayland")
args = parser.parse_args()
if os.getenv("XDG_SESSION_TYPE") != "wayland" or not os.getenv("WAYLAND_DISPLAY"):
    parser.error("Run inside the Hyprland Wayland session")
args.output.mkdir(parents=True, exist_ok=True)


def wait(check, reason):
    deadline = time.monotonic() + 15
    while time.monotonic() < deadline:
        while GLib.MainContext.default().iteration(False):
            pass
        if process.poll() is not None:
            raise RuntimeError(f"Exited early with {process.returncode}")
        value = check()
        if value:
            return value
        time.sleep(.08)
    raise TimeoutError(reason)


def client():
    clients = json.loads(subprocess.check_output(["hyprctl", "clients", "-j"]))
    return next((c for c in clients if c["pid"] == process.pid and c["mapped"]), None)


def dispatch(operation, parameters=""):
    selector = f'window="pid:{process.pid}"'
    result = subprocess.check_output(
        ["hyprctl", "dispatch", f"hl.dsp.window.{operation}({{{parameters}{selector}}})"],
        text=True,
    )
    if result.strip() != "ok":
        raise RuntimeError(result)


def tree(node):
    yield node
    for index in range(node.get_child_count()):
        child = node.get_child_at_index(index)
        if child:
            yield from tree(child)


def find(name, role):
    def query():
        for app in tree_root():
            if app and app.get_process_id() == process.pid:
                return next((n for n in tree(app) if n.get_name() == name and n.get_role_name() == role), None)
    return wait(query, f"Missing {role} {name}")


def tree_root():
    desktop = Atspi.get_desktop(0)
    return (desktop.get_child_at_index(i) for i in range(desktop.get_child_count()))


def click(name):
    button = find(name, "button")
    for index in range(button.get_n_actions()):
        if button.get_action_name(index) in ("click", "activate") and button.do_action(index):
            return
    raise RuntimeError(f"Cannot activate {name}")


def capture(name):
    time.sleep(.4)
    window = client()
    x, y = window["at"]
    width, height = window["size"]
    subprocess.run(["grim", "-g", f"{x},{y} {width}x{height}", args.output / f"{args.backend}-{name}.png"], check=True)


env = {k: v for k, v in os.environ.items() if not k.startswith("DOTNATIVE_PREVIEW_")}
env.update(GDK_BACKEND=args.backend, GTK_A11Y="atspi")
exe = args.executable.resolve()
process = subprocess.Popen([exe], cwd=exe.parent, env=env)
try:
    window = wait(client, "No mapped Hyprland client")
    assert window["xwayland"] == (args.backend == "x11"), window
    find("Count: 0", "label")
    for count in range(1, 4):
        click("Increment")
        find(f"Count: {count}", "label")
    capture("three")
    click("Reset")
    find("Count: 0", "label")
    if not client()["floating"]:
        dispatch("float", 'action="on",')
    dispatch("resize", "x=900,y=650,relative=false,")
    time.sleep(.6)
    button = find("Increment", "button")
    bounds = lambda: button.get_extents(Atspi.CoordType.WINDOW)
    initial = bounds().width
    dispatch("resize", "x=650,y=520,relative=false,")
    wait(lambda: client()["size"][0] == 650 and 0 < bounds().width < initial, "Stale GTK layout after shrink")
    capture("narrow")
    listeners = subprocess.check_output(["ss", "-ltnp"], text=True)
    assert f"pid={process.pid}," not in listeners
    for children in pathlib.Path(f"/proc/{process.pid}/task").glob("*/children"):
        assert not children.read_text().strip(), children
    dispatch("close")
    code = process.wait(timeout=15)
    assert code == 0, code
    print(f"PASS {args.backend} Counter, resize, single process, no TCP listener, clean exit")
finally:
    if process.poll() is None:
        process.kill()
        process.wait()
