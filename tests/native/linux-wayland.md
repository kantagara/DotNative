# Checking published GTK apps on Hyprland

Use a dedicated workspace in the logged-in Wayland session. Run each published
executable twice, first with `GDK_BACKEND=wayland` and then with `GDK_BACKEND=x11`.
Keep the same monitor, scale, theme and application files for both runs.

```bash
test "$XDG_SESSION_TYPE" = wayland && test -n "$WAYLAND_DISPLAY" || exit 1
hyprctl monitors
gsettings get org.gnome.desktop.interface color-scheme
backend=wayland
app=Counter
GDK_BACKEND="$backend" "/tmp/dn-out/$app/$app" &
pid=$!
```

Once the window appears, verify that the matching client has `xwayland: false`
for Wayland or `true` for XWayland. Check for a single process and no TCP
listeners while the app is interactive.

```bash
hyprctl clients -j | jq --argjson pid "$pid" '.[] | select(.pid == $pid) | {title,xwayland,size,floating}'
ps -o pid,ppid,args -p "$pid" --ppid "$pid"
ss -ltnp | grep -F "pid=$pid,"
```

- In Counter, click Increment three times, check each count, then Reset to zero.
- In WidgetSamples, type and edit text, move focus with Tab, navigate via the
  sidebar and back, and verify that Add item updates the shared cart. Scroll
  the 10,000-item list in both directions and check that rows update.
- Open the app generated from the published template. Check layout and input.
- Resize tiled and floating windows at integer and fractional scales. Check
  text clarity, clipping and click positions. Switch between light and dark
  system preferences, check the app follows, then restore the original setting.
- Capture each state with `grim "/tmp/$app-$backend-$state.png"` using a unique
  state name. Keep unrelated windows off the captured output.
- Close the window normally, then run `wait "$pid"; echo "$?"` in the launching
  shell. Require zero.

## Automated Counter check

With PyGObject, AT-SPI and grim installed on Hyprland 0.57 in Lua mode, run

```bash
for backend in wayland x11; do
  python3 tests/native/linux-hyprland-counter.py /tmp/dn-out/Counter/Counter /tmp/dn-proof --backend "$backend"
done
```

The test activates AT-SPI actions and checks the button width after shrinking
the window. Keep the window visible and unobstructed for the screenshots.

## Extending the X11 smoke test to other apps

`run-linux-standalone.sh` starts Xvfb with a private D-Bus session and forces X11.
Changing the backend alone cannot port `linux-standalone-smoke.py`.

1. Use the compositor's session bus and Wayland socket with `GTK_A11Y=atspi`.
   Match the mapped Hyprland client by PID and title and verify its backend.
   Replace X window discovery, geometry and focus with compositor queries.
2. Scope AT-SPI label searches to the launched application. Invoke the button's
   advertised click or activate action with `queryAction().doAction(index)`
   instead of sending XTest events via xdotool. Keep separate pointer checks
   for hit testing at fractional scale.
3. Capture frames with grim instead of ImageMagick's X root window capture.
   Request a normal close through Hyprland targeting the matched client instead
   of sending WM_DELETE_WINDOW through libX11.
4. Retain the label sequence, output assertions, timeout and exit checks.
   Check children across all threads and TCP listeners for both IPv4 and IPv6.
