namespace DotNative;

/// <summary>
/// One part of a node's style. Every modifier copies its node, so a node refers to these large values
/// and the copies share those that stay the same.
/// </summary>
internal sealed class SharedStyle<T>(T value) : IEquatable<SharedStyle<T>>
    where T : struct, IEquatable<T>
{
    /// <summary>What a type has before it is set, for types whose zero value is their default.</summary>
    public static readonly SharedStyle<T> Zero = new(default);

    public readonly T Value = value;

    /// <summary>This part if it already has the value, otherwise a new one.</summary>
    public SharedStyle<T> With(in T value) => Value.Equals(value) ? this : new(value);

    public bool Equals(SharedStyle<T>? other) =>
        ReferenceEquals(this, other) || (other is not null && Value.Equals(other.Value));

    public override bool Equals(object? other) => Equals(other as SharedStyle<T>);

    public override int GetHashCode() => Value.GetHashCode();
}

/// <summary>The parts of a node that nothing has styled.</summary>
internal static class SharedStyles
{
    public static readonly SharedStyle<AdvancedLayoutStyle> AdvancedLayout = new(
        AdvancedLayoutStyle.Default
    );
    public static readonly SharedStyle<System.Numerics.Matrix4x4> Projection = new(
        System.Numerics.Matrix4x4.Identity
    );
    public static readonly SharedStyle<VisualStyle> Visual = new(VisualStyle.Default);
    public static readonly SharedStyle<TypographyStyle> Typography = new(TypographyStyle.Default);
}
