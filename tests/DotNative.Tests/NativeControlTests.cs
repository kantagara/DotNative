using System.Buffers.Binary;
using System.Text;
using DotNative;

internal static class NativeControlTests
{
    // Shared with native/core/src/native_controls.rs (managed_golden_batch_is_accepted):
    // the Rust engine parses exactly these managed-written bytes.
    internal const string Golden =
        "444E545603001000B4010000100000000105000000010000000101050000000200000012010500000003000000130105000000040000001404140000"
        + "00010000000300000002000000030000000400000005040000000100000041270000000200000001000000000200000006000000436F6C6F75720300"
        + "000052656405000000477265656E421F0000000300000000000100C000995C0ADC080000976E9309DC08000000000000000043260000000400000001"
        + "000000011500000068747470733A2F2F6578616D706C652E636F6D2F610000000044290000000400000001020000000B0000006578616D706C652E63"
        + "6F6D0D0000002A2E6578616D706C652E636F6D460C0000000400000004000000686F737445200000000400000007000000140000006A736F6E28646F"
        + "63756D656E742E7469746C6529491D00000004000000041400000068747470733A2F2F6578616D706C652E6F72672F473E0000000900000001000200"
        + "0000050000005469746C650600000020446F756E210000000000000000020000000205000000446C6574650106000000436F6E63656C480400000009"
        + "00000007080000000000A0430000F043";

    public static void Run()
    {
        Wire();
        Pickers();
        Dates();
        Web();
        DialogFlow();
        DialogRecovery();
    }

    private static void Wire()
    {
        var b = new CommandBuffer(16);
        b.Create(1, NodeKind.VStack);
        b.Create(2, NodeKind.Picker);
        b.Create(3, NodeKind.DatePicker);
        b.Create(4, NodeKind.WebView);
        b.SetChildren(1, [2, 3, 4]);
        b.SetRoot(1);
        b.SetPicker(2, new Picker(["Red", "Green"], 1, _ => { }) { Placeholder = "Colour" });
        b.SetDatePicker(
            3,
            DatePicker.ForDate(
                new DateOnly(2024, 1, 1),
                _ => { },
                minimum: new DateOnly(2023, 12, 31)
            )
        );
        var web = new WebView(new Uri("https://example.com/a"))
        {
            AllowedHosts = ["example.com", "*.example.com"],
        };
        b.SetWebSource(4, 1, web);
        b.SetWebPolicy(4, web);
        b.SetWebBridge(4, "host");
        b.EvaluateScript(4, 7, "json(document.title)");
        b.WebCommand(4, 4, "https://example.org/");
        b.ShowDialog(
            9,
            new DialogRequest
            {
                Style = DialogStyle.ActionSheet,
                Title = "Title",
                Message = " Doun!",
                Buttons =
                [
                    new("Dlete", DialogButtonRole.Destructive),
                    new("Concel", DialogButtonRole.Cancel),
                ],
            },
            2
        );
        b.DismissDialog(9);
        b.SetViewport(320, 480);
        var hex = Convert.ToHexString(b.WrittenSpan);
        if (hex != Golden)
            throw new Exception($"Native control golden batch changed:\n{hex}");

        Throws<ArgumentOutOfRangeException>(() => b.Create(1, (NodeKind)21));
        Throws<ArgumentOutOfRangeException>(() => new Picker(["a"], 1, _ => { }));
        Throws<ArgumentOutOfRangeException>(() => new Picker(["a"], -2, _ => { }));
        Throws<ArgumentNullException>(() => new Picker([null!], 0, _ => { }));
        Throws<ArgumentException>(() => new WebView(new Uri("file:///etc/passwd")));
        Throws<ArgumentOutOfRangeException>(() =>
            DatePicker.ForTime(new(10, 0), _ => { }, new TimeOnly(12, 0), new TimeOnly(11, 0))
        );
        // Values outside the range are clamped like the native controls show them.
        Check(
            DatePicker.ForTime(new(9, 0), _ => { }, new TimeOnly(10, 0)).TimeValue
                == new TimeOnly(10, 0)
        );
    }

    private static (RenderHost Host, Dispatcher Dispatcher, Recorder Native) Mount(
        Func<Element> build
    )
    {
        var dispatcher = new Dispatcher();
        var native = new Recorder();
        var host = new RenderHost(new Factory(build), dispatcher, native);
        host.RenderNow();
        return (host, dispatcher, native);
    }

    private static void Pickers()
    {
        var selected = new State<int>(-1);
        var changes = new List<int>();
        bool enabled = true;
        var (host, dispatcher, native) = Mount(() =>
            new Picker(
                ["Small", "Large"],
                selected.Value,
                index =>
                {
                    changes.Add(index);
                    selected.Value = index;
                }
            )
            {
                Placeholder = "Size",
            }.Enabled(enabled)
        );
        using (host)
        {
            uint id = native.Created(18);
            var options = native.Last(65);
            Check(
                U32(options) == id
                    && BinaryPrimitives.ReadInt32LittleEndian(options.AsSpan(4)) == -1
            );
            Check(
                options[8] == 0 && U32(options.AsSpan(9)) == 2 && Text(options.AsSpan(13)) == "Size"
            );

            host.DispatchInput(id, NativeEventKind.ValueChanged, 1, "");
            host.DispatchInput(id, NativeEventKind.ValueChanged, 2, "");
            host.DispatchInput(id, NativeEventKind.ValueChanged, 0.5f, "");
            Check(changes.SequenceEqual([1]));
            dispatcher.Drain();
            Check(BinaryPrimitives.ReadInt32LittleEndian(native.Last(65).AsSpan(4)) == 1);
            int before = native.Count(65);
            host.RenderNow();
            Check(native.Count(65) == before);
            // Re-reporting the current selection is not a change.
            host.DispatchInput(id, NativeEventKind.ValueChanged, 1, "");
            Check(changes.Count == 1);
            enabled = false;
            host.RenderNow();
            host.DispatchInput(id, NativeEventKind.ValueChanged, 0, "");
            Check(changes.Count == 1);
        }
    }

    private static void Dates()
    {
        var day = new State<DateOnly>(new DateOnly(2024, 1, 1));
        var minimum = new DateOnly(2023, 12, 31);
        var (host, dispatcher, native) = Mount(() =>
            new VStack(
                DatePicker.ForDate(day.Value, value => day.Value = value, minimum),
                DatePicker.ForTime(new TimeOnly(10, 15), _ => { }) with
                {
                    Presentation = DatePickerStyle.Wheels,
                },
                DatePicker.ForDateTime(
                    new DateTimeOffset(2024, 1, 1, 12, 0, 0, TimeSpan.FromHours(2)),
                    _ => { }
                )
            )
        );
        using (host)
        {
            var records = native.All(66);
            Check(records.Count == 3);
            var date = records[0];
            uint id = U32(date);
            Check(date[4] == 0 && date[5] == 0 && date[6] == 1);
            long ticks = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;
            Check(BinaryPrimitives.ReadInt64LittleEndian(date.AsSpan(7)) == ticks);
            Check(
                BinaryPrimitives.ReadInt64LittleEndian(date.AsSpan(15))
                    == ticks - TimeSpan.TicksPerDay
            );
            Check(
                records[1][4] == 1
                    && records[1][5] == 2
                    && BinaryPrimitives.ReadInt64LittleEndian(records[1].AsSpan(7)) == 615
            );
            Check(
                records[2][4] == 2
                    && BinaryPrimitives.ReadInt64LittleEndian(records[2].AsSpan(7))
                        == new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc).Ticks
            );

            // Native reports are normalized to whole days and clamped to the range.
            host.DispatchInput(
                id,
                NativeEventKind.DateChanged,
                0,
                (ticks + TimeSpan.TicksPerDay + 5).ToString()
            );
            Check(day.Value == new DateOnly(2024, 1, 2));
            host.DispatchInput(id, NativeEventKind.DateChanged, 0, "0");
            Check(day.Value == minimum);
            foreach (var invalid in new[] { "abc", "-1", "", "99999999999999999999", " 5" })
                host.DispatchInput(id, NativeEventKind.DateChanged, 0, invalid);
            Check(day.Value == minimum);
            dispatcher.Drain();
            Check(
                BinaryPrimitives.ReadInt64LittleEndian(native.Last(66).AsSpan(7))
                    == ticks - TimeSpan.TicksPerDay
            );

            TimeOnly? time = null;
            var timePicker = DatePicker.ForTime(new(1, 0), value => time = value);
            Check(timePicker.Accept("1439") == 1439 && timePicker.Accept("1440") is null);
            timePicker.Changed(timePicker.Accept("615")!.Value);
            Check(time == new TimeOnly(10, 15));
            DateTimeOffset? instant = null;
            var instantPicker = DatePicker.ForDateTime(
                DateTimeOffset.UnixEpoch,
                value => instant = value
            );
            instantPicker.Changed(instantPicker.Accept("638396640000000001")!.Value);
            Check(instant == new DateTimeOffset(638396640000000001, TimeSpan.Zero));
        }
    }

    private static void Web()
    {
        var url = new State<Uri>(new Uri("https://example.com/a"));
        var controller = new WebViewController { ScriptTimeout = TimeSpan.FromSeconds(10) };
        var messages = new List<string>();
        var started = new List<Uri>();
        WebNavigationError? failure = null;
        bool present = true;
        bool duplicate = false;
        var (host, dispatcher, native) = Mount(() =>
            present
                ? new VStack(
                    new WebView(url.Value)
                    {
                        Controller = controller,
                        AllowedHosts = ["example.com"],
                        OnMessage = messages.Add,
                        OnNavigationStarted = started.Add,
                        OnNavigationFailed = error => failure = error,
                        OnNavigationBlocked = blocked => blocked.Host == "partner.test",
                    },
                    duplicate ? new WebView(url.Value) { Controller = controller } : new VStack()
                )
                : new VStack()
        );
        using (host)
        {
            uint id = native.Created(20);
            var source = native.Last(67);
            Check(
                U32(source) == id
                    && source[8] == 1
                    && Text(source.AsSpan(9)) == "https://example.com/a"
            );
            var policy = native.Last(68);
            Check(
                policy[4] == 1
                    && U32(policy.AsSpan(5)) == 1
                    && Text(policy.AsSpan(9)) == "example.com"
            );
            Check(Text(native.Last(70).AsSpan(4)) == "dotnative");
            Check(controller.IsAttached);

            int sources = native.Count(67);
            host.RenderNow();
            Check(native.Count(67) == sources && native.Count(68) == 1 && native.Count(70) == 1);
            url.Value = new Uri("https://example.com/b");
            dispatcher.Drain();
            var next = native.Last(67);
            Check(
                U32(next.AsSpan(4)) > U32(source.AsSpan(4))
                    && Text(next.AsSpan(9)) == "https://example.com/b"
            );
            Check(native.Count(68) == 1);

            host.DispatchInput(id, NativeEventKind.WebMessage, 0, "hello");
            host.DispatchInput(
                id,
                NativeEventKind.WebNavigationStarted,
                0,
                "https://example.com/c"
            );
            host.DispatchInput(id, NativeEventKind.WebNavigationStarted, 0, "not a url");
            host.DispatchInput(
                id,
                NativeEventKind.WebNavigationFailed,
                -1009,
                "https://example.com/c\nOffline"
            );
            Check(messages.SequenceEqual(["hello"]) && started.Count == 1);
            Check(failure == new WebNavigationError("https://example.com/c", -1009, "Offline"));

            host.DispatchInput(id, NativeEventKind.WebNavigationBlocked, 0, "https://evil.test/");
            Check(native.Count(73) == 0);
            host.DispatchInput(
                id,
                NativeEventKind.WebNavigationBlocked,
                0,
                "https://partner.test/x"
            );
            var approved = native.Last(73);
            Check(
                U32(approved) == id
                    && approved[4] == 4
                    && Text(approved.AsSpan(5)) == "https://partner.test/x"
            );
            controller.GoBack();
            Check(native.Last(73)[4] == 0);

            var ok = controller.EvaluateJavaScriptAsync("document.title");
            var evaluation = native.Last(69);
            uint request = U32(evaluation.AsSpan(4));
            Check(U32(evaluation) == id && Text(evaluation.AsSpan(8)) == "document.title");
            var failing = controller.EvaluateJavaScriptAsync("throw 1");
            uint failingRequest = U32(native.Last(69).AsSpan(4));
            host.DispatchInput(id, NativeEventKind.WebScriptResult, 0, $"{request}:\"Docs\"");
            host.DispatchInput(id, NativeEventKind.WebScriptResult, 1, $"{failingRequest}:boom");
            host.DispatchInput(id, NativeEventKind.WebScriptResult, 0, "garbage");
            Check(ok.Wait(1000) && ok.Result == "\"Docs\"");
            Check(Faulted<JavaScriptException>(failing));

            // A rejected evaluation batch faults only that task.
            native.RejectOpcode = 69;
            Check(Faulted<NativeEngineException>(controller.EvaluateJavaScriptAsync("1")));
            native.RejectOpcode = 0;

            duplicate = true;
            Throws<InvalidOperationException>(host.RenderNow);
            duplicate = false;

            var orphan = controller.EvaluateJavaScriptAsync("1");
            present = false;
            host.RenderNow();
            Check(Faulted<InvalidOperationException>(orphan));
            Check(!controller.IsAttached);
            Throws<InvalidOperationException>(() => controller.Reload());

            Throws<ArgumentException>(() =>
            {
                present = true;
                var bad = new WebView(url.Value) { AllowedHosts = ["Example.com"] };
                bad.Validate();
            });
        }
    }

    internal static void WebHtmlBridge()
    {
        var html = "<p>hi</p>";
        Action<string> handler = _ => { };
        var https = new Uri("https://app.local/");
        var url = new Uri("https://example.com/");

        // Either order of configuration: validation sees the finished node.
        var plain = WebView.FromHtml(html);
        Throws<ArgumentException>(() => (plain with { OnMessage = handler }).Validate());
        Throws<ArgumentException>(() =>
            (plain with { OnMessage = handler, AllowedHosts = ["app.local"] }).Validate()
        );
        Throws<ArgumentException>(() =>
            (plain with { AllowedHosts = ["app.local"], OnMessage = handler }).Validate()
        );
        try
        {
            (plain with { OnMessage = handler }).Validate();
            Check(false);
        }
        catch (ArgumentException e)
        {
            Check(
                e.Message.Contains("requires an http(s) base URL")
                    && e.Message.Contains("https://app.local/")
            );
        }

        // The check also runs when the node is mounted.
        Throws<ArgumentException>(() => Mount(() => plain with { OnMessage = handler }));

        (WebView.FromHtml(html, https) with { OnMessage = handler }).Validate();
        plain.Validate();
        (plain with { AllowedHosts = ["app.local"] }).Validate();
        new WebView(url) { OnMessage = handler }.Validate();
        var (host, _, _) = Mount(() => new WebView(url) { OnMessage = handler });
        host.Dispose();
    }

    private static void DialogFlow()
    {
        var (host, dispatcher, native) = Mount(() =>
            new VStack(new Button("Share", () => { }).WithKey("share"))
        );
        using (host)
        {
            var timeout = Dialogs.PresentationTimeout;
            try
            {
                Dialogs.PresentationTimeout = TimeSpan.FromSeconds(30);
                var confirm = Dialogs.Confirm(
                    "Delete?",
                    "Gone forever",
                    accept: "Delete",
                    destructive: true
                );
                var show = native.Last(71);
                uint request = U32(show);
                Check(show[4] == 0 && show[5] == 0 && U32(show.AsSpan(6)) == 0);
                host.DispatchInput(request, NativeEventKind.DialogResult, -2, "");
                Check(!confirm.IsCompleted);
                host.DispatchInput(request, NativeEventKind.DialogResult, 1, "");
                Check(confirm.Wait(1000) && confirm.Result);

                var prompt = Dialogs.Prompt("Rename", initialText: "Ada", secure: true);
                var promptRecord = native.Last(71);
                Check(promptRecord[5] == 3);
                host.DispatchInput(U32(promptRecord), NativeEventKind.DialogResult, 1, "Grace");
                Check(prompt.Wait(1000) && prompt.Result == "Grace");

                var cancelledPrompt = Dialogs.Prompt("Rename");
                host.DispatchInput(U32(native.Last(71)), NativeEventKind.DialogResult, -1, "typed");
                Check(cancelledPrompt.Wait(1000) && cancelledPrompt.Result is null);

                var sheet = Dialogs.ActionSheet(
                    "Share",
                    null,
                    [new("Copy"), new("Cancel", DialogButtonRole.Cancel)],
                    anchorKey: "share"
                );
                var sheetRecord = native.Last(71);
                Check(sheetRecord[4] == 1 && U32(sheetRecord.AsSpan(6)) == native.Created(3));
                host.DispatchInput(U32(sheetRecord), NativeEventKind.DialogResult, 0, "");
                Check(sheet.Wait(1000) && sheet.Result?.Label == "Copy");

                // Dismissal maps to the cancel button.
                var cancelSheet = Dialogs.Show(
                    new DialogRequest
                    {
                        Style = DialogStyle.ActionSheet,
                        Buttons = [new("Copy"), new("Cancel", DialogButtonRole.Cancel)],
                    }
                );
                host.DispatchInput(U32(native.Last(71)), NativeEventKind.DialogResult, -1, "");
                Check(
                    cancelSheet.Wait(1000)
                        && cancelSheet.Result.ButtonIndex == 1
                        && cancelSheet.Result.IsCancelled
                );

                // Cancellation dismisses the native dialog.
                using var cancellation = new CancellationTokenSource();
                var cancelled = Dialogs.Alert("Hi", cancellation: cancellation.Token);
                uint cancelledRequest = U32(native.Last(71));
                cancellation.Cancel();
                dispatcher.Drain();
                Check(Cancelled(cancelled));
                Check(U32(native.Last(72)) == cancelledRequest);
                // A late native answer for a finished request is ignored.
                host.DispatchInput(cancelledRequest, NativeEventKind.DialogResult, 0, "");

                // A rejected dialog batch faults the call; the host stays usable.
                native.RejectOpcode = 71;
                Check(Faulted<NativeEngineException>(Dialogs.Alert("Rejected")));
                native.RejectOpcode = 0;
                host.RenderNow();

                Throws<ArgumentException>(() =>
                    Dialogs.Show(new DialogRequest { Buttons = [new(" ")] })
                );
                Throws<ArgumentException>(() =>
                    Dialogs.Show(
                        new DialogRequest { Style = DialogStyle.ActionSheet, HasTextInput = true }
                    )
                );
                Throws<ArgumentOutOfRangeException>(() =>
                    Dialogs.Show(
                        new DialogRequest
                        {
                            Buttons = Enumerable.Repeat(new DialogButton("x"), 9).ToArray(),
                        }
                    )
                );
            }
            finally
            {
                Dialogs.PresentationTimeout = timeout;
            }
        }
    }

    private static void DialogRecovery()
    {
        var timeout = Dialogs.PresentationTimeout;
        try
        {
            Dialogs.PresentationTimeout = TimeSpan.FromMilliseconds(30);
            var (host, dispatcher, native) = Mount(() => new VStack());
            Task<DialogResult> lost;
            Task<bool> presented;
            using (host)
            {
                // The platform never confirms: the caller recovers as cancelled.
                lost = Dialogs.Show(
                    new DialogRequest { Buttons = [new("OK"), new("No", DialogButtonRole.Cancel)] }
                );
                uint request = U32(native.Last(71));
                // A confirmed dialog may wait for the user beyond the timeout.
                presented = Dialogs.Confirm("Wait");
                uint waiting = U32(native.Last(71));
                host.DispatchInput(waiting, NativeEventKind.DialogResult, -2, "");
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!lost.IsCompleted && DateTime.UtcNow < deadline)
                {
                    Thread.Sleep(10);
                    dispatcher.Drain();
                }
                Check(lost.IsCompleted && lost.Result.ButtonIndex == 1 && lost.Result.IsCancelled);
                Check(native.All(72).Any(record => U32(record) == request));
                Thread.Sleep(60);
                dispatcher.Drain();
                Check(!presented.IsCompleted);
            }
            // Disposal resolves outstanding dialogs and clears the active host.
            Check(presented.Wait(1000) && !presented.Result);
            Check(Faulted<InvalidOperationException>(Dialogs.Alert("No host")));
        }
        finally
        {
            Dialogs.PresentationTimeout = timeout;
        }
    }

    private static uint U32(ReadOnlySpan<byte> bytes) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static string Text(ReadOnlySpan<byte> bytes) =>
        Encoding.UTF8.GetString(bytes.Slice(4, (int)U32(bytes)));

    private static bool Faulted<T>(Task task)
        where T : Exception
    {
        try
        {
            task.Wait(1000);
        }
        catch (AggregateException error) when (error.InnerException is T)
        {
            return true;
        }
        return false;
    }

    private static bool Cancelled(Task task)
    {
        try
        {
            task.Wait(1000);
        }
        catch (AggregateException error) when (error.InnerException is TaskCanceledException)
        {
            return true;
        }
        return false;
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Native control assertion failed.");
    }

    private static void Throws<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    // Records every command; optionally rejects a batch containing an opcode,
    // like the native engine's transactional rejection.
    private sealed class Recorder : ICommandTransport
    {
        private readonly List<(byte Op, byte[] Payload)> _commands = [];
        public byte RejectOpcode;

        public void Flush(ReadOnlySpan<byte> commands)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(commands[12..]);
            var batch = new List<(byte, byte[])>();
            int cursor = 16;
            for (uint i = 0; i < count; ++i)
            {
                byte op = commands[cursor];
                int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(commands[(cursor + 1)..]);
                batch.Add((op, commands.Slice(cursor + 5, length).ToArray()));
                cursor += 5 + length;
            }
            if (cursor != commands.Length)
                throw new Exception("Malformed batch");
            if (RejectOpcode != 0 && batch.Any(command => command.Item1 == RejectOpcode))
                throw new NativeEngineException("rejected", stateUnchanged: true);
            _commands.AddRange(batch);
        }

        public List<byte[]> All(byte op) =>
            _commands.Where(c => c.Op == op).Select(c => c.Payload).ToList();

        public byte[] Last(byte op) => All(op)[^1];

        public int Count(byte op) => _commands.Count(c => c.Op == op);

        public uint Created(byte kind) =>
            U32(_commands.Last(c => c.Op == 1 && c.Payload[4] == kind).Payload);
    }
}
