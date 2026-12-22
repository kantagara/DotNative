# DotNative Studio prototype

Run the source checkout on an Apple Silicon Mac with the DotNative macOS preview prerequisites. Start from the repository root.

```sh
DOTNATIVE_INSPECT=studio DOTNATIVE_STUDIO_PROJECT="$PWD/tools/DotNative.Studio" \
  dotnet run --project tools/DotNative.Cli -- run mac --hot-reload --project tools/DotNative.Studio
```

On first launch, preview **Dark** or **Light**, then confirm with **OK**. Studio remembers the theme and opens **Projects** on later launches. Search the last 20 projects by name or path. **Remove** forgets a recent entry and leaves the files intact. Tempo is available under **Samples**. Choose **Settings** in the toolbar (Command-comma on macOS) to change the theme, text size, contrast or canvas grid. These preferences do not change the app being edited. Studio remembers your choice in `DotNative/Studio/theme.txt` under the current user’s .NET `LocalApplicationData` directory. Delete that file to see the chooser again.

## Create a project

Choose **New Project** on the Projects screen or press **⌘N** on macOS or **Ctrl+N** on Windows and Linux. Pick an existing parent directory, enter a C# project name and review the application ID. **Create** writes the bundled native DotNative template into a new subdirectory and opens App.cs. Studio refuses to overwrite existing destinations. Creating the source tree needs no template installation. Building the generated app requires the .NET SDK, package restore and the chosen platform toolchain.

Studio declares its commands in [Workspace.BuildMenu](Workspace.Menu.cs) and uses DotNative.FilePicker on all three desktop platforms. See [desktop menus](../../docs/desktop-menus.md) for modifier combinations and reactive enabled states. Open Project selects a file. Open Folder selects a directory. New Project uses the same folder picker for the parent directory.

## Edit a project

**Open Project** filters the desktop file dialog to `.csproj` files. Use **Open Folder** to select a directory.

Choose **Open Project** for a .csproj or **Open Folder** for a project directory. Both use the system dialog on macOS, Windows and Linux. Filter files and choose a C# file. For example, open `Samples/Counter`, choose `App.cs`, select **Hello, DotNative!** on the canvas and change its font size. Use **Review** to check the changed values and line numbers. **Save file** writes those changes to disk. **Discard edits** returns to the file list without writing. Undo and redo work across saves until you switch files or reload. After a restart, reopen the same project and file to review a recovered draft.

When switching files, Flow screens or projects with pending edits, Studio opens the diff. **Save file** (⌘S or Ctrl+S) writes the current file and continues to the requested destination. **Discard edits** continues without writing. **Cancel** keeps the current file and undo history. If saving fails, the diff stays open for retry or cancellation. If a selected file or project cannot open, Studio keeps the current document, including any edits you chose to discard. In **Code**, finish with **Done** before switching.

On Windows, try editing an animation duration, pressing Alt+F4 and choosing **Cancel**. The file stays unchanged until you press Ctrl+S to save the edit.

Closing the primary window with pending C# edits, an open Code buffer or unsaved Tempo changes offers **Save**, **Discard** and **Cancel**. Save validates the Code buffer and saves the source before saving Tempo. If a write fails, the window stays open with an error. A successful first write remains on disk if the second fails. Discard removes the pending source recovery copy. Cancel returns to editing. On macOS, use the window close button for this check. Application Quit and forced termination can bypass the prompt.

The file browser scans the project directory, skipping links, hidden paths, build folders and common generated files. It does not evaluate MSBuild, follow linked compile items, or run the project. Nested project folders can appear. The static canvas approximates explicit constructor calls and direct stack children. Bindings, custom widgets, conditional branches, dynamic collections and event handlers require the running app to verify. Roslyn matches syntax, not resolved types. Always review the selected file and lines, especially for controls with matching names.

**Recover an unsaved project file.** Studio keeps the latest applied source in the profile's `Recovery` directory. After a crash or normal exit, opening the same file with the same profile shows **Review recovered changes**. Use **Back** to continue editing, **Save file** to replace the source after validation, or **Discard edits** to remove the copy. Undoing to the original source clears the copy too. Text typed into **Code** is protected only after **Done**. This feature excludes the Tempo demo, selection and history.

The copy contains plaintext C# source. Keep the profile private. Set `DOTNATIVE_STUDIO_PROFILE` to an absolute path to choose a profile. A changed file or damaged draft is never merged automatically. Look for `conflict-*.txt` in `Recovery` and compare the text below its metadata line with the project file. Remove archived copies manually when finished. If Studio reports that recovery is unavailable, save explicitly before closing. An interrupted write can leave the previous complete copy.

The inspector edits ordinary literal captions and existing single-integer calls to `Padding`, `Spacing`, `FontSize`, `CornerRadius`, `Width` and `Height`. A save checks C# syntax and refuses stale files. Reload after changes in another editor. Use UTF-8 source up to 1 MiB and 500 recognized layers per file. MCP editing remains scoped to the Tempo demo and is unavailable in project mode.

## Animation editor

Open `Samples/FaliNamIgrac`, choose **Animations**, then open `Features/GameEditor/GameSavedPopup.cs`. Select **entrance**, choose **Ease out** or drag the orange handles. Adjust the duration and scrub the timeline or use **Play**. The marker shows the normalized curve over time. It does not execute the project. **Review** and **Save file** write the edited arguments. To open a file directly, set `DOTNATIVE_STUDIO_OPEN` to an absolute project path and `DOTNATIVE_STUDIO_FILE` to its project-relative C# file before launching.

The animation filter searches up to 32 MiB of C# for candidate calls. Supported `AnimateToAsync` timings include whole seconds or milliseconds and pairs of conditional millisecond literals. Studio recognizes omitted easing, built-in curves, the FNI smoothstep lambda and literal cubic Bézier coordinates. X runs from 0 to 1 and Y from −1 to 2. Use the four sliders on platforms without pan gestures. Arbitrary lambdas are left untouched.

For a new style transition, pick a supported visual layer and choose **Add transition**. The four presets map to the runtime's linear, cubic-in, cubic-out and smoothstep presets. A style transition needs a change in a supported visual property to run. This generates a fluent `.Transition(...)` call that requires the DotNative namespace. Studio reopens its own generated transition shape.

## Tempo demo

In **Layers**, choose a part of the weekly chart, or click it directly on the **Canvas**. Both update **Properties**. Expand **Day bars** or **Day labels** to edit a single day. Group defaults apply to days without overrides. The reset arrow next to a custom value restores its group default. Select **Total** to change just the metric font size. Use **Run** to hide the editor, then **Edit** to restore the previous selection.

Choose **Weekly chart** and **Padding**, then drag the slider to 12. The chart updates immediately. Change several days or properties, then use **Save** or **⌘S** on Mac to write the whole chart to `Tempo/App.cs` under the Studio profile. Studio restores this copy at launch. **Time** uses the original chart data. **Undo** restores the previous source. **Redo** restores the change until the next edit. Use the toolbar to switch between 390 and 430 logical points or fit the canvas. Closing Studio discards the changes.

**Inspect** takes a read-only snapshot of Studio itself through the same [preview endpoint](../../docs/preview-inspection.md) used by MCP. Select a row to view parent-local geometry and style. Option-click a view in the target and refresh to jump to it. To inspect a different authenticated preview on another target, supply its absolute project path and matching inspection label.

The demo is limited to the bundled Tempo chart and ten integer literals. Studio never runs the saved code. For the marked weekly chart, **Edit chart padding** rechecks the live session, revision, selection and layout literals. External previews must have exactly one App.cs matching the embedded fixture. This opens the in-memory Tempo document only. No path received from the inspector is opened.

Run the document tests with `dotnet run --project tests/DotNative.Studio.Tests -c Release`.

## Standalone desktop builds

Use **Actions → Studio desktop → Run workflow** on `main` for all three packages. The default run only uploads build artifacts. With **Create a draft Studio prerelease** checked, a successful matrix also stages a separate GitHub prerelease with SHA-256 checksums. Review signing and installation before publishing the draft. This workflow does not publish SDK packages.

| Host | Archive | Launch after extracting |
| --- | --- | --- |
| macOS 13+, Apple Silicon | `DotNative.Studio-osx-arm64.zip` | Open `DotNative.Studio.app`. The build has an ad-hoc signature and is not notarized. |
| Windows x64 | `DotNative.Studio-win-x64.zip` | Run `DotNative.Studio.exe` from the extracted directory. The executable is unsigned. |
| Linux x64 | `DotNative.Studio-linux-x64.tar.gz` | Run `./DotNative.Studio` inside the extracted directory. Requires GTK 4.8+, ICU and libraries compatible with Ubuntu 24.04. |

Keep the whole application directory together. The packages include the static project editor and the Tempo demo. The app can open without a checkout or a separate MCP process.

To build locally on the corresponding OS with the [repository toolchains](../../CONTRIBUTING.md), run one command from the repository root.

```sh
dotnet run -c Release --project tools/DotNative.Cli -- publish mac --project tools/DotNative.Studio --bundle --output dist
dotnet run -c Release --project tools/DotNative.Cli -- publish windows --project tools/DotNative.Studio --output dist
dotnet run -c Release --project tools/DotNative.Cli -- publish linux --project tools/DotNative.Studio --output dist
```

### Connect the packaged app to MCP

The matching CLI runs the MCP server over stdio. The editor listens on a local pipe only when configured. In a trusted checkout, build the CLI first, generate a fresh shared key, then launch the app and MCP client from the same environment. This example uses macOS.

```sh
dotnet build tools/DotNative.Cli -c Release
export DOTNATIVE_STUDIO_PROJECT="$PWD/tools/DotNative.Studio"
export DOTNATIVE_STUDIO_KEY="$(openssl rand -hex 32)"
dist/DotNative.Studio.app/Contents/MacOS/DotNative.Studio &
# Choose a theme on first launch and wait for the Tempo chart.
python3 tests/native/studio-smoke.py dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll mcp --project "$DOTNATIVE_STUDIO_PROJECT"
unset DOTNATIVE_STUDIO_KEY DOTNATIVE_STUDIO_PROJECT
```

On Windows or Linux, substitute the executable in the table. Set both variables in the child process environment before startup. Use the same absolute project path for the app and the CLI. The path scopes the connection and selects the inspection target. Editing still affects only the embedded Tempo chart. Set `DOTNATIVE_STUDIO_PROFILE` to an absolute directory to isolate theme preferences for a test run.

## Review MCP edits

Only enable edits in an isolated, trusted development session. Generate a fresh key for Studio and its MCP client. Use the same shell for both processes, keep the key out of project files and logs, and do not pass this environment to other builds. The CLI and its child processes inherit the key.

```sh
export DOTNATIVE_STUDIO_KEY="$(openssl rand -hex 32)"
dotnet build tools/DotNative.Cli -c Release
cli=tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll
dotnet "$cli" run mac --hot-reload --project tools/DotNative.Studio &
# Once the preview displays the chart, run the interactive test
python3 tests/native/studio-smoke.py dotnet "$cli" mcp --project tools/DotNative.Studio
unset DOTNATIVE_STUDIO_KEY
fg
```

Stop the foreground preview with Ctrl+C. An MCP client can instead launch the same CLI with `mcp --project tools/DotNative.Studio` using the shared environment. Omit the key to disable all three editor tools. Native preview inspection has its own opt-in.

1. Read `studio_document` to get the session, version, selected property, value and line in the current in-memory Tempo source.
2. Pass the session, version, property and a different integer value within the property range to `propose_edit`. Studio shows the exact one-line diff. Review it and click **Approve in memory** or **Cancel**.
3. Within two minutes of proposal creation, call `apply_edit` with the same session, version and proposalId. Approval is single use. Changing the property, entering inspection, undoing, editing locally or restarting invalidates it. On connection loss read the document again before retrying.

The local pipe restricts access to the current user and authenticates each request and reply with a project-specific key and fresh challenges. Messages are bounded to 8 KiB. This does not isolate untrusted code running in the same environment. The tools cannot execute code, save files or switch to another project.

At 930 logical points or wider the editor shows all three panes side by side. In the wide editor, drag either divider to resize a pane. The macOS **Edit** menu includes Undo (Command-Z). **View** includes outline sizing (Command-Option-[ or ]), inspector sizing (Command-Option-minus or equals), and Reset Panes (Command-Option-0). Use Command on macOS or Ctrl on Windows and Linux with N for New Project, O for Open Project, Shift+O for Open Folder and S for Save.

## Live FNI and Flow

Open **Files → Open** with the absolute path to `Samples/FaliNamIgrac`. Under **Animations**, open `Features/GameEditor/GameSavedPopup.cs`, then select **Live** and **Play**. Drag the timeline or edit easing while paused. **Curve** returns to the draggable graph. The bundled Skia process renders the shipped FNI screens with local test data at 375 × 812. It never builds or runs the selected project. The timeline applies unsaved timing and easing changes. Other source changes require rebuilding the helper.

Under **Flow**, select a file and an action on the left, then choose a destination on the right. Use **Review → Save file** to apply changes. **Undo** and **Redo** share the design history.

- In `Routes.cs`, choose **GameSavedPopup** or **Close editor** after a successful save. The refresh call stays in place. Replay simulates the destination without submitting a game.
- In `LandingScreen.cs`, retarget the existing login and registration buttons. Direct `NavigateAuth` links in the supported auth screens use enum destinations. Check the session prerequisites of the chosen destination.
- In `Samples/WidgetSamples/Screens/HomeScreen.cs`, switch supported typed Navigator calls between **Push** and **Popup**. The destination list comes from calls in the same class. Studio preserves the existing title. Calls with custom arguments, options or consumed results require manual editing.

You can also assign a destination to an empty button handler such as `new Button("Shop", () => {})` in a class with a primary Navigator parameter and known typed destinations. Replay is a fixed 600 ms illustration for supported FNI destinations. Use the animation editor for source timing. Building a Studio package locally requires the Release CLI, Rust and the pinned FNI plugins. Run `bash tools/DotNative.FniPreview/package.sh osx-arm64 dist` after publishing Studio to dist, substituting the matching host RID for Windows or Linux.

## Canvas and timeline

Mode tabs reflect the selected source file. **Flow** shows the selected action, its source and up to two destination cards per page. Click a card or drag the blue output port to change the connection. On hosts with pan and pinch support you can move and zoom the canvas. Use **+**, **−** and **Fit** for precise zoom and reset. **Preview** simulates the selected transition. Tap the source or event button to advance and tap **Back** to return. These frames use offline data. The simulator never submits the form.

**Animate** shows the timeline across the bottom. In an AnimationController track, scrub and choose **Add key**, then adjust the value slider. At either endpoint the button selects or inserts the midpoint. Select a diamond on the ruler to edit or remove its key. The inspector applies one curve to every segment. Studio writes up to 32 ordered interior (time, value) tuples using the new DotNative runtime API `Easings.Keyframes`. Both axes are normalized to 0–1. A project using an older runtime must upgrade before compiling that call. Single curves stay compatible with the existing syntax.

### Live code

Open **Code** beside App.cs or in the project toolbar. AppKit and WinUI show a multiline buffer. GTK uses a multiline TextView with the RC6 GTK update. Each valid edit refreshes the static preview. Tempo exposes the selected method and accepts numeric chart styles, including day overrides. Project files expose the full C# buffer. Only supported controls and literal styles are rendered. No project code runs and Roslyn checks syntax only. **Done** keeps edits in memory. **Save** writes to disk. The project review screen is optional.
