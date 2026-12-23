# Keep a chat list in place

In the [Cove recording](https://github.com/kantagara/DotNative/blob/02906d8/web/public/cove/redmi.mp4), someone scrolls back to a lighthouse illustration while new replies arrive. When they return to the bottom, the list follows new posts again.

The clip shows a native Android app running on a Redmi A3. It starts with 10,000 rows of repeated local history and adds eight scripted posts, one every 2.4 seconds. The participants and online status are simulated. The 16-second clip preserves the original speed and omits the system bars.

For the full screen with avatars, reactions and a composer, see [Build the Cove group chat](cove.md).

## Try the scrolling behavior

Use the .NET 10 SDK and the DotNative template from RC7 or later. Keep the template, managed library, Android host and native runtime on the same release. For an existing app, [update the Android host](platform-support.md#update-the-android-classes-of-an-existing-project) first.

Create a fresh project with the installed template.

```bash
dotnet new dotnative -n ChatList
cd ChatList
```

Replace `App.cs` with this smaller example. The button lets you decide exactly when each message arrives.

```csharp
using DotNative;

namespace ChatList;

public sealed class App : Component
{
    public static void Main() => DotNativeApplication.CreateBuilder().Build().Run<App>();

    private sealed record Message(int Id, string Body);

    private readonly List<Message> history = Enumerable.Range(1, 10_000)
        .Select(i => new Message(i, $"Post {i}"))
        .ToList();
    private readonly ListView<Message> chat;

    public App()
    {
        chat = new(history, post => new Text(post.Body).Padding(16, 10),
            post => post.Id.ToString())
        {
            FillAvailableHeight = true,
            KeepEndVisible = true,
            EndTolerance = 40,
        };
        chat.ScrollToEnd();
    }

    private void Receive()
    {
        int id = history.Count + 1;
        history.Add(new Message(id, $"Post {id}"));
        chat.SetItems(history);
    }

    public override Element Build() => new VStack(
        chat,
        new Button("Add reply", Receive)
    ).HeightPercent(100).Padding(16, 48, 16, 0);
}
```

On a Mac with the Android toolchain and a connected device, run the command for its Android userspace. Check `adb shell getprop ro.product.cpu.abilist` if you are unsure.

| Android device | Command |
| --- | --- |
| ARM64 | `dotnet run -r linux-bionic-arm64 -p:DisableUnsupportedError=true` |
| ARM32, including the tested Redmi A3 | `dotnet run -r linux-bionic-arm -p:DisableUnsupportedError=true` |

1. Tap **Add reply** at the bottom. Post 10001 should appear.
2. Scroll back several screens. Remember the first visible post, then tap **Add reply** again. The same post should stay in view.
3. Return to the bottom. Post 10002 should be there. Tap once more to check that following resumes.

Keep the list alive across renders and give each post a stable key. Calling `ScrollToEnd()` after every update would interrupt someone reading older posts. On Android and iOS, dragging away stops automatic following even within the 40 logical pixel tolerance. Desktop hosts correct the position in C# and can behave differently during rapid updates. See [virtual lists](virtual-lists.md).

## Read the benchmark separately

A separate test ran 100 changes per second for one minute per run on a 60 Hz Redmi A3. With the optional Android app thread, the scrolling test recorded 0% missed frames, compared with 0.5% by default. During incoming messages the app thread missed 4.9–5.2% of frames versus 4.3–4.4% by default, and used 88 versus 76 CPU seconds.

The demo uses the optional app thread. The example above keeps the default. [Compare both modes](android-app-thread.md#when-it-helps) on your own device before changing the setting.
