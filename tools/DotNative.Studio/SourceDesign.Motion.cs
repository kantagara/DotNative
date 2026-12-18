using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DotNative.Studio;

internal sealed partial class SourceDesign
{
    internal sealed record Motion(
        string Name,
        Field Curve,
        TextSpan Span,
        Field[] Durations,
        int? Layer = null
    )
    {
        public bool Style => Layer != null;
        public IEnumerable<Field> Fields => [Curve, .. Durations];
    }

    public List<Motion> Motions { get; } = [];
    private readonly Dictionary<Field, TextSpan> durations = new();

    internal IEnumerable<(string Owner, Field Field)> ReviewFields =>
        Layers
            .SelectMany(l => l.Fields.Select(f => (l.Kind, f)))
            .Concat(Motions.SelectMany(m => m.Fields.Select(f => (m.Name, f))))
            .Concat(Links.Select(l => (l.From + " · " + l.Trigger, l.Action)));

    public int Duration(Motion motion, int index = 0) => int.Parse(Value(motion.Durations[index]));

    public MotionCurve Curve(Motion motion)
    {
        var value = Value(motion.Curve);
        if (motion.Style)
            return value switch
            {
                "EaseInCubic" => MotionCurve.CubicIn,
                "EaseOutCubic" => MotionCurve.CubicOut,
                "Linear" => MotionCurve.Linear,
                _ => MotionCurve.Both,
            };
        return ParseTrack(value).Curve;
    }

    public void SetDuration(Motion motion, int index, int ms)
    {
        if (
            !Motions.Contains(motion)
            || ms is < 1 or > 60000
            || (uint)index >= motion.Durations.Length
            || motion.Style && Value(motion.Curve) == "None"
        )
            throw new InvalidDataException("Choose 1 to 60000 ms.");
        Change(motion.Durations[index], ms.ToString());
    }

    public void SetCurve(Motion motion, MotionCurve curve)
    {
        if (!Motions.Contains(motion) || !curve.Valid)
            throw new InvalidDataException("Invalid curve.");
        if (motion.Style)
        {
            var style =
                curve == MotionCurve.Linear ? "Linear"
                : curve == MotionCurve.CubicIn ? "EaseInCubic"
                : curve == MotionCurve.CubicOut ? "EaseOutCubic"
                : curve == MotionCurve.Both ? "EaseInOut"
                : throw new InvalidDataException("Use a style transition preset.");
            Change(motion.Curve, style);
        }
        else if (curve != Curve(motion))
        {
            SetTrack(motion, Track(motion) with { Curve = curve });
        }
    }

    private static bool Plain(SyntaxNode node) =>
        node.DescendantTrivia()
            .All(t =>
                t.IsKind(SyntaxKind.WhitespaceTrivia) || t.IsKind(SyntaxKind.EndOfLineTrivia)
            );

    private static int? Milliseconds(ExpressionSyntax value, int scale) =>
        value is LiteralExpressionSyntax { Token.Value: int n } && n > 0 && n <= 60000 / scale
            ? n * scale
            : null;

    private void ReadAnimations(SyntaxNode root)
    {
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (
                call.Expression is not MemberAccessExpressionSyntax member
                || member.Name.Identifier.Text != "AnimateToAsync"
            )
                continue;
            var args = call.ArgumentList.Arguments;
            if (
                args.Count is < 2 or > 4
                || args[1].NameColon?.Name.Identifier.Text is not (null or "duration")
                || args[1].Expression
                    is not InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax time,
                        ArgumentList.Arguments: [var amount]
                    } duration
                || time.Expression.ToString()
                    is not ("TimeSpan" or "System.TimeSpan" or "global::System.TimeSpan")
                || amount.NameColon != null
            )
                continue;
            var scale = time.Name.Identifier.Text switch
            {
                "FromMilliseconds" => 1,
                "FromSeconds" => 1000,
                _ => 0,
            };
            if (scale == 0)
                continue;
            var ease = args.FirstOrDefault(a =>
                a.NameColon?.Name.Identifier.Text == "easing"
            )?.Expression;
            if (ease == null && args.Count >= 3 && args[2].NameColon == null)
                ease = args[2].Expression;
            if (ease != null && (!Plain(ease) || MotionTrack.Read(ease) == null))
                continue;
            var values = new List<(ExpressionSyntax Expr, int Ms, string Label)>();
            if (Milliseconds(amount.Expression, scale) is int ms && Plain(duration))
                values.Add((duration, ms, "Duration (ms)"));
            else if (
                scale == 1
                && amount.Expression is ConditionalExpressionSyntax condition
                && Milliseconds(condition.WhenTrue, 1) is int yes
                && Milliseconds(condition.WhenFalse, 1) is int no
            )
            {
                values.Add((condition.WhenTrue, yes, $"{condition.Condition} (ms)"));
                values.Add((condition.WhenFalse, no, "Otherwise (ms)"));
            }
            else
                continue;
            var fields = new List<Field>();
            foreach (var value in values)
            {
                var field = new Field(
                    value.Label,
                    value.Expr.GetFirstToken(),
                    60000,
                    value.Ms.ToString()
                );
                durations.Add(field, value.Expr.Span);
                fields.Add(field);
            }
            var curve = new Field(
                "Easing",
                ease?.GetFirstToken() ?? member.Name.GetFirstToken(),
                -1,
                ease?.ToString() ?? ""
            );
            Motions.Add(
                new(
                    member.Expression.ToString(),
                    curve,
                    ease?.Span ?? new TextSpan(duration.Span.End, 0),
                    fields.ToArray()
                )
            );
        }
    }

    // Only rewrite the exact transition shape Studio emits. Preserve user-defined
    // property masks, expressions, comments and other transition implementations.
    private void ReadTransition(ObjectCreationExpressionSyntax node, SyntaxNode chain, int id)
    {
        var span = new TextSpan(node.Span.End, 0);
        var style = "None";
        int ms = 300;
        for (SyntaxNode? step = node; step != null && step != chain; step = step.Parent)
        {
            if (
                step is not MemberAccessExpressionSyntax member
                || member.Name.Identifier.Text != "Transition"
            )
                continue;
            if (style != "None" || member.Parent is not InvocationExpressionSyntax call)
                return;
            span = TextSpan.FromBounds(member.Expression.Span.End, call.Span.End);
            var text = original.ToString(span);
            if (
                call.ArgumentList.Arguments
                    is not [
                        {
                            Expression: ObjectCreationExpressionSyntax
                            {
                                ArgumentList.Arguments: [
                                    {
                                        Expression: InvocationExpressionSyntax
                                        {
                                            ArgumentList.Arguments: [var amount]
                                        }
                                    },
                                    _,
                                ]
                            }
                        },
                    ]
                || Milliseconds(amount.Expression, 1) is not int parsed
            )
                return;
            ms = parsed;
            style =
                Enum.GetNames<TransitionEasing>().FirstOrDefault(s => text == TransitionCode(ms, s))
                ?? "None";
            if (style == "None")
                return;
        }
        var token = node.GetFirstToken();
        Motions.Add(
            new(
                node.Type + " transition",
                new("Easing", token, -1, style),
                span,
                [new("Duration (ms)", token, 60000, ms.ToString())],
                id
            )
        );
    }

    private static string TransitionCode(int ms, string style) =>
        $".Transition(new global::DotNative.StyleTransition(global::System.TimeSpan.FromMilliseconds({ms}), easing: global::DotNative.TransitionEasing.{style}))";

    private IEnumerable<TextChange> MotionChanges()
    {
        foreach (var motion in Motions)
        {
            if (motion.Style)
            {
                if (motion.Fields.Any(changes.ContainsKey))
                    yield return new(
                        motion.Span,
                        TransitionCode(Duration(motion), Value(motion.Curve))
                    );
                continue;
            }
            foreach (var field in motion.Durations)
                if (changes.TryGetValue(field, out var value))
                    yield return new(
                        durations[field],
                        motion.Durations.Length == 1
                            ? $"global::System.TimeSpan.FromMilliseconds({value})"
                            : value
                    );
            if (changes.TryGetValue(motion.Curve, out var code))
                yield return new(motion.Span, (motion.Span.IsEmpty ? ", easing: " : "") + code);
        }
    }
}
