using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNative;

/// <summary>
/// Application assets (images, fonts, configuration). Android apps ship them as normal APK
/// assets, which the APK compresses where useful and which stay out of the NativeAOT
/// library; every other platform serves them from the assembly's embedded resources. An
/// asset is named like its embedded resource (the item's <c>LogicalName</c>), so one name
/// works on every platform. Mark the project's resources with
/// <c>DotNativeAsset="true"</c> to move them out of the assembly in Android builds:
/// <c>&lt;EmbeddedResource Include="Assets/**" LogicalName="app/%(RecursiveDir)%(Filename)%(Extension)" DotNativeAsset="true" /&gt;</c>.
/// </summary>
public static partial class AppAssets
{
    /// <summary>True when the asset exists in the platform asset store or the assembly.</summary>
    public static bool Exists(Assembly assembly, string name)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        // The APK check reads nothing, so a compressed asset is not inflated to answer it.
        if (OperatingSystem.IsAndroid() && AssetStream.Exists(name))
            return true;
        using var stream = TryOpen(assembly, name);
        return stream is not null;
    }

    /// <summary>
    /// Opens an asset for reading. Android: a read-only view of the APK asset (mapped when
    /// stored uncompressed). Dispose the stream to release it.
    /// </summary>
    /// <exception cref="FileNotFoundException">The asset does not exist.</exception>
    public static Stream Open(Assembly assembly, string name) =>
        TryOpen(assembly, name)
        ?? throw new FileNotFoundException($"Missing application asset: {name}");

    /// <summary>Like <see cref="Open"/>, or null when the asset does not exist.</summary>
    public static Stream? TryOpen(Assembly assembly, string name)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (OperatingSystem.IsAndroid() && AssetStream.TryOpen(name) is { } packaged)
            return packaged;
        return assembly.GetManifestResourceStream(name);
    }

    /// <summary>Reads a whole asset into a new array, sized exactly once.</summary>
    public static byte[] ReadAllBytes(Assembly assembly, string name)
    {
        using var stream = Open(assembly, name);
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Platform assets are native memory; see dotnative_asset_open.</summary>
    private sealed unsafe partial class AssetStream : UnmanagedMemoryStream
    {
        private nint handle;

        private AssetStream(byte* data, long length, nint handle)
            : base(data, length) => this.handle = handle;

        internal static bool Exists(string name)
        {
            if (name.Contains('\0') || name.StartsWith('/'))
                return false;
            var utf8 = System.Text.Encoding.UTF8.GetBytes(name);
            try
            {
                fixed (byte* path = utf8)
                    return Exists(path, (nuint)utf8.Length) != 0;
            }
            catch (Exception error)
                when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                return false;
            }
        }

        internal static AssetStream? TryOpen(string name)
        {
            if (name.Contains('\0') || name.StartsWith('/'))
                return null;
            var utf8 = System.Text.Encoding.UTF8.GetBytes(name);
            byte* data;
            ulong length;
            nint handle;
            try
            {
                fixed (byte* path = utf8)
                    handle = Open(path, (nuint)utf8.Length, &data, &length);
            }
            catch (Exception error)
                when (error is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
            return handle == 0 ? null : new AssetStream(data, checked((long)length), handle);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (Interlocked.Exchange(ref handle, 0) is var open and not 0)
                Close(open);
        }

        [LibraryImport("core", EntryPoint = "dotnative_asset_open")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        private static partial nint Open(byte* name, nuint nameLength, byte** data, ulong* length);

        [LibraryImport("core", EntryPoint = "dotnative_asset_exists")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        private static partial int Exists(byte* name, nuint nameLength);

        [LibraryImport("core", EntryPoint = "dotnative_asset_close")]
        [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
        private static partial void Close(nint handle);
    }
}
