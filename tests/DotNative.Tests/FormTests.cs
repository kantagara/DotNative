using DotNative;
using DotNative.Hosting;

internal static class FormTests
{
    public static void Run()
    {
        var dispatcher = new Dispatcher();
        var context = new DispatcherSynchronizationContext(dispatcher);
        context.Run(() => Verify(dispatcher));
    }

    private static void Verify(Dispatcher dispatcher)
    {
        using var form = new FormController();
        var name = new State<string>("");
        var checks = 0;
        var saves = 0;
        var validation = new TaskCompletionSource<string?>();
        var save = new TaskCompletionSource();
        CancellationToken validating = default;
        var field = form.Register(
            name,
            text => string.IsNullOrWhiteSpace(text) ? "Name required" : null,
            (_, token) =>
            {
                checks++;
                validating = token;
                return validation.Task;
            }
        );
        var other = form.Register(new State<string>(""), _ => "Other required");
        Task Save(CancellationToken token)
        {
            saves++;
            return save.Task;
        }
        Check(form.SubmitAsync(Save).Result == FormResult.Invalid);
        Check(field.Error == "Name required" && other.Error == "Other required");
        Check(field.Focus.Read().Requested && !other.Focus.Read().Requested);
        Check(!form.IsBusy && saves == 0 && checks == 0);
        other.IsEnabled = false;
        var model = new NativeModel();
        using var host = new RenderHost(
            new Factory(() =>
                new TextField(name)
                {
                    Focus = field.Focus,
                    Placeholder = form.IsBusy ? "Busy" : "Ready",
                }
            ),
            dispatcher,
            model
        );
        host.RenderNow();
        var id = model.Nodes.Single().Key;
        var editor = new TextField(name);
        editor.OnChanged("Ada");
        dispatcher.Drain();
        Check(model.Nodes[id].Text == "Ada");
        Check(field.Error is null && other.Error is null);

        var stale = form.SubmitAsync(Save);
        Check(form.IsBusy && checks == 1 && !stale.IsCompleted);
        Check(form.SubmitAsync(Save).Result == FormResult.Busy);
        editor.OnChanged("Ada L");
        Check(validating.IsCancellationRequested);
        validation.SetResult("stale");
        dispatcher.Drain();
        Check(stale.Result == FormResult.Canceled && field.Error is null && saves == 0);

        validation = new();
        validation.SetResult(null);
        Task<FormResult>? submission = null;
        Task<FormResult>? tap = null;
        var submitEditor = new TextField(name)
        {
            OnSubmitted = text =>
            {
                name.Value = text;
                submission = form.SubmitAsync(Save);
            },
        };
        var submitButton = new Button("Save", () => tap = form.SubmitAsync(Save));
        submitEditor.OnSubmitted!("Ada L");
        Check(form.IsBusy && saves == 1);
        submitButton.OnClick();
        Check(tap?.Result == FormResult.Busy && saves == 1);
        save.SetResult();
        dispatcher.Drain();
        Check(submission?.Result == FormResult.Submitted && !form.IsBusy);
        Check(form.ValidateAsync().Result == FormResult.Valid);
        try
        {
            form.SubmitAsync(_ => Task.FromException(new IOException("save")))
                .GetAwaiter()
                .GetResult();
            throw new Exception("Lost save failure");
        }
        catch (IOException) { }
        Check(!form.IsBusy && name.Value == "Ada L");
        save = new();
        var canceled = form.SubmitAsync(Save);
        form.Cancel();
        save.SetResult();
        dispatcher.Drain();
        Check(canceled.Result == FormResult.Canceled && !form.IsBusy);
        form.Reset();
        Check(name.Value == "");
        field.Dispose();
        Check(form.ValidateAsync().Result == FormResult.Valid);
        other.IsEnabled = true;
        Check(form.ValidateAsync().Result == FormResult.Invalid);
        other.Dispose();

        validation = new();
        form.Register(
            name,
            validateAsync: (_, token) =>
            {
                validating = token;
                return validation.Task;
            }
        );
        var late = form.SubmitAsync(Save);
        form.Dispose();
        Check(validating.IsCancellationRequested);
        validation.SetResult(null);
        dispatcher.Drain();
        Check(late.Result == FormResult.Canceled && saves == 2);
    }

    private static void Check(bool ok)
    {
        if (!ok)
            throw new Exception("Form assertion failed.");
    }
}
