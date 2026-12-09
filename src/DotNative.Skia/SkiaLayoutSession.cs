using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using SkiaSharp;

namespace DotNative.Skia;

// Adapter for the borrowed Rust ABI. Only SkiaRenderer calls this, on its owner
// thread. Callbacks copy native payloads and never allow exceptions across FFI.
//
// Every node carries an engine-wide unique content revision. Records, decoded
// resources and measurements are cached by it, so a flush re-reads only the
// nodes that changed; unchanged nodes are reused, with only geometry updated.
internal sealed unsafe class SkiaLayoutSession : IDisposable
{
    private sealed class Visited(ulong revision, SkiaNode node)
    {
        internal ulong Revision = revision;
        internal SkiaNode Node = node;
        internal long Seen;
    }

    [ThreadStatic]
    private static SkiaLayoutSession? t_active;

    private readonly SkiaTextRenderer _text;
    private readonly SkiaResources _resources;
    private nint _session;
    private Exception? _callbackError;
    private List<SkiaNode>? _pending;
    private long _flushes;
    private readonly Dictionary<uint, Visited> _visited = [];

    // Measurement-time records and sizes for this and the previous flush. The
    // alternating layout generations re-measure the previous flush's changes.
    private Dictionary<(ulong, int), SkiaNode> _records = [],
        _previousRecords = [];
    private Dictionary<(ulong, int, float), SKSize> _sizes = [],
        _previousSizes = [];

    internal SkiaLayoutSession(SkiaTextRenderer text, SkiaResources resources)
    {
        Native.VerifyAbi();
        _text = text;
        _resources = resources;
        _session = Native.Create(
            (nint)
                (delegate* unmanaged[Cdecl]<Native.Node*, float, float*, float*, int>)
                    &MeasureCallback
        );
        if (_session == 0)
            throw new InvalidOperationException("Unable to create Skia layout session.");
    }

    internal SkiaNode[] Flush(ReadOnlySpan<byte> commands)
    {
        _callbackError = null;
        _resources.BeginGeneration();
        _flushes++;
        (_previousRecords, _records) = (_records, _previousRecords);
        _records.Clear();
        (_previousSizes, _sizes) = (_sizes, _previousSizes);
        _sizes.Clear();
        var outer = t_active;
        t_active = this;
        try
        {
            fixed (byte* bytes = commands)
                if (Native.Flush(_session, bytes, (nuint)commands.Length) != 0)
                    throw Failure();
            _pending = new(Math.Max(16, _visited.Count));
            var visit = (delegate* unmanaged[Cdecl]<Native.Node*, nint, void>)&VisitCallback;
            if (Native.VisitScene(_session, (nint)visit, 0) != 0)
                throw Failure();
            if (_callbackError is not null)
                throw new InvalidOperationException("Skia callback failed.", _callbackError);
            if (_visited.Count > _pending.Count)
                foreach (var stale in _visited.Where(v => v.Value.Seen != _flushes).ToArray())
                    _visited.Remove(stale.Key);
            return [.. _pending];
        }
        finally
        {
            t_active = outer;
            _pending = null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int MeasureCallback(
        Native.Node* native,
        float availableWidth,
        float* width,
        float* height
    )
    {
        try
        {
            return t_active?.Measure(native, availableWidth, width, height) ?? -1;
        }
        catch
        {
            return -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void VisitCallback(Native.Node* native, nint context)
    {
        try
        {
            t_active?.Visit(native);
        }
        catch
        {
            // Visit records its own failures; nothing may unwind into Rust.
        }
    }

    private int Measure(Native.Node* native, float availableWidth, float* width, float* height)
    {
        try
        {
            var key = (native->Revision, native->Kind, availableWidth);
            if (
                !_sizes.TryGetValue(key, out var measured)
                && !_previousSizes.TryGetValue(key, out measured)
            )
            {
                var node = Record(native);
                if (node.Kind == 5)
                    node = node with
                    {
                        Text =
                            node.Text.Length == 0 ? node.Placeholder
                            : node.Password ? new string('•', node.Text.Length)
                            : node.Text,
                    };
                measured =
                    node.Kind == 8 && node.Image is { } image
                        ? new SKSize(image.Width, image.Height)
                        : _text.Measure(node, availableWidth);
            }
            _sizes[key] = measured;
            *width = measured.Width;
            *height = measured.Height;
            return 0;
        }
        catch (Exception error)
        {
            _callbackError = error;
            return -1;
        }
    }

    /// <summary>Content of a node without geometry, shared by measure and visit.</summary>
    private SkiaNode Record(Native.Node* native)
    {
        var key = (native->Revision, native->Kind);
        if (_records.TryGetValue(key, out var node))
            return node;
        if (_previousRecords.TryGetValue(key, out node))
            Touch(node);
        else
            node = Read(native);
        _records[key] = node;
        return node;
    }

    private void Touch(SkiaNode node)
    {
        _resources.Touch(node.TextStyle.Typeface);
        _resources.Touch(node.Image);
        _resources.Touch(node.BackgroundStyle.Image);
        foreach (var run in node.Runs)
            _resources.Touch(run.TextStyle.Typeface);
    }

    private void Visit(Native.Node* n)
    {
        try
        {
            var bounds = new SKRect(n->X, n->Y, n->X + n->Width, n->Y + n->Height);
            SkiaNode node;
            if (_visited.TryGetValue(n->Id, out var visited) && visited.Revision == n->Revision)
                node = visited.Node;
            else
            {
                var key = (n->Revision, n->Kind);
                node =
                    _records.TryGetValue(key, out var record)
                    || _previousRecords.TryGetValue(key, out record)
                        ? record
                        : Read(n);
                visited ??= new Visited(n->Revision, node);
                visited.Revision = n->Revision;
                _visited[n->Id] = visited;
            }
            Touch(node);
            if (node.Id != n->Id || node.Parent != n->Parent || node.Bounds != bounds)
                node = node with { Id = n->Id, Parent = n->Parent, Bounds = bounds };
            visited.Node = node;
            visited.Seen = _flushes;
            _pending!.Add(node);
        }
        catch (Exception error)
        {
            _callbackError = error;
        }
    }

    private static string Utf8(byte* data, nuint length) =>
        Encoding.UTF8.GetString(new ReadOnlySpan<byte>(data, checked((int)length)));

    private static SKColor Color(byte* c) => new(c[0], c[1], c[2], c[3]);

    private SkiaNode Read(Native.Node* n) =>
        new(
            n->Id,
            n->Parent,
            n->Kind,
            n->Enabled != 0,
            new SKRect(n->X, n->Y, n->X + n->Width, n->Y + n->Height),
            n->FontSize,
            n->Radius,
            n->Opacity,
            n->Clip != 0,
            Color(n->Background),
            Color(n->Foreground),
            n->Padding[0],
            n->Padding[1],
            Utf8(n->Text, n->TextLength),
            n->Padding[2],
            new SkiaTextStyle(
                _resources.Font(
                    Utf8(n->Family, n->FamilyLength),
                    n->Weight,
                    n->Italic != 0,
                    new ReadOnlySpan<byte>(n->Font, checked((int)n->FontLength))
                ),
                n->Alignment,
                n->MaxLines,
                n->Overflow,
                n->LineHeight,
                n->Weight,
                n->Italic != 0
            ),
            _resources.Image(new ReadOnlySpan<byte>(n->Image, checked((int)n->ImageLength))),
            n->ImageFit,
            n->HasTint != 0 ? Color(n->Tint) : null,
            n->BorderWidth,
            Color(n->BorderColor),
            n->TranslateX,
            n->TranslateY,
            n->ScaleX,
            n->ScaleY,
            n->Rotation,
            Utf8(n->Placeholder, n->PlaceholderLength),
            Color(n->PlaceholderColor),
            n->Password != 0,
            n->ScrollAxis,
            n->ScrollRevision,
            n->ScrollOffset,
            n->LayoutObserver,
            n->FocusRevision,
            n->FocusRequested != 0,
            new SkiaBox(
                new ReadOnlySpan<float>(n->Corners, 4).ToArray(),
                new ReadOnlySpan<float>(n->BorderWidths, 4).ToArray(),
                [
                    Color(n->BorderColors),
                    Color(n->BorderColors + 4),
                    Color(n->BorderColors + 8),
                    Color(n->BorderColors + 12),
                ],
                new ReadOnlySpan<int>(n->BorderStyles, 4).ToArray()
            ),
            new SkiaBackground(
                ReadGradient(n),
                _resources.Image(
                    new ReadOnlySpan<byte>(
                        n->BackgroundImage,
                        checked((int)n->BackgroundImageLength)
                    )
                ),
                n->BackgroundFit,
                Color(n->ShadowColor),
                n->ShadowBlur,
                n->ShadowX,
                n->ShadowY
            ),
            ReadRuns(n),
            n->Decoration,
            new SKMatrix(
                n->Projection[0],
                n->Projection[4],
                n->Projection[12],
                n->Projection[1],
                n->Projection[5],
                n->Projection[13],
                n->Projection[3],
                n->Projection[7],
                n->Projection[15]
            ),
            n->Multiline != 0,
            new TextInputOptions
            {
                IsMultiline = n->Multiline != 0,
                IsPassword = n->Password != 0,
                Keyboard = (TextKeyboard)n->Keyboard,
                Action = (TextInputAction)n->InputAction,
                Capitalization = (TextCapitalization)n->Capitalization,
                Autofill = (TextAutofill)n->Autofill,
                Autocorrect = n->Autocorrect != 0,
            },
            n->Direction == 2,
            n->Mirrored != 0
        );

    private SkiaNode[] ReadRuns(Native.Node* node)
    {
        var runs = new SkiaNode[checked((int)node->RunCount)];
        for (int i = 0; i < runs.Length; i++)
            runs[i] = Read(node->Runs + i);
        return runs;
    }

    private static SkiaGradient? ReadGradient(Native.Node* node)
    {
        if (node->GradientKind < 0)
            return null;
        if (node->GradientCount is < 2 or > 64)
            throw new InvalidDataException("Invalid gradient stop count.");
        var colors = new SKColor[node->GradientCount];
        for (int i = 0; i < colors.Length; i++)
            colors[i] = Color(node->GradientColors + i * 4);
        return new(
            node->GradientKind,
            new(node->GradientPoints[0], node->GradientPoints[1]),
            new(node->GradientPoints[2], node->GradientPoints[3]),
            colors,
            new ReadOnlySpan<float>(node->GradientOffsets, colors.Length).ToArray()
        );
    }

    private Exception Failure()
    {
        var size = Native.Error(_session, null, 0);
        if (size > 1024 * 1024)
            return new InvalidOperationException("Invalid Skia backend error length.");
        var bytes = new byte[(int)size];
        fixed (byte* data = bytes)
            Native.Error(_session, data, size);
        return new NotSupportedException(Encoding.UTF8.GetString(bytes), _callbackError);
    }

    public void Dispose()
    {
        if (_session == 0)
            return;
        Native.Destroy(_session);
        _session = 0;
    }
}
