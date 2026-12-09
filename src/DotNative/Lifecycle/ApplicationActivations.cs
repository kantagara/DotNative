namespace DotNative;

public enum ApplicationActivationKind
{
    Uri,
    Notification,
}

public sealed record ApplicationActivation(ApplicationActivationKind Kind, string Payload);

/// <summary>OS launch/open events. Payloads are untrusted; apps validate routes and access.
/// Subscribe and drain on the application UI thread.
/// Events received before subscription are retained until ReadPending is called.</summary>
public interface IApplicationActivations
{
    event Action<ApplicationActivation>? Opened;
    IReadOnlyList<ApplicationActivation> ReadPending();
}

internal sealed class ApplicationActivations : IApplicationActivations
{
    private readonly Queue<ApplicationActivation> pending = new();
    private readonly List<Func<ApplicationActivation, bool>> interceptors = [];
    public event Action<ApplicationActivation>? Opened;

    // Navigation deep links consume the activations they resolve; others keep the
    // existing Opened/ReadPending delivery. Called on the UI thread.
    internal void AddInterceptor(Func<ApplicationActivation, bool> interceptor)
    {
        interceptors.Add(interceptor);
        if (pending.Count == 0)
            return;
        var retained = pending.Where(activation => !interceptor(activation)).ToArray();
        pending.Clear();
        foreach (var activation in retained)
            pending.Enqueue(activation);
    }

    internal void RemoveInterceptor(Func<ApplicationActivation, bool> interceptor) =>
        interceptors.Remove(interceptor);

    public IReadOnlyList<ApplicationActivation> ReadPending()
    {
        var values = pending.ToArray();
        pending.Clear();
        return values;
    }

    internal void Publish(ApplicationActivation activation)
    {
        if (string.IsNullOrWhiteSpace(activation.Payload) || activation.Payload.Length > 16384)
            return;
        foreach (var interceptor in interceptors.ToArray())
            if (interceptor(activation))
                return;
        if (Opened is { } handler)
            handler(activation);
        else
        {
            if (pending.Count == 32)
                pending.Dequeue();
            pending.Enqueue(activation);
        }
    }
}
