using System;

namespace DotNative.Plugins;

/// <summary>
/// Marks an interface as a typed channel implemented natively and called from C#.
/// The channel ID derives from <see cref="Name"/> and <see cref="Version"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class NativeChannelAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    public uint Version { get; set; } = 1;
}

/// <summary>Marks an interface implemented in C# and called from native code.</summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false, AllowMultiple = false)]
public sealed class NativeCallbackAttribute(string name) : Attribute
{
    public string Name { get; } = name;

    public uint Version { get; set; } = 1;
}

/// <summary>Overrides the wire name of a contract method.</summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
public sealed class NativeMethodAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Overrides the wire name of a record member or method parameter.</summary>
[AttributeUsage(
    AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.Field,
    Inherited = false,
    AllowMultiple = false
)]
public sealed class NativeNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

/// <summary>Native implementation runs on the platform UI thread (the default).</summary>
[AttributeUsage(
    AttributeTargets.Interface | AttributeTargets.Method,
    Inherited = false,
    AllowMultiple = false
)]
public sealed class MainThreadAttribute : Attribute { }

/// <summary>Native implementation (or the C# callback handler) runs off the UI thread.</summary>
[AttributeUsage(
    AttributeTargets.Interface | AttributeTargets.Method,
    Inherited = false,
    AllowMultiple = false
)]
public sealed class BackgroundAttribute : Attribute { }

/// <summary>Declares a typed error: a partial class deriving from NativeChannelException.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class NativeErrorAttribute(string code) : Attribute
{
    public string Code { get; } = code;
}

/// <summary>Lists a typed error an interface or method may throw.</summary>
[AttributeUsage(
    AttributeTargets.Interface | AttributeTargets.Method,
    Inherited = false,
    AllowMultiple = true
)]
public sealed class NativeThrowsAttribute(Type exceptionType) : Attribute
{
    public Type ExceptionType { get; } = exceptionType;
}

/// <summary>Declares a named permission required by a plugin or application.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class AndroidPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>Declares a named permission required by a plugin or application.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class IosPermissionAttribute(string permission) : Attribute
{
    public string Permission { get; } = permission;
}

/// <summary>Links an iOS system framework.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class IosFrameworkAttribute(string framework) : Attribute
{
    public string Framework { get; } = framework;
}

/// <summary>Adds a pinned Android group:artifact:version dependency.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class MavenDependencyAttribute(string coordinate) : Attribute
{
    public string Coordinate { get; } = coordinate;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class CameraUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class LocationUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class MicrophoneUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class FaceIdUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class TrackingUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class PhotosUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class AddPhotosUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class LocalNetworkUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class BluetoothUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class MotionUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}

/// <summary>Supplies the application’s user-facing iOS purpose string.</summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class ContactsUsageAttribute(string purpose) : Attribute
{
    public string Purpose { get; } = purpose;
}
