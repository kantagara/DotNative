# Inspect a local preview

Use matching CLI, managed host and native renderer builds from this branch. Run a trusted app in one terminal. Starting the preview builds and runs project code.

```sh
DOTNATIVE_INSPECT=counter dotnet run --project tools/DotNative.Cli -- run mac --hot-reload --project Samples/Counter
```

After the first displayed frame, start the stdio server from the same checkout with the same project path and environment label.

```sh
dotnet build tools/DotNative.Cli -c Release
DOTNATIVE_INSPECT=counter dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll mcp --project Samples/Counter
```

For an independent check, prefix the second command's `dotnet` with `python3 tests/native/inspect-smoke.py`. Keep the preview still while testing.

- `list_previews` reports at most the one selected endpoint. Use a different label for each concurrent preview. Without the environment variable the server registers only the three project and device tools.
- `inspect_tree` starts at offset zero. Pass the returned sessionId and revision with nextOffset as offset to continue. Each page contains up to 100 nodes. The host rejects snapshots above 8192 nodes or 4 MiB.
- `inspect_node` requires the sessionId, revision and nodeId. Fetch a fresh tree if the selection expired. Bounds describe parent-local layout before scrolling, clipping and transforms. They cannot be used for screen hit testing.

The label selects a same-user named pipe scoped to an absolute project path. It is not a password. Other processes running as your OS user can access or impersonate this endpoint. Use a trusted local account. The host opens the pipe only for authenticated preview connections. App text, keys and input values are excluded. Type names and geometry are visible. This is a read-only diagnostic snapshot and does not convey build errors. Explicit source markers include file names, members and lines.

## Pick a native view on Windows

In an authenticated WinUI preview with inspection enabled, hold Ctrl+Shift
before clicking. A transparent input layer intercepts the click and the
renderer outlines the nearest mounted wrapper under the pointer. Release
the modifiers to interact with the app. Escape clears the selection.
An older WinUI bridge without the optional inspection export cannot pick.

To run the regression check in an interactive Windows session, build the CLI
in Release. Set `$env:DOTNATIVE_INSPECT = "counter"` in both PowerShell
terminals at the repository root. In the first terminal, run:

```powershell
dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll run windows --hot-reload --project Samples/Counter
```

Leave the counter at zero. In the second terminal run
`tests/native/winui-inspection.ps1 -OutputDirectory artifacts/winui-pick`.
The test takes control of the pointer and keyboard, checks the selected
button through MCP, clears it with Escape and verifies a normal click.
It saves preview screenshots and MCP results in the output directory.

## Pick a native view on Linux

Run an authenticated GTK preview with the same inspection label as the
client. Hold Ctrl+Shift while clicking to select the innermost mounted
DotNative surface. GTK hit testing accounts for scrolling and clipping.
Press Escape to remove the blue outline. Use **Refresh** in Studio or
`get_selection` in MCP to read the selected node. This is available only
in the development renderer.

## Pick a native view on macOS

Hold Option while clicking in an inspected preview. AppKit resolves the frontmost hit and Studio outlines its nearest mounted DotNative wrapper. The gesture consumes the primary click and drag. Release Option to interact normally. Escape clears the outline. The outline follows the native view as it scrolls.

Use **Inspect** or **Refresh** in Studio to jump to the picked row. The MCP tool `get_selection` reports the current snapshot metadata and an optional node. A missing pick is normal after removal, on an unsupported platform or before the first selection. This refers to the native window, independently of any Studio outline selection.

For a manual regression check, Option-click **Time** in the Studio demo. The chart should stay at 34 km. Run the smoke test above with `EXPECT_PICK=Button`, then press Escape and repeat with `EXPECT_PICK=none`. A normal click should now display 191 minutes. Use the Studio project path and label for both calls.

## Identify a C# construction site

Add a marker at a useful point in a component’s fluent chain. For example, put this in a component that returns a stack.

```csharp
return new VStack(new Text("Weekly distance"))
#if DOTNATIVE_REMOTE_PREVIEW
    .TrackSource()
#endif
    .Padding(22);
```

The marker survives style copies. Studio and MCP report the caller's file name, member and one-based marker line on that node. Use **Select parent** to walk from a child to a marked container. No source code or directories are transmitted. The C# compiler can embed the original caller path at the call site, so keep the preview guard for release builds.

A marker is a navigation hint. It can repeat for rows, partial classes or identically named files. It does not authorize a file read or identify the expression responsible for a computed style. Unmarked nodes have no source location.
