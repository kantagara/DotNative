namespace DotNative;

/// <summary>
/// The native engine refused or failed a command batch. The process stays alive so
/// the host can log, report and recreate the session instead of aborting.
/// </summary>
public sealed class NativeEngineException : Exception
{
    public NativeEngineException(string message, bool stateUnchanged)
        : base(message) => StateUnchanged = stateUnchanged;

    /// <summary>
    /// True when the batch was rejected before commit: native views and the Rust
    /// model are exactly as they were before the call.
    /// </summary>
    public bool StateUnchanged { get; }
}
