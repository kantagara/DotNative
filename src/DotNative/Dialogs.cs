namespace DotNative;

public enum DialogButtonRole : byte
{
    Default = 0,
    Cancel = 1,
    Destructive = 2,
}

public sealed record DialogButton(string Label, DialogButtonRole Role = DialogButtonRole.Default);

public enum DialogStyle : byte
{
    Alert = 0,
    ActionSheet = 1,
}

/// <summary>A native alert or action sheet. See <see cref="Dialogs.Show"/>.</summary>
public sealed record DialogRequest
{
    public DialogStyle Style { get; init; } = DialogStyle.Alert;
    public string Title { get; init; } = "";
    public string Message { get; init; } = "";
    public IReadOnlyList<DialogButton> Buttons { get; init; } = [new("OK")];

    /// <summary>Adds a text field (alerts only).</summary>
    public bool HasTextInput { get; init; }
    public bool SecureTextInput { get; init; }
    public string Placeholder { get; init; } = "";
    public string InitialText { get; init; } = "";

    /// <summary>
    /// <see cref="Node.Key"/> of the mounted node an action sheet points at (iPad
    /// popovers). Without one, the sheet is centered on the root view.
    /// </summary>
    public string? AnchorKey { get; init; }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Title);
        ArgumentNullException.ThrowIfNull(Message);
        ArgumentNullException.ThrowIfNull(Placeholder);
        ArgumentNullException.ThrowIfNull(InitialText);
        ArgumentNullException.ThrowIfNull(Buttons);
        if (!Enum.IsDefined(Style))
            throw new ArgumentOutOfRangeException(nameof(Style));
        int limit = Style == DialogStyle.Alert ? 8 : 16;
        if (Buttons.Count < 1 || Buttons.Count > limit)
            throw new ArgumentOutOfRangeException(
                nameof(Buttons),
                $"A dialog needs 1-{limit} buttons."
            );
        foreach (var button in Buttons)
        {
            ArgumentNullException.ThrowIfNull(button, nameof(Buttons));
            if (string.IsNullOrWhiteSpace(button.Label) || !Enum.IsDefined(button.Role))
                throw new ArgumentException(
                    "Dialog buttons need a label and a valid role.",
                    nameof(Buttons)
                );
        }
        if (Buttons.Count(b => b.Role == DialogButtonRole.Cancel) > 1)
            throw new ArgumentException(
                "A dialog can have only one cancel button.",
                nameof(Buttons)
            );
        if (SecureTextInput && !HasTextInput)
            throw new ArgumentException("SecureTextInput requires HasTextInput.");
        if (HasTextInput && Style != DialogStyle.Alert)
            throw new ArgumentException("Action sheets cannot have text input.");
    }
}

/// <summary>
/// The user's answer. <see cref="ButtonIndex"/> is -1 when the dialog was dismissed
/// without a button (Escape, tap outside, platform failure or timeout).
/// </summary>
public sealed record DialogResult(int ButtonIndex, DialogButton? Button, string? Text)
{
    public bool IsCancelled => Button is null || Button.Role == DialogButtonRole.Cancel;
}

/// <summary>
/// Imperative native dialogs: NSAlert sheets, UIAlertController and Android
/// AlertDialog. Call on the UI thread of a running <see cref="RenderHost"/>.
/// </summary>
public static class Dialogs
{
    private static TimeSpan _presentationTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How long the platform has to report that it presented a dialog. A dialog
    /// that is not confirmed in time resolves as cancelled and is dismissed, so a
    /// lost native callback cannot hang the caller. Infinite disables the fallback.
    /// Waiting for the user afterwards has no limit.
    /// </summary>
    public static TimeSpan PresentationTimeout
    {
        get => _presentationTimeout;
        set =>
            _presentationTimeout =
                value == Timeout.InfiniteTimeSpan || value > TimeSpan.Zero
                    ? value
                    : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public static Task<DialogResult> Show(
        DialogRequest request,
        CancellationToken cancellation = default
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        var host =
            RenderHost.Active
            ?? throw new InvalidOperationException("Dialogs require a running RenderHost.");
        return host.ShowDialog(request, cancellation);
    }

    public static async Task Alert(
        string title,
        string? message = null,
        string ok = "OK",
        CancellationToken cancellation = default
    ) =>
        await Show(
                new DialogRequest
                {
                    Title = title,
                    Message = message ?? "",
                    Buttons = [new(ok, DialogButtonRole.Cancel)],
                },
                cancellation
            )
            .ConfigureAwait(true);

    public static async Task<bool> Confirm(
        string title,
        string? message = null,
        string accept = "OK",
        string cancel = "Cancel",
        bool destructive = false,
        CancellationToken cancellation = default
    )
    {
        var result = await Show(
                new DialogRequest
                {
                    Title = title,
                    Message = message ?? "",
                    Buttons =
                    [
                        new(cancel, DialogButtonRole.Cancel),
                        new(
                            accept,
                            destructive ? DialogButtonRole.Destructive : DialogButtonRole.Default
                        ),
                    ],
                },
                cancellation
            )
            .ConfigureAwait(true);
        return result.ButtonIndex == 1;
    }

    /// <summary>Returns the entered text, or null when cancelled.</summary>
    public static async Task<string?> Prompt(
        string title,
        string? message = null,
        string initialText = "",
        string placeholder = "",
        bool secure = false,
        string accept = "OK",
        string cancel = "Cancel",
        CancellationToken cancellation = default
    )
    {
        var result = await Show(
                new DialogRequest
                {
                    Title = title,
                    Message = message ?? "",
                    HasTextInput = true,
                    SecureTextInput = secure,
                    InitialText = initialText,
                    Placeholder = placeholder,
                    Buttons = [new(cancel, DialogButtonRole.Cancel), new(accept)],
                },
                cancellation
            )
            .ConfigureAwait(true);
        return result.ButtonIndex == 1 ? result.Text ?? "" : null;
    }

    /// <summary>Returns the chosen button, or null when cancelled or dismissed.</summary>
    public static async Task<DialogButton?> ActionSheet(
        string? title,
        string? message,
        IReadOnlyList<DialogButton> buttons,
        string? anchorKey = null,
        CancellationToken cancellation = default
    )
    {
        var result = await Show(
                new DialogRequest
                {
                    Style = DialogStyle.ActionSheet,
                    Title = title ?? "",
                    Message = message ?? "",
                    Buttons = buttons,
                    AnchorKey = anchorKey,
                },
                cancellation
            )
            .ConfigureAwait(true);
        return result.IsCancelled ? null : result.Button;
    }
}
