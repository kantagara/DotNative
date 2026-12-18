namespace DotNative.Hosting;

/// <summary>Optional commands sent by a custom development runner's application menu.
/// IDs belong to the runner and its app. Only the macOS preview transport supplies this service.</summary>
public interface IPreviewMenu
{
    event Action<uint> Invoked;
}
