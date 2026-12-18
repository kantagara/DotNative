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
            throw new InvalidDataException("Invalid fixture.");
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
        property switch
        {
            "HeadingSize" or "CountSize" or "DaySize" => (9, 24),
            "TotalSize" => (16, 54),
            "BarWidth" => (6, 30),
            "BarRadius" => (0, 15),
            "BarGap" => (0, 24),
            "Spacing" or "Padding" or "CornerRadius" => (0, 40),
            _ => throw new ArgumentException(nameof(property)),
        };

    private static SyntaxToken Literal(InvocationExpressionSyntax call, int index) =>
        call.ArgumentList.Arguments[index].Expression
            is LiteralExpressionSyntax { Token.Value: int } literal
            ? literal.Token
            : throw new InvalidOperationException("Expected an integer literal.");

    // Each rendered bar shares the same source tokens. Resolve only once per document revision.
    private readonly Dictionary<string, SyntaxToken> locations = new();

    private SyntaxToken Find(string property)
    {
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

    public int Read(string property) => (int)Find(property).Value!;

    public Change Propose(string property, int value)
    {
        var (min, max) = Range(property);
        if (value < min || value > max)
            throw new ArgumentOutOfRangeException(nameof(value));
        var token = Find(property);
        var line = root.SyntaxTree.GetText().Lines.GetLineFromPosition(token.SpanStart);
        string before = line.ToString();
        return new(
            Version,
            property,
            value,
            before,
            before
                .Remove(token.SpanStart - line.Start, token.Span.Length)
                .Insert(token.SpanStart - line.Start, SyntaxFactory.Literal(value).Text)
        );
    }

    public void Apply(Change edit)
    {
        if (edit.Version != Version || edit != Propose(edit.Property, edit.Value))
            throw new InvalidOperationException("Stale proposal.");
        var token = Find(edit.Property);
        var updated = root.ReplaceToken(
            token,
            SyntaxFactory.Literal(edit.Value).WithTriviaFrom(token)
        );
        future.Clear();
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
        var token = Find(property);
        return
            token.Parent?.Parent?.Parent?.Parent is InvocationExpressionSyntax call
            && call.Expression is MemberAccessExpressionSyntax m
            ? $".{m.Name}{call.ArgumentList}"
            : $"Label(…, {token.Text}, …)";
    }
}
