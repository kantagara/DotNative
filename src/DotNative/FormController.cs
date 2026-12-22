namespace DotNative;

public enum FormResult
{
    Valid,
    Submitted,
    Invalid,
    Busy,
    Canceled,
}

/// <summary>
/// Own one controller per screen. Register fields outside Build and dispose on the UI thread.
/// All validation and submission begin on the UI thread. Await the result to observe failures.
/// </summary>
public sealed class FormController : ReactiveSource, IDisposable
{
    private readonly List<FormField> fields = [];
    private CancellationTokenSource? pending;
    private bool saving;
    private bool disposed;

    public bool IsBusy
    {
        get
        {
            TrackRead();
            return pending is not null;
        }
    }

    /// <summary>Return a localized error or null. Only locally valid fields run their async validator.</summary>
    public FormField Register(
        State<string> value,
        Func<string, string?>? validate = null,
        Func<string, CancellationToken, Task<string?>>? validateAsync = null
    )
    {
        VerifyActive();
        ArgumentNullException.ThrowIfNull(value);
        var field = new FormField(this, value, validate, validateAsync);
        fields.Add(field);
        Edited();
        return field;
    }

    internal void Remove(FormField field)
    {
        VerifyActive();
        fields.Remove(field);
        field.Detach();
        Edited();
    }

    internal void Edited()
    {
        // A validator may read another field (for example password confirmation).
        foreach (var field in fields)
            field.SetError(null);
        if (!saving)
            Cancel();
    }

    public void Cancel()
    {
        VerifyCanWrite();
        pending?.Cancel();
    }

    public void Reset()
    {
        VerifyActive();
        Cancel();
        foreach (var field in fields.ToArray())
            field.Reset();
    }

    public Task<FormResult> ValidateAsync(CancellationToken cancellationToken = default) =>
        RunAsync(null, cancellationToken);

    public Task<FormResult> SubmitAsync(
        Func<CancellationToken, Task> save,
        CancellationToken cancellationToken = default
    ) => RunAsync(save ?? throw new ArgumentNullException(nameof(save)), cancellationToken);

    private async Task<FormResult> RunAsync(
        Func<CancellationToken, Task>? save,
        CancellationToken cancellationToken
    )
    {
        VerifyActive();
        if (pending is not null)
            return FormResult.Busy;
        if (cancellationToken.IsCancellationRequested)
            return FormResult.Canceled;

        using var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        pending = operation;
        var token = operation.Token;
        try
        {
            PublishChange();
            var errors = new List<(FormField Field, string? Message)>();
            foreach (var field in fields.ToArray())
            {
                token.ThrowIfCancellationRequested();
                if (!field.IsEnabled)
                    continue;
                var error = await field.ValidateAsync(token);
                token.ThrowIfCancellationRequested();
                errors.Add((field, error));
            }

            FormField? first = null;
            foreach (var (field, message) in errors)
            {
                token.ThrowIfCancellationRequested();
                field.SetError(message);
                if (message is not null)
                    first ??= field;
            }
            token.ThrowIfCancellationRequested();
            if (first is not null)
            {
                first.Focus.RequestFocus();
                return FormResult.Invalid;
            }
            if (save is null)
                return FormResult.Valid;
            saving = true;
            await save(token);
            token.ThrowIfCancellationRequested();
            return FormResult.Submitted;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return FormResult.Canceled;
        }
        finally
        {
            saving = false;
            pending = null;
            if (!disposed)
                PublishChange();
        }
    }

    private void VerifyActive()
    {
        VerifyCanWrite();
        ObjectDisposedException.ThrowIf(disposed, this);
    }

    public void Dispose()
    {
        VerifyCanWrite();
        if (disposed)
            return;
        disposed = true;
        foreach (var field in fields)
            field.Detach();
        fields.Clear();
        Cancel();
    }
}

/// <summary>Dispose the registration when a conditional field leaves the form.</summary>
public sealed class FormField : IDisposable
{
    private readonly State<string?> error = new(null);
    private readonly State<bool> enabled = new(true);
    private readonly string initial;
    private readonly Func<string, string?>? validate;
    private readonly Func<string, CancellationToken, Task<string?>>? validateAsync;
    private readonly IDisposable listener;
    private FormController? owner;

    internal FormField(
        FormController owner,
        State<string> value,
        Func<string, string?>? validate,
        Func<string, CancellationToken, Task<string?>>? validateAsync
    )
    {
        this.owner = owner;
        State = value;
        initial = value.Value;
        this.validate = validate;
        this.validateAsync = validateAsync;
        listener = value.Listen(OnEdit);
    }

    private void OnEdit() => owner?.Edited();

    public State<string> State { get; }
    public FocusNode Focus { get; } = new();
    public string? Error => error.Value;
    public bool IsEnabled
    {
        get => enabled.Value;
        set
        {
            ObjectDisposedException.ThrowIf(owner is null, this);
            if (value == enabled.Value)
                return;
            enabled.Value = value;
            owner?.Edited();
        }
    }

    internal void SetError(string? message) => error.Value = message;

    internal async Task<string?> ValidateAsync(CancellationToken token)
    {
        var text = State.Value;
        var message = validate?.Invoke(text);
        token.ThrowIfCancellationRequested();
        return message is null && validateAsync is not null
            ? await validateAsync(text, token)
            : message;
    }

    internal void Reset()
    {
        error.Value = null;
        State.Value = initial;
    }

    internal void Detach()
    {
        listener.Dispose();
        owner = null;
    }

    public void Dispose()
    {
        owner?.Remove(this);
    }
}
