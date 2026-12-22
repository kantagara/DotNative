using DotNative.Tooling;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNative.Studio;

// The trusted Tempo fixture has a single fluent return chain. Do not infer a
// source binding from the rendered node's name or current numeric value.
internal sealed class ChartDocument
{
    internal sealed record Change(
        long Version,
        string Property,
        int Value,
        string Before,
        string After
    );

    private readonly Stack<SyntaxNode> history = new(),
        future = new();
    public bool CanRedo => future.Count > 0;
    private SyntaxNode root;
    public long Version { get; private set; }
    public bool CanUndo => history.Count > 0;
    public string Source => root.ToFullString();

    public static ChartDocument Open()
    {
        using var reader = new StreamReader(
            typeof(ChartDocument).Assembly.GetManifestResourceStream("Tempo.cs")!
        );
        return new(reader.ReadToEnd());
    }

    public ChartDocument(string source)
    {
        root = CSharpSyntaxTree.ParseText(source).GetRoot();
        if (root.ContainsDiagnostics)
            throw new InvalidDataException("Incomplete C# method. Check syntax.");
    }

    internal bool MatchesChart(PreviewSnapshot snapshot, PreviewNode node)
    {
        if (
            node.Kind != "VStack"
            || node.Source is not { File: "App.cs", Member: "Chart" } marker
            || node.Padding != Read("Padding")
            || node.Spacing != Read("Spacing")
            || node.CornerRadius != Read("CornerRadius")
            || snapshot.Nodes.Count(n => n.Source == marker) != 1
        )
            return false;
        var lines = root.GetText().Lines;
        return marker.Line > 0
            && marker.Line <= lines.Count
            && lines[marker.Line - 1].ToString().Trim() == ".TrackSource()"
            && marker.Line < Line("Padding");
    }

    internal bool CanOpenChart(PreviewSnapshot before, PreviewNode node, PreviewSnapshot now) =>
        before.SessionId == now.SessionId
        && before.Revision == now.Revision
        && before.SelectedId == now.SelectedId
        && before.Nodes.Contains(node)
        && now.Nodes.Contains(node)
        && MatchesChart(before, node)
        && MatchesChart(now, node);

    internal static (int Min, int Max) Range(string property) =>
        FieldName(property) switch
        {
            "HeadingSize" or "CountSize" or "DaySize" => (9, 24),
            "TotalSize" => (16, 54),
            "BarWidth" => (6, 30),
            "BarRadius" => (0, 15),
            "BarGap" => (0, 24),
            "Spacing" or "Padding" or "CornerRadius" => (0, 40),
            _ => throw new ArgumentException(nameof(property)),
        };

    internal static readonly string[] Days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    internal static string Scoped(string field, int day) =>
        day < 0 ? field : $"{field}:{Days[day]}";

    internal static string FieldName(string property)
    {
        int split = property.IndexOf(':');
        if (split < 0)
            return property;
        var field = property[..split];
        if (
            field is not ("BarWidth" or "BarRadius" or "BarGap" or "DaySize")
            || !Days.Contains(property[(split + 1)..])
        )
            throw new ArgumentException(nameof(property));
        return field;
    }

    private static string? Day(string property) =>
        FieldName(property) == property ? null : property[(property.IndexOf(':') + 1)..];

    private static SyntaxToken Literal(InvocationExpressionSyntax call, int index)
    {
        var expression = call.ArgumentList.Arguments[index].Expression;
        if (
            expression is SwitchExpressionSyntax
            {
                GoverningExpression: IdentifierNameSyntax { Identifier.ValueText: "day" }
            } days
        )
        {
            if (days.Arms.Count < 2 || days.Arms.Last().Pattern is not DiscardPatternSyntax)
                throw new InvalidOperationException("Missing day default.");
            var seen = new HashSet<string>();
            foreach (var arm in days.Arms)
            {
                if (
                    arm.WhenClause != null
                    || arm.Expression is not LiteralExpressionSyntax { Token.Value: int }
                )
                    throw new InvalidOperationException("Computed day style.");
                if (
                    arm != days.Arms.Last()
                    && (
                        arm.Pattern
                            is not ConstantPatternSyntax
                            {
                                Expression: LiteralExpressionSyntax { Token.Value: string day }
                            }
                        || !Days.Contains(day)
                        || !seen.Add(day)
                    )
                )
                    throw new InvalidOperationException("Unknown day pattern.");
            }
            expression = days.Arms.Last().Expression;
        }
        return expression is LiteralExpressionSyntax { Token.Value: int } literal
            ? literal.Token
            : throw new InvalidOperationException("Expected an integer literal.");
    }

    private ExpressionSyntax Argument(string key)
    {
        var literal = (LiteralExpressionSyntax)Find(FieldName(key)).Parent!;
        return literal.Parent is SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax days }
            ? days
            : literal;
    }

    private static Dictionary<string, int> Overrides(ExpressionSyntax expression)
    {
        var values = new Dictionary<string, int>();
        if (expression is SwitchExpressionSyntax days)
            foreach (var arm in days.Arms)
                if (
                    arm.Pattern is ConstantPatternSyntax
                    {
                        Expression: LiteralExpressionSyntax label
                    }
                )
                    values.Add(
                        label.Token.ValueText,
                        (int)((LiteralExpressionSyntax)arm.Expression).Token.Value!
                    );
        return values;
    }

    internal bool HasOverride(string key) =>
        Day(key) is { } day && Overrides(Argument(key)).ContainsKey(day);

    private ExpressionSyntax Replacement(string key, int value)
    {
        var arg = Argument(key);
        var fallback = Read(FieldName(key));
        var overrides = Overrides(arg);
        if (Day(key) is { } day)
        {
            if (value == fallback)
                overrides.Remove(day);
            else
                overrides[day] = value;
        }
        else
        {
            fallback = value;
            foreach (var name in Days)
                if (overrides.TryGetValue(name, out var custom) && custom == fallback)
                    overrides.Remove(name);
        }
        if (overrides.Count == 0)
            return SyntaxFactory
                .LiteralExpression(
                    SyntaxKind.NumericLiteralExpression,
                    SyntaxFactory.Literal(fallback)
                )
                .WithTriviaFrom(arg);
        var arms = Days.Where(overrides.ContainsKey)
            .Select(name => $"\"{name}\" => {overrides[name]}");
        return SyntaxFactory
            .ParseExpression("day switch { " + string.Join(", ", arms) + $", _ => {fallback} }}")
            .WithTriviaFrom(arg);
    }

    // Each rendered bar shares the same source tokens. Resolve only once per document revision.
    private readonly Dictionary<string, SyntaxToken> locations = new();

    private SyntaxToken Find(string property)
    {
        property = FieldName(property);
        if (!locations.TryGetValue(property, out var token))
            locations[property] = token = Resolve(property);
        return token;
    }

    private SyntaxToken Resolve(string property)
    {
        _ = Range(property);
        var bar = property.StartsWith("Bar", StringComparison.Ordinal) || property == "DaySize";
        var method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(m => m.Identifier.ValueText == (bar ? "Bar" : "Chart"));
        if (property.EndsWith("Size", StringComparison.Ordinal))
        {
            var labels = method
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(call =>
                    call.Expression is IdentifierNameSyntax { Identifier.ValueText: "Label" }
                )
                .ToArray();
            if (labels.Length != (bar ? 1 : 3))
                throw new InvalidOperationException("Unexpected Tempo labels.");
            return Literal(
                labels[
                    property switch
                    {
                        "TotalSize" => 1,
                        "CountSize" => 2,
                        _ => 0,
                    }
                ],
                1
            );
        }
        if (bar)
        {
            var name = property switch
            {
                "BarWidth" => "Width",
                "BarGap" => "Spacing",
                _ => "CornerRadius",
            };
            var call = method
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Single(c =>
                    c.Expression is MemberAccessExpressionSyntax member
                    && member.Name.Identifier.ValueText == name
                );
            return Literal(call, 0);
        }
        var expression = method
            .Body!.Statements.OfType<ReturnStatementSyntax>()
            .Single()
            .Expression;
        SyntaxToken? found = null;
        while (
            expression
                is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax member
                } call
        )
        {
            if (member.Name.Identifier.ValueText == property)
            {
                if (
                    found != null
                    || call.ArgumentList.Arguments.Count != 1
                    || call.ArgumentList.Arguments[0].Expression
                        is not LiteralExpressionSyntax { Token.Value: int } literal
                )
                    throw new InvalidOperationException(
                        "Only a single integer literal can be edited."
                    );
                found = literal.Token;
            }
            expression = member.Expression;
        }
        return found ?? throw new InvalidOperationException("Unknown chart property.");
    }

    public int Line(string property) =>
        Find(property).GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    public int Read(string property)
    {
        int fallback = (int)Find(property).Value!;
        return Day(property) is { } day
            ? Overrides(Argument(property)).GetValueOrDefault(day, fallback)
            : fallback;
    }

    public Change Propose(string property, int value)
    {
        var (min, max) = Range(property);
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(nameof(value));
        var token = Argument(property);
        var line = root.SyntaxTree.GetText().Lines.GetLineFromPosition(token.SpanStart);
        string before = line.ToString();
        return new(
            Version,
            property,
            value,
            before,
            before
                .Remove(token.SpanStart - line.Start, token.Span.Length)
                .Insert(token.SpanStart - line.Start, Replacement(property, value).ToString())
        );
    }

    public void Apply(Change edit, bool merge = false)
    {
        if (edit.Version != Version || edit != Propose(edit.Property, edit.Value))
            throw new InvalidOperationException("Stale proposal.");
        var updated = root.ReplaceNode(
            Argument(edit.Property),
            Replacement(edit.Property, edit.Value)
        );
        future.Clear();
        if (!merge || history.Count == 0)
            history.Push(root);
        root = updated;
        locations.Clear();
        Version++;
    }

    public void Undo()
    {
        if (history.TryPop(out var previous))
        {
            future.Push(root);
            root = previous;
            locations.Clear();
            Version++;
        }
    }

    public void Redo()
    {
        if (future.TryPop(out var next))
        {
            history.Push(root);
            root = next;
            locations.Clear();
            Version++;
        }
    }

    public string Expression(string property)
    {
        var argument = Argument(property);
        var call = (InvocationExpressionSyntax)argument.Parent!.Parent!.Parent!;
        return call.Expression is MemberAccessExpressionSyntax member
            ? $".{member.Name}{call.ArgumentList}"
            : call.ToString();
    }

    private MethodDeclarationSyntax Method(string key) =>
        Find(key).Parent!.Ancestors().OfType<MethodDeclarationSyntax>().First();

    internal string MethodText(string key) => Method(key).ToString();

    internal ChartDocument PreviewMethod(string key, string text)
    {
        var method = Method(key);
        var candidate = new ChartDocument(
            Source.Remove(method.SpanStart, method.Span.Length).Insert(method.SpanStart, text)
        );
        string[] keys =
            method.Identifier.ValueText == "Bar"
                ? ["BarWidth", "BarGap", "BarRadius", "DaySize"]
                : ["Padding", "Spacing", "CornerRadius", "HeadingSize", "TotalSize", "CountSize"];
        foreach (var field in keys)
        {
            var (min, max) = Range(field);
            var arg = candidate.Argument(field);
            if (
                arg.ToString().Contains('\n')
                || Overrides(arg).Values.Append(candidate.Read(field)).Any(v => v < min || v > max)
            )
                throw new InvalidDataException(
                    $"{field} needs a single-line value from {min} to {max}."
                );
        }
        SyntaxNode Mask(ChartDocument d) =>
            d.root.ReplaceNodes(
                keys.Select(d.Argument),
                (_, _) => SyntaxFactory.ParseExpression("0")
            );
        if (!Mask(this).IsEquivalentTo(Mask(candidate)))
            throw new InvalidDataException(
                "Tempo supports numeric style edits here. Open a project to edit the full source."
            );
        return candidate;
    }

    internal void Commit(ChartDocument candidate)
    {
        if (candidate.Source == Source)
            return;
        history.Push(root);
        future.Clear();
        root = candidate.root;
        locations.Clear();
        Version++;
    }
}
