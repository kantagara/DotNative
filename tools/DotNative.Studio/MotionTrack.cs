using System.Globalization;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNative.Studio;

// Only literal tuples are editable. Never evaluate arbitrary easing code.
internal sealed record MotionTrack(MotionCurve Curve, (float Time, float Value)[] Keys)
{
    internal Func<float, float> Sample() =>
        Keys.Length == 0 ? Curve.Sample() : Easings.Keyframes(Curve.Sample(), Keys);

    internal string Code =>
        Keys.Length == 0
            ? Curve.Code
            : "global::DotNative.Easings.Keyframes("
                + Curve.Code
                + ", "
                + string.Join(
                    ", ",
                    Keys.Select(k => FormattableString.Invariant($"({k.Time:R}f, {k.Value:R}f)"))
                )
                + ")";

    internal static MotionTrack? Read(ExpressionSyntax expression)
    {
        if (MotionCurve.Read(expression) is { } simple)
            return new(simple, []);
        if (
            expression is not InvocationExpressionSyntax call
            || call.Expression.ToString()
                is not (
                    "Easings.Keyframes"
                    or "DotNative.Easings.Keyframes"
                    or "global::DotNative.Easings.Keyframes"
                )
        )
            return null;
        var args = call.ArgumentList.Arguments;
        if (
            args.Count is < 2 or > 33
            || args.Any(a => a.NameColon != null)
            || MotionCurve.Read(args[0].Expression) is not { } curve
        )
            return null;
        var keys = new List<(float, float)>();
        float previous = 0;
        static bool Number(ArgumentSyntax arg, out float n)
        {
            n = 0;
            return arg.NameColon == null
                && float.TryParse(
                    arg.Expression.ToString().TrimEnd('f', 'F'),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out n
                );
        }
        foreach (var arg in args.Skip(1))
        {
            if (
                arg.Expression is not TupleExpressionSyntax { Arguments: [var x, var y] }
                || !Number(x, out var t)
                || !Number(y, out var v)
                || !(t > previous && t < 1 && v >= 0 && v <= 1)
            )
                return null;
            keys.Add((t, v));
            previous = t;
        }
        return new(curve, keys.ToArray());
    }
}

internal sealed partial class SourceDesign
{
    private static MotionTrack ParseTrack(string code) =>
        code == ""
            ? new(MotionCurve.Linear, [])
            : MotionTrack.Read(SyntaxFactory.ParseExpression(code))
                ?? throw new InvalidDataException("Unsupported curve.");

    public MotionTrack Track(Motion motion) =>
        motion.Style ? new(Curve(motion), []) : ParseTrack(Value(motion.Curve));

    private void SetTrack(Motion motion, MotionTrack track)
    {
        var initial = ParseTrack(motion.Curve.Start);
        Change(
            motion.Curve,
            track.Curve == initial.Curve && track.Keys.SequenceEqual(initial.Keys)
                ? motion.Curve.Start
                : track.Code
        );
    }

    public void SetKey(Motion motion, float time, float? value)
    {
        if (
            motion.Style
            || !Motions.Contains(motion)
            || !(time > 0 && time < 1)
            || value is { } v && !(v >= 0 && v <= 1)
        )
            throw new InvalidDataException("Invalid keyframe.");
        var track = Track(motion);
        var keys = track.Keys.Where(k => k.Time != time).ToList();
        if (value.HasValue)
            keys.Add((time, value.Value));
        if (keys.Count > 32)
            throw new InvalidDataException("Use up to 32 keyframes.");
        SetTrack(motion, track with { Keys = keys.OrderBy(k => k.Time).ToArray() });
    }
}
