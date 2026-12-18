using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNative.Skia;

// LibraryImport + unmanaged function pointers: no delegate marshalling stubs, so
// the bridge is trimming- and NativeAOT-compatible.
internal static unsafe partial class Native
{
    private const string Library = "dotnative_skia_layout";
    private const uint Abi = 7;

    [LibraryImport(Library, EntryPoint = "dn_skia_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint AbiVersion();

    [LibraryImport(Library, EntryPoint = "dn_skia_node_size")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial nuint NodeSize();

    internal static void VerifyAbi()
    {
        if (AbiVersion() != Abi || NodeSize() != (nuint)sizeof(Node))
            throw new InvalidOperationException(
                "Skia layout ABI mismatch. Rebuild and deploy the managed and native renderer together."
            );
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Node
    {
        internal uint Id,
            Parent;
        internal int Kind,
            Enabled;
        internal float X,
            Y,
            Width,
            Height,
            FontSize,
            Radius,
            Opacity;
        internal int Clip;
        internal fixed byte Background[4];
        internal fixed byte Foreground[4];
        internal fixed float Padding[4];
        internal byte* Text;
        internal nuint TextLength;
        internal byte* Family;
        internal nuint FamilyLength;
        internal byte* Font;
        internal nuint FontLength;
        internal int Weight,
            Italic,
            Alignment,
            MaxLines,
            Overflow;
        internal float LineHeight;
        internal byte* Image;
        internal nuint ImageLength;
        internal int ImageFit;
        internal fixed byte Tint[4];
        internal int HasTint;
        internal float BorderWidth;
        internal fixed byte BorderColor[4];
        internal float TranslateX,
            TranslateY,
            ScaleX,
            ScaleY,
            Rotation;
        internal byte* Placeholder;
        internal nuint PlaceholderLength;
        internal fixed byte PlaceholderColor[4];
        internal int Password,
            ScrollAxis;
        internal uint ScrollRevision;
        internal float ScrollOffset;
        internal uint LayoutObserver,
            FocusRevision;
        internal int FocusRequested;
        internal fixed float Corners[4];
        internal fixed float BorderWidths[4];
        internal fixed byte BorderColors[16];
        internal fixed int BorderStyles[4];
        internal int GradientKind,
            GradientCount;
        internal fixed float GradientPoints[4];
        internal fixed float GradientOffsets[64];
        internal fixed byte GradientColors[256];
        internal byte* BackgroundImage;
        internal nuint BackgroundImageLength;
        internal int BackgroundFit;
        internal fixed byte ShadowColor[4];
        internal float ShadowBlur,
            ShadowX,
            ShadowY;
        internal Node* Runs;
        internal nuint RunCount;
        internal int Decoration;
        internal fixed float Projection[16];
        internal int Multiline;
        internal int Keyboard,
            InputAction,
            Capitalization,
            Autofill,
            Autocorrect;

        /// Engine-wide unique content revision; equal revisions mean equal content.
        internal ulong Revision;
        internal int Direction,
            Mirrored;
    }

    /// <param name="measure">
    /// <c>delegate* unmanaged[Cdecl]&lt;Node*, float, float*, float*, int&gt;</c>.
    /// </param>
    [LibraryImport(Library, EntryPoint = "dn_skia_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint Create(nint measure);

    [LibraryImport(Library, EntryPoint = "dn_skia_flush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int Flush(nint session, byte* data, nuint length);

    /// <param name="visit"><c>delegate* unmanaged[Cdecl]&lt;Node*, nint, void&gt;</c>.</param>
    [LibraryImport(Library, EntryPoint = "dn_skia_visit")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int VisitScene(nint session, nint visit, nint context);

    [LibraryImport(Library, EntryPoint = "dn_skia_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nuint Error(nint session, byte* buffer, nuint capacity);

    [LibraryImport(Library, EntryPoint = "dn_skia_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Destroy(nint session);
}
