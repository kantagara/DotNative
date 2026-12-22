using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace DotNative.Web;

[SupportedOSPlatform("browser")]
public sealed partial class BrowserHost : IUiDispatcher, ICommandTransport
{
    private static RenderHost? host;
    private static readonly Queue<Action> pending = new();
    private readonly int thread = Environment.CurrentManagedThreadId;

    private BrowserHost() { }

    public static void Start(Component root)
    {
        if (host != null)
            throw new InvalidOperationException("A root is already mounted.");
        var ui = new BrowserHost();
        host = new RenderHost(root, ui, ui);
    }

    [JSExport]
    public static void Resize(double width, double height)
    {
        host!.SetViewport((float)width, (float)height);
        host.RenderNow();
    }

    [JSExport]
    public static void Click(int id) => host!.DispatchClick((uint)id);

    public bool CheckAccess() => thread == Environment.CurrentManagedThreadId;

    public void Post(Action action)
    {
        pending.Enqueue(action);
        Schedule();
    }

    [JSImport("schedule", "dotnative.dom")]
    private static partial void Schedule();

    [JSExport]
    public static void Dispatch() => pending.Dequeue()();

    public void Flush(ReadOnlySpan<byte> commands) => Send(commands.ToArray());

    [JSImport("flush", "dotnative.dom")]
    private static partial void Send(byte[] bytes);
}
