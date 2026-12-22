# Desktop windows, menus and shortcuts

RC6 development builds support application menus in macOS, Windows and Linux desktop hosts. Override `BuildMenu()` on the root component passed to `Run<T>()`. The same menu item handles a click and a keyboard shortcut.

## Set the title and minimum size

Override `BuildWindow()` on the root component. It works independently of `BuildMenu()`.
Reading a `State<T>` value here updates the window after a successful render.

```csharp
public sealed class Notes : Component
{
    private readonly State<string> name = new("Untitled");

    public override DesktopWindowOptions BuildWindow() =>
        new($"{name.Value} — Notes", minimumWidth: 560, minimumHeight: 360);

    public override Element Build() =>
        new Button("New note", () => name.Value = "New note");
}
```

Return null to leave the current settings alone. Pass zero to remove the requested
minimum for either axis. Each dimension accepts 0 through 32767 logical units.
Titles accept at most 4096 UTF-16 code units and exclude NUL.

AppKit applies a content minimum in points. GTK sets a minimum size request on
the top-level widget, including its in-window menu. Windows computes a tracking
minimum from the client area at the current DPI and adds the frame and menu.
The OS or native controls may require more room. The primary window may show
the launch title briefly before the first update. This API does not restore
window position. Mobile hosts skip this override.

## Confirm window close

Set `CanCloseAsync` on the root window options. The host asks on the UI thread
when the user closes the primary window. Return `true` to let the native host
continue shutdown or `false` to stay open. You can await a save or an in-app
confirmation. Repeated close requests are suppressed during the decision. An
exception cancels the close and is logged. Use the supplied cancellation token
to stop pending work on session shutdown.

This covers AppKit window close, GTK close-request and Windows WM_CLOSE with
matching desktop backends. The standard Mac host leaves the window delegate
available to DotNative. A custom delegate must not occupy that slot. Application
Quit on macOS, OS termination and process failure can bypass this callback.
Keep recovery checkpoints for those cases. Without a callback the native
window closes normally.

## Save a document

The following root component edits a local scratch file. It disables Save until the text changes and keeps it disabled during a write. If the user types during the write, the newer text stays dirty.

```csharp
using System;
using System.IO;
using System.Threading.Tasks;
using DotNative;

public sealed class Editor : Component
{
    private readonly string path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DotNativeExample", "notes.txt");
    private readonly State<string> text = new("");
    private readonly State<string> saved = new("");
    private readonly State<bool> busy = new(false);
    private readonly State<string> status = new("");

    public Editor()
    {
        if (File.Exists(path))
            saved.Value = text.Value = File.ReadAllText(path);
    }

    public override DesktopWindowOptions BuildWindow() => new("Editor")
    {
        CanCloseAsync = async stopping =>
        {
            if (busy.Value) return false;
            if (text.Value != saved.Value) await SaveAsync();
            return !stopping.IsCancellationRequested && text.Value == saved.Value;
        }
    };

    public override MenuBar BuildMenu() => new(
        new Menu("File",
            new MenuItem("Save", SaveAsync)
                .Shortcut(Key.S, Modifier.Primary)
                .Enabled(!busy.Value && text.Value != saved.Value)));

    public override Element Build() => new VStack(
        new TextField(text.Value, value => text.Value = value)
        {
            Input = new() { IsMultiline = true },
        }.Height(240),
        new Text(status.Value));

    private async Task SaveAsync()
    {
        var snapshot = text.Value;
        busy.Value = true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, snapshot);
            saved.Value = snapshot;
            status.Value = "Saved";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            status.Value = error.Message;
        }
        finally { busy.Value = false; }
    }
}
```

The renderer tracks state read by `BuildMenu()` even when the view does not read it. A successful render commits the callbacks and sends changed enabled and checked flags to the host. Changes to labels, order, roles or gestures replace the menu. Returning null removes it. Construct descriptions without side effects. Put work in an `Action` or a `Func<Task>` callback.

## Show a check mark

Use `.Checked(bool)` to display a setting in the menu. The callback changes application state. The next render updates the check mark in place, including when the setting changes outside the menu.

```csharp
public sealed class Notes : Component
{
    private readonly State<bool> showStatus = new(true);

    public override MenuBar BuildMenu() => new(
        new Menu("View",
            new MenuItem("Show Status", () => showStatus.Value = !showStatus.Value)
                .Checked(showStatus.Value)
                .Shortcut(Key.S, Modifier.Primary, Modifier.Alt)));

    public override Element Build() =>
        showStatus.Value ? new Text("Notes — Ready") : new Text("Notes");
}
```

Clicks and shortcuts use the same callback. The host waits for your state change before it updates the check mark, so cancelling a change leaves the old value visible. A disabled item can still display a check mark.

`MenuItem.IsChecked` is `null` for an ordinary command. Calling `.Checked(false)` makes it an unchecked toggle. Switching between an ordinary command and a toggle replaces the menu because GTK uses a stateful action for toggles. AppKit and Windows display native check marks.

## Combine modifiers

All modifiers are explicit. Use `Primary` for a platform convention and `Ctrl` for the physical Control key. With no modifiers the shortcut is a bare key. Bare keys and Shift typing yield to native text editors.

| Shortcut | macOS | Windows and Linux |
| --- | --- | --- |
| `.Shortcut(Key.S, Modifier.Primary)` | Command+S | Ctrl+S |
| `.Shortcut(Key.S, Modifier.Shift)` | Shift+S | Shift+S |
| `.Shortcut(Key.S, Modifier.Primary, Modifier.Shift)` | Command+Shift+S | Ctrl+Shift+S |
| `.Shortcut(Key.S, Modifier.Ctrl, Modifier.Shift)` | Control+Shift+S | Ctrl+Shift+S |
| `.Shortcut(Key.S, Modifier.Primary, Modifier.Alt, Modifier.Shift)` | Command+Option+Shift+S | Ctrl+Alt+Shift+S |

Both calls below describe the same gesture. Choose one for a given menu.

```csharp
item.Shortcut(Key.S, Modifier.Ctrl | Modifier.Shift);
item.Shortcut(Key.S, Modifier.Ctrl, Modifier.Shift);
```

Shortcuts must be unique after platform mapping. For example, Primary+S and Ctrl+S collide on Windows and Linux. The key set covers letters, digits, selected punctuation, Escape and Control-Tab navigation. Keyboard layout and system-reserved combinations can affect delivery.

## Route Escape and Control-Tab

Bind Escape to a reversible action in the active layer. Keep Tab and Shift+Tab for native focus traversal. For switching documents, use the physical Control key on all desktop hosts.

```csharp
new Menu("View",
    new MenuItem("Dismiss", DismissPanel).Shortcut(Key.Escape),
    new MenuItem("Next document", NextDocument).Shortcut(Key.Tab, Modifier.Ctrl),
    new MenuItem("Previous document", PreviousDocument)
        .Shortcut(Key.Tab, Modifier.Ctrl, Modifier.Shift))
```

Only unmodified Escape and Ctrl+Tab with optional Shift are accepted. This avoids capturing focus traversal, Alt+Tab and Command+Tab. Focused text editors get first use of Escape, Tab combinations and bare or Shift-only typing, even if they do nothing with the key. A standard Save shortcut stays available. AppKit disables the corresponding menu items while editing. Native focus order follows each host and its keyboard accessibility settings.

Studio uses Escape to cancel the pending window close or dismiss Settings. Cancelling a close keeps unsaved changes intact.

## Give native text editing priority

Assign roles to canvas commands so their shortcuts yield to a focused text editor.

```csharp
new MenuItem("Undo", UndoCanvas)
    .Shortcut(Key.Z, Modifier.Primary)
    .Role(MenuRole.Undo)
```

Use `MenuRole.Redo` for redo and `MenuRole.Layout` for pane resizing. Shortcuts yield to the focused native editor. Save stays available. Native redo key bindings can vary by platform.

Clicking Undo or Redo in a menu also targets the focused editor. Its history is independent of the document callbacks and their enabled flags. When the editor has nothing to undo, the document stays unchanged. On GTK a history item may remain enabled and do nothing in this case. AppKit checks the text responder’s undo manager. Windows queries the WinUI TextBox when the menu opens. Password controls on Windows do not expose history. After focus leaves the editor, the application command and its enabled state apply again.

On Windows, deploy the matching RC6 WinUI renderer with the desktop host. Hosts loading an older renderer fall back to the earlier application-wide accelerator behavior. To check routing, edit the canvas, type in a text field and press Ctrl+Z or Command+Z. Only the text should change. Move focus to the canvas and repeat to undo its edit.

## Native integration

AppKit places `.Role(MenuRole.Settings)` in the application menu. Windows uses the menu of the HWND hosting WinUI. GTK4 uses a popover menu bar and actions. Tags and event listeners are internal. If you used an earlier Studio preview, replace numeric commands and manual menu listeners with `BuildMenu()`. For local project dialogs use [FilePicker](native-plugin-packages.md#filepicker-in-rc6-development-builds).

## Show a desktop context menu

Use `DesktopContextMenu.ShowAsync` from a UI callback such as the More button on a message.
The menu captures the current command list, including checked and disabled states.
It returns `false` on dismissal or `true` after the selected action finishes.
Handle errors in the callback, including any failures from the selected action.

```csharp
public sealed class MessageActions : Component
{
    private readonly State<bool> pinned = new(false);

    public override Element Build() =>
        new Button(pinned.Value ? "Pinned · More" : "More", async () =>
        {
            try
            {
                await DesktopContextMenu.ShowAsync(
                    new MenuItem("Pin", () => pinned.Value = !pinned.Value)
                        .Checked(pinned.Value),
                    new MenuItem("Unpin", () => pinned.Value = false)
                        .Enabled(pinned.Value)
                );
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.Message);
            }
        });
}
```

AppKit and Win32 open a native popup at the pointer. GTK4 uses a popover at the
pointer or the window center if the pointer is unavailable. The application
menu stays installed. Use 1–256 plain items without shortcuts, roles, tabs or
NUL characters. Reopen the popup to refresh it.

Attach the same menu directly to a focusable desktop control.

```csharp
new Button("Message", OpenMessage)
    .ContextMenu(
        new MenuItem("Pin", TogglePin).Checked(pinned.Value),
        new MenuItem("Delete", DeleteMessage).Enabled(canDelete.Value)
    )
```

Right-click the control or focus it and press Shift+F10. GTK and WinUI also
support the Menu key. AppKit accepts Control-click and requires the system to
deliver F10 as a function key. Use `.OnContextRequested(handler)` instead to
build items on demand. The last context subscription wins. The popup follows
the pointer even for keyboard requests. Hosts try to restore the previous
focus if the view still exists. A non-focusable label needs a focusable parent
or an explicit More button for keyboard users. Editors can reserve their own
native context gestures. Use a matching renderer with opcode 60 mask bit 64.
On mobile and web the gesture has no desktop adapter and direct calls to
`ShowAsync` throw `PlatformNotSupportedException`.
