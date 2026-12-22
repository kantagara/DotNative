namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> closing = new(false);
    private readonly State<string> closeError = new("");
    private TaskCompletionSource<bool>? closeDecision;

    public override DesktopWindowOptions BuildWindow() =>
        new("DotNative Studio") { CanCloseAsync = ConfirmCloseAsync };

    internal Task<bool> ConfirmCloseAsync(CancellationToken stopping)
    {
        if (closeDecision != null)
            return closeDecision.Task;
        if (!Coding && sourceFile?.Design.Dirty != true && !TempoDirty)
            return Task.FromResult(true);
        StopLive();
        playback?.Stop();
        closeError.Value = "";
        closing.Value = true;
        closeDecision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return closeDecision.Task.WaitAsync(stopping);
    }

    internal void ResolveClose(bool? save)
    {
        if (closeDecision == null)
            return;
        try
        {
            if (save == true)
            {
                if (Coding)
                {
                    CloseCode(true);
                    if (Coding)
                    {
                        closeError.Value = codeError.Value;
                        return;
                    }
                }
                if (sourceFile?.Design.Dirty == true)
                    sourceFile.Save();
                if (TempoDirty)
                {
                    SaveTempo();
                    if (TempoDirty)
                    {
                        closeError.Value = status.Value;
                        return;
                    }
                }
            }
            else if (save == false)
                sourceFile?.DiscardRecovery();
        }
        catch (Exception error)
            when (error
                    is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            closeError.Value = error.Message;
            return;
        }
        var pending = closeDecision;
        closeDecision = null;
        // Leave the editor inaccessible once the decision is final. Native
        // shutdown runs on a later UI turn and may still pump input.
        if (!save.HasValue)
            closing.Value = false;
        pending.TrySetResult(save.HasValue);
    }

    private Element ClosePrompt() =>
        new VStack(
            Type("Save changes before closing Studio?", 18, Ink, true),
            Label(
                sourceFile == null ? "Tempo" : sourceFile.Name + (TempoDirty ? " and Tempo" : "")
            ),
            Label(closeError.Value),
            Row(
                ActionButton("Cancel", () => ResolveClose(null)),
                ActionButton("Discard", () => ResolveClose(false)),
                ActionButton("Save", () => ResolveClose(true))
            )
        )
            .Padding(20)
            .Spacing(12)
            .BackgroundColor(Paper);
}
