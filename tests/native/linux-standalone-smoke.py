"""Smoke test of a published Linux application (dotnative publish linux).

Starts the executable on its own: no DevHost, no preview token, no socket. With
--counter it drives Samples/Counter through real X11 input (AT-SPI locates the
widgets, XTest clicks them) and checks the labels the C# state produces. Then it
closes the window through the window manager protocol and requires exit code 0.

Run inside a dedicated X11 session (see run-linux-standalone.sh). Requires
python3-pyatspi, xdotool and ImageMagick's import command.
"""
import argparse
import ctypes
import os
import pathlib
import subprocess
import time

import pyatspi
from gi.repository import GLib

parser = argparse.ArgumentParser()
parser.add_argument("--executable", type=pathlib.Path, required=True)
parser.add_argument("--output", type=pathlib.Path, required=True)
parser.add_argument("--title", required=True, help="Expected window title.")
parser.add_argument("--wide-window", action="store_true", help="Capture only the application at desktop width.")
parser.add_argument("--flow", action="store_true")
parser.add_argument("--studio", action="store_true", help="Edit the FNI popup animation on a temporary project copy.")
parser.add_argument("--counter", action="store_true", help="Click through Samples/Counter.")
parser.add_argument("--expect-label", action="append", default=[], help="Accessible label that must appear.")
parser.add_argument("--tap", action="append", default=[], help="Accessible name of a control to click, after the labels appeared.")
parser.add_argument("--expect-after", action="append", default=[], help="Accessible label that must appear after the taps.")
parser.add_argument("--expect-output", action="append", default=[], help="Text the application must print.")
args = parser.parse_args()
args.output.mkdir(parents=True, exist_ok=True)
for name in ("PASS.txt", "FAIL.txt", "failure.png"):
    (args.output / name).unlink(missing_ok=True)
log_path = args.output / "application.log"
window_origin = (0, 0)


def pump():
    context = GLib.MainContext.default()
    while context.pending():
        context.iteration(False)


def await_check(reason, check, timeout=20):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        pump()
        value = check()
        if value:
            return value
        if process.poll() is not None:
            raise AssertionError(f"{reason}: the application exited with {process.returncode}")
        time.sleep(.05)
    raise AssertionError(reason)


def descendants(node):
    # AT-SPI can return a missing child as GTK rebuilds the visual tree.
    if node is None:
        return
    yield node
    for child in node:
        yield from descendants(child)


def find(name):
    return next((n for n in descendants(pyatspi.Registry.getDesktop(0)) if n.name == name), None)


def label(name):
    return await_check(f"Missing accessible label {name!r}", lambda: find(name))


def xdo(*arguments):
    return subprocess.run(["xdotool", *map(str, arguments)], check=True, capture_output=True, text=True, timeout=5).stdout


def tap(name):
    node = label(name)
    node = node.parent if node.getRoleName() == "label" else node
    # GTK 4.14 returns (0, 0) for screen coordinates; use window-relative bounds.
    r = node.queryComponent().getExtents(pyatspi.WINDOW_COORDS)
    xdo("mousemove", r.x + window_origin[0] + r.width // 2, r.y + window_origin[1] + r.height // 2)
    xdo("mousedown", 1)
    time.sleep(.08)
    xdo("mouseup", 1)


def exercise_divider():
    def bounds():
        return label("Resize outline").queryComponent().getExtents(pyatspi.WINDOW_COORDS)

    initial = bounds()
    x = window_origin[0] + initial.x + initial.width // 2
    y = window_origin[1] + initial.y + initial.height // 2
    xdo("mousemove", x, y)
    xdo("mousedown", 1)
    try:
        time.sleep(.1)
        xdo("mousemove", x + 24, y)
        await_check("Dragging outside the grip did not resize the pane", lambda: bounds().x >= initial.x + 20)
    finally:
        xdo("mouseup", 1)
    time.sleep(.2)
    await_check("Release lost the drag offset", lambda: abs(bounds().x - initial.x - 24) <= 1)
    xdo("key", "Left")
    await_check("Left arrow did not resize by 8", lambda: abs(bounds().x - initial.x - 16) <= 1)
    xdo("key", "Left", "Left")
    await_check("Could not restore the original pane width", lambda: bounds().x == initial.x)


def screenshot(name):
    subprocess.run(["import", "-window", window if args.wide_window else "root", str(args.output / name)], check=True, capture_output=True, timeout=10)


def request_close(xid):
    """Sends WM_DELETE_WINDOW, the request a window manager's close button makes.
    (xdotool's windowclose destroys the X window instead, and older xdotool
    releases have no windowquit.)"""
    x11 = ctypes.CDLL("libX11.so.6")
    x11.XOpenDisplay.restype = ctypes.c_void_p
    x11.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
    x11.XInternAtom.restype = ctypes.c_ulong

    class ClientMessage(ctypes.Structure):
        _fields_ = [("type", ctypes.c_int), ("serial", ctypes.c_ulong), ("send_event", ctypes.c_int),
                    ("display", ctypes.c_void_p), ("window", ctypes.c_ulong), ("message_type", ctypes.c_ulong),
                    ("format", ctypes.c_int), ("data", ctypes.c_long * 5)]

    class Event(ctypes.Union):
        _fields_ = [("client", ClientMessage), ("pad", ctypes.c_long * 24)]

    display = x11.XOpenDisplay(None)
    assert display, "Cannot open the X display"
    try:
        event = Event()
        event.client.type = 33  # ClientMessage
        event.client.window = xid
        event.client.message_type = x11.XInternAtom(display, b"WM_PROTOCOLS", 0)
        event.client.format = 32
        event.client.data[0] = x11.XInternAtom(display, b"WM_DELETE_WINDOW", 0)
        x11.XSendEvent.argtypes = [ctypes.c_void_p, ctypes.c_ulong, ctypes.c_int, ctypes.c_long, ctypes.c_void_p]
        assert x11.XSendEvent(display, xid, 0, 0, ctypes.byref(event)), "XSendEvent failed"
        x11.XFlush.argtypes = [ctypes.c_void_p]
        x11.XFlush(display)
    finally:
        x11.XCloseDisplay.argtypes = [ctypes.c_void_p]
        x11.XCloseDisplay(display)


def application_window():
    try:
        candidates = xdo("search", "--onlyvisible", "--name", "").splitlines()
    except subprocess.CalledProcessError:
        return None  # xdotool exits 1 while nothing is mapped yet.
    for xid in candidates:
        try:
            if xdo("getwindowname", xid).strip() == args.title:
                return xid
        except subprocess.CalledProcessError:
            pass  # The window went away between the two queries.
    return None


environment = dict(os.environ)
# A published application must not depend on (or accept) preview transport state.
for name in ("DOTNATIVE_PREVIEW_TOKEN", "DOTNATIVE_PREVIEW_PORT", "DOTNATIVE_PREVIEW_PORT_FILE"):
    environment.pop(name, None)
with log_path.open("w") as log:
    process = subprocess.Popen([str(args.executable.resolve())], cwd=args.executable.resolve().parent, stdout=log, stderr=subprocess.STDOUT, env=environment)
try:
    window = await_check(f"No X11 window titled {args.title!r}", application_window)
    if args.studio or args.flow:
        xdo("windowsize", "--sync", window, 1120, 740)
    elif args.wide_window:
        xdo("windowsize", "--sync", window, 900, 560)
    geometry = dict(line.split("=", 1) for line in xdo("getwindowgeometry", "--shell", window).splitlines() if "=" in line)
    window_origin = (int(geometry["X"]), int(geometry["Y"]))
    # No window manager runs under Xvfb, so focus is set directly. That fails
    # (BadMatch) until the window is mapped and viewable; wait for it.

    def focused():
        try:
            xdo("windowfocus", window)
            return True
        except (subprocess.CalledProcessError, subprocess.TimeoutExpired):
            return False

    await_check("The application window never became viewable", focused)
    for expected in args.expect_label:
        label(expected)
    if args.flow:
        label("FNI destination")
        time.sleep(.4)
        tap("+")
        time.sleep(.3)
        screenshot("zoom.png")
        tap("Fit")
        time.sleep(.25)
        screenshot("board.png")
        tap("Preview")
        time.sleep(.35)
        screenshot("source.png")
        tap("Replay")
        label("Back")
        time.sleep(1.1)
        screenshot("popup.png")
        tap("Close editor")
        label("Pending C#")
        tap("Review")
        label("Save file")
        screenshot("changes.png")
        tap("Save file")
        label("Saved")
    elif args.studio:
        label("Ease out")
        time.sleep(.4)
        screenshot("started.png")
        exercise_divider()
        tap("Ease out")
        label("Review")
        tap("+")
        label("310 ms")
        request_close(int(window))
        label("Save changes before closing Studio?")
        screenshot("close-prompt.png")
        tap("Cancel")
        label("310 ms")
        tap("Live")
        label("FNI offline preview")
        tap("Add key")
        label("Remove key")
        time.sleep(.35)
        screenshot("timeline.png")
        tap("Play")
        time.sleep(.7)
        screenshot("curve.png")
        tap("Review")
        label("Save file")
        time.sleep(.25)
        screenshot("review.png")
        tap("Save file")
        label("Saved")
        xdo("key", "ctrl+n")
        label("Application ID")
        screenshot("new-project.png")
    elif args.counter:
        label("Count: 0")
        screenshot("started.png")
        for count in (1, 2, 3):
            tap("Increment")
            label(f"Count: {count}")
        screenshot("incremented.png")
        tap("Reset")
        label("Count: 0")
    else:
        time.sleep(.5)  # Let the first frame reach the X server.
        screenshot("started.png")
    for name in args.tap:
        tap(name)
    for expected in args.expect_after:
        label(expected)
    if args.tap:
        screenshot("tapped.png")
    for expected in args.expect_output:
        await_check(f"The application did not print {expected!r}", lambda: expected in log_path.read_text(errors="replace"))
    # One process, no helpers: the managed application and the renderer share it.
    children = pathlib.Path(f"/proc/{process.pid}/task/{process.pid}/children").read_text().split()
    assert not children, f"The application started child processes: {children}"
    listening = [line for line in pathlib.Path("/proc/net/tcp").read_text().splitlines()[1:] if line.split()[3] == "0A"]
    sockets = {os.readlink(f"/proc/{process.pid}/fd/{fd}") for fd in os.listdir(f"/proc/{process.pid}/fd") if os.path.islink(f"/proc/{process.pid}/fd/{fd}")}
    inodes = {line.split()[9] for line in listening}
    owned = [s for s in sockets if s.startswith("socket:[") and s[8:-1] in inodes]
    assert not owned, f"The application listens on TCP: {owned}"
    # Close like a user would; the session must dispose and the process exit cleanly.
    request_close(int(window))
    deadline = time.monotonic() + 15
    while process.poll() is None and time.monotonic() < deadline:
        pump()
        time.sleep(.05)
    assert process.poll() is not None, "The application did not exit after its window closed"
    assert process.returncode == 0, f"Exit code {process.returncode} after closing the window"
    summary = f"PASS published {args.executable.name}: window {args.title!r}" + (", Increment x3 and Reset through X11 input" if args.counter else "") + "".join(f", label {e!r}" for e in args.expect_label) + "".join(f", clicked {e!r}" for e in args.tap) + "".join(f", then label {e!r}" for e in args.expect_after) + "".join(f", output {e!r}" for e in args.expect_output) + ", single process without TCP listener, clean exit on close"
    (args.output / "PASS.txt").write_text(summary + "\n")
    print(summary)
except BaseException as error:
    try:
        screenshot("failure.png")
    except Exception:
        pass
    (args.output / "FAIL.txt").write_text(f"{error}\n\n{log_path.read_text(errors='replace')}")
    raise
finally:
    if process.poll() is None:
        process.kill()
        process.wait()
