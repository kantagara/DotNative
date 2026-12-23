# Build the Cove group chat

Build the dark **#pixel-art** channel from the [Redmi A3 recording](https://dotnative.dev/cove/redmi.mp4). The [complete C# component](../Samples/Cove/App.cs) and [seven PNGs](https://github.com/kantagara/DotNative/tree/main/Samples/Cove/Art) reproduce the screen. The conversation runs locally, so you can try scrolling, sending a reply and reacting without a server.

![Cove Studio showing Mina’s sunset illustration, reactions and the message field](https://dotnative.dev/cove/chat.png)

## Run the finished screen

[Download the Cove project (ZIP)](https://dotnative.dev/cove/Cove.zip). It includes the C# source, artwork, project file and platform runners. Extract it in a fresh folder. You only need .NET 10 and the [toolchain for your target](https://docs.dotnative.dev/quickstart). No Git checkout or template installation is required.

Cove targets `0.1.0-rc.7`. Restore requires the matching packages on NuGet or a configured local RC7 feed.

On an Apple Silicon Mac, run these commands from the folder containing the download.

```bash
unzip Cove.zip
cd Cove
dotnet run -r osx-arm64
```

For Android, connect a device and run one of these commands from the extracted `Cove` folder.

| Android userspace | Command |
| --- | --- |
| ARM64 | `dotnet run -r linux-bionic-arm64 -p:DisableUnsupportedError=true` |
| ARM32, including the tested Redmi A3 | `dotnet run -r linux-bionic-arm -p:DisableUnsupportedError=true` |

The Android project uses portrait orientation, a dark system theme and the optional [app thread](android-app-thread.md) from the recording. To compare the default mode, remove the `com.dotnative.appThread` metadata entry from `Platform/Android/app/src/main/AndroidManifest.xml`.

## How the project loads the artwork

Open `Cove.csproj`. This item packages all seven PNGs in the application assembly. If you are adapting the screen for your own app, copy `Art/` alongside `App.cs` and keep the same logical names.

```xml
<ItemGroup>
  <EmbeddedResource Include="Art/*.png" LogicalName="Cove.Art.%(Filename)%(Extension)" />
</ItemGroup>
```

## Assemble the screen

Open `App.cs`. Start with `Build`, then follow the list into `Row`. The following excerpts explain the same file.

### 1. Give the middle of the screen to the list

The outer `VStack` fills the window. Its first child is a 60-unit header with the channel name and simulated presence. The last child is a 66-unit composer. Between them, a flexible container gets the remaining space.

```csharp
new VStack(list).Grow().Shrink().FlexBasis(0).MinHeight(0).BackgroundColor(Paper)
```

The parent reads `WindowInsets` from the build context. It reserves the top inset and uses `Math.Max(0, safe.Keyboard - safe.Bottom)` as bottom padding. Open the keyboard and check that you can still see the send button.

### 2. Separate a post from its place in history

A `Post` holds the author index, text and optional picture and reaction. For example, this line in `History` gives Mina the sunset image and twelve reactions.

```csharp
new(0, "found it. this one?", 1, "🔥", 12),
```

The app repeats a short conversation to seed 10,000 rows. Each occurrence gets its own `Entry` with a stable ID and a `State<bool>` called `Liked`. Repeated text would make a poor key. Using the entry ID also keeps a reaction on the right message when rows are recycled.

### 3. Draw the avatar and message together

`Art("friend0")` loads the embedded resource `Cove.Art.friend0.png`. The app creates its five avatar sources and two picture sources once. Each row selects one by index.

```csharp
return new HStack(
    new Image(avatars[p.Person]).Width(36).Height(36).CornerRadius(18),
    new VStack([.. body]).Spacing(2).Grow().Shrink().FlexBasis(0).MinWidth(0)
)
    .CrossAlignment(CrossAxisAlignment.Start)
    .Spacing(11)
    .Padding(15, 10, 15, 4);
```

The avatar stays at the top even for a tall attachment. The text column can shrink to wrap a long message. Its first line pairs the author's tint with a muted timestamp. For an attachment, the `Builder` reads the current viewport width, caps the picture at 280 and scales the height by `92 / 176` to preserve the lighthouse artwork.

To change the look, replace `Art/dusk.png` with your own 176:92 image and keep the filename. If the app fails in `Art`, check the file names, capitalization and `LogicalName` in the project.

### 4. Keep the reader's place when a reply arrives

The constructor creates one list for the lifetime of the component.

```csharp
list = new(rows, Row, entry => entry.Id.ToString())
{
    FillAvailableHeight = true,
    KeepEndVisible = true,
    EndTolerance = 40,
    Height = 620,
};
list.ScrollToEnd();
```

`Height` supplies an initial estimate. Once the native viewport reports its size, the list fills the available space. The initial jump opens the latest conversation. Further arrivals call `SetItems` and let the list decide whether to follow.

`Replay` waits 2.4 seconds between each of eight scripted posts. After the delay it uses `IUiDispatcher.Post` to update the list on the application thread. `Dispose` cancels the replay and the callback checks cancellation again before appending.

To practice anchoring without a timer, try the [button-driven list exercise](chat-scroll.md).

### 5. React and send

The reaction count adds one when the entry's `Liked` state is true. The tap handler changes only that entry.

```csharp
.OnTap(() => item.Liked.Value = !item.Liked.Value)
.Semantics(AccessibilityRole.Button, $"React {p.Emoji}")
```

The keyboard's Send action and the arrow both call `Send`. A local send deliberately jumps to the latest post so the author can see it.

```csharp
private void Send(string text)
{
    if (string.IsNullOrWhiteSpace(text))
        return;
    Append(new(4, text.Trim()));
    draft.Value = "";
    list.ScrollToEnd();
}
```

## Check your result

1. Tap the fire reaction under the sunset. The count should change from 12 to 13. Tap again to undo it.
2. Scroll back to the night illustration. Wait for two replies. On RC7 Android, the same message should stay in view.
3. Return to the bottom and send a message. It should appear under Sam's name and the input should clear.
4. Restart the process. The original conversation returns. No drafts, accounts or messages are persisted.

The [separate performance test](android-app-thread.md#when-it-helps) used 100 changes per second. The recording shows the scripted UI. For the other Cove example with a Rust core and a LAN server, see [Cove Live](../Samples/SharedCoreDemo/LIVE.md).
