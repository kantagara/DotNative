# Run an Android application on its own thread

By default the whole application runs on the Android main thread: your C# code, the layout and the native views.
An application with frequent updates, for example a chat that receives messages while the user scrolls, can move the
C# code and the layout to a thread of their own. The main thread then only shows the result and stays free for touch
and scrolling.

Add one setting to `Platform/Android/app/src/main/AndroidManifest.xml`:

```xml
<application ...>
    <meta-data android:name="com.dotnative.appThread" android:value="true" />
    ...
</application>
```

Nothing changes in portable C# code. Components, state, events, `await` in handlers and plugin calls work as before.
iOS and the desktop systems do not have this setting.

Available from 0.1.0-rc.7.

## When it helps

The [Cove demo](cove.md) shows a scripted conversation. The measurements below come from a separate workload.

Start with the default. The setting helps when your own C# code or the layout of a screen regularly takes longer than one
frame while the user scrolls. Measure your application in both modes before you keep it.

A chat of 10,000 messages that receives 100 changes per second, on a Redmi A3, a slow phone with a 60 Hz screen. Runs of one
minute, the same application in both rows:

| | Frames missed, new messages | Frames missed, scrolling | CPU time, new messages | Memory after |
| --- | ---: | ---: | ---: | ---: |
| Main thread only (default) | 4.3 to 4.4% | 0.5% | 76 s | 93 to 94 MiB |
| `appThread` | 4.9 to 5.2% | 0% | 88 s | 94 to 96 MiB |

Here the thread keeps scrolling free of missed frames, but handing every result over costs about 15% more CPU time. The time
to the first usable screen is the same (about 0.69 s). An application that updates rarely gains nothing.

## What to know before you turn it on

- **Android APIs called from C#.** Your C# code no longer runs on the main thread. Code that calls Android views or other
  main-thread APIs directly, without a plugin, must keep the default.
- **Plugins.** Calls to a plugin still run on the main thread, and a synchronous `[NativeCallback]` from there runs on the
  application's thread. The calling thread waits for the result and meanwhile serves calls in the other direction. A
  synchronous callback from Kotlin therefore holds up the main thread until C# is free. Prefer `Task` for callbacks.
- **Fast updates.** While one result waits to be shown, no further frame is prepared. Your state changes are kept and
  shown together with the next one.
- **First screen.** Android keeps the launch screen until the first content is ready, for one second at most.
- **Runner files.** A project with an older `Platform/Android` folder needs all files of `com/dotnative/runtime` from the
  current template. Earlier versions ignore the setting.
