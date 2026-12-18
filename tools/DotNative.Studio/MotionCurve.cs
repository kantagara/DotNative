using System.Globalization;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNative.Studio;

internal readonly record struct MotionCurve(float X1, float Y1, float X2, float Y2)
{
    public static readonly MotionCurve Linear = new(0, 0, 1, 1);
    public static readonly MotionCurve In = new(.42f, 0, 1, 1);
    public static readonly MotionCurve Out = new(0, 0, .58f, 1);

    // A linear time axis yields the runtime's smoothstep polynomial.
    public static readonly MotionCurve Both = new(1f / 3, 0, 2f / 3, 1);
    public static readonly MotionCurve CubicIn = new(1f / 3, 0, 2f / 3, 0);
    public static readonly MotionCurve CubicOut = new(1f / 3, 1, 2f / 3, 1);
    public bool Valid =>
        X1 is >= 0 and <= 1 && X2 is >= 0 and <= 1 && Y1 is >= -1 and <= 2 && Y2 is >= -1 and <= 2;

    public Func<float, float> Sample() => Easings.CubicBezier(X1, Y1, X2, Y2);

    public string Code =>
        this == Linear ? "global::DotNative.Easings.Linear"
        : this == Both ? "global::DotNative.Easings.EaseInOut"
        : this == Out ? "global::DotNative.Easings.EaseOut"
        : FormattableString.Invariant(
            $"global::DotNative.Easings.CubicBezier({X1:R}f, {Y1:R}f, {X2:R}f, {Y2:R}f)"
        );

    public static MotionCurve? Read(ExpressionSyntax expression)
    {
        if (expression is SimpleLambdaExpressionSyntax lambda)
        {
            var t = lambda.Parameter.Identifier.Text;
            if (
                string.Concat(lambda.Body.DescendantTokens().Select(token => token.Text))
                == $"{t}*{t}*(3-2*{t})"
            )
                return Both;
            return null;
        }
        if (expression is MemberAccessExpressionSyntax member && IsEasings(member))
            return member.Name.Identifier.Text switch
            {
                "EaseInOut" => Both,
                "Linear" => Linear,
                "EaseOut" => Out,
                "EaseOutCubic" => CubicOut,
                _ => null,
            };
        if (
            expression
                is not InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax call
                } bezier
            || !IsEasings(call)
            || call.Name.Identifier.Text != "CubicBezier"
            || bezier.ArgumentList.Arguments.Count != 4
        )
            return null;
        var points = new float[4];
        for (var i = 0; i < 4; i++)
        {
            var arg = bezier.ArgumentList.Arguments[i];
            if (
                arg.NameColon != null
                || !float.TryParse(
                    arg.Expression.ToString().TrimEnd('f', 'F'),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out points[i]
                )
            )
                return null;
        }
        MotionCurve result = new(points[0], points[1], points[2], points[3]);
        return result.Valid ? result : null;
    }

    private static bool IsEasings(MemberAccessExpressionSyntax member) =>
        member.Expression.ToString()
            is "Easings"
                or "DotNative.Easings"
                or "global::DotNative.Easings";
}
