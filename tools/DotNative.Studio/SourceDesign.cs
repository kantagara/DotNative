using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DotNative.Studio;

// Bind controls to original token spans, never to a line or to matching text.
// All edits stay relative to the same immutable source, including across saves.
internal sealed partial class SourceDesign
{
    internal sealed record Field(string Name, SyntaxToken Token, int Max, string? Initial = null)
    {
        public string Start => Initial ?? Token.ValueText;
        public bool IsText => Max == 0;
        public int Line => Token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }

    internal sealed record Layer(
        string Kind,
        int Line,
        string? Caption,
        List<Field> Fields,
        List<int> Children
    );

    private sealed record Edit(Field Field, string Before, string After);

    private readonly SourceText original;
    private readonly List<Edit> edits = [];
    private int cursor;
    private readonly Dictionary<Field, string> changes = new();
    private Dictionary<Field, string> saved = new();
    internal string? CodeBaseline { get; set; }
    internal bool CodeChanged => CodeBaseline != null && Render() != CodeBaseline;
    internal Action? OnEdit;

    internal void Branch()
    {
        edits.RemoveRange(cursor, edits.Count - cursor);
    }

    public bool Dirty =>
        CodeBaseline != null
            ? CodeChanged
            : changes.Count != saved.Count
                || changes.Any(x => saved.GetValueOrDefault(x.Key) != x.Value);
    public bool CanUndo => cursor > 0;
    public bool CanRedo => cursor < edits.Count;
    public List<Layer> Layers { get; } = [];
    public List<int> Roots { get; } = [];

    public string Value(Field field) => changes.GetValueOrDefault(field, field.Start);

    public string SavedValue(Field field) => saved.GetValueOrDefault(field, field.Start);

    public void MarkSaved()
    {
        saved = new(changes);
        CodeBaseline = null;
    }

    internal static SyntaxNode Validate(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var error = root.GetDiagnostics()
            .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
        if (error != null)
            throw new InvalidDataException(
                $"C# syntax error at line {error.Location.GetLineSpan().StartLinePosition.Line + 1}."
            );
        return root;
    }

    public SourceDesign(string source)
    {
        var root = Validate(source);
        original = root.GetText();
        ReadAnimations(root);
        ReadFlow(root);
        var containers = new Dictionary<int, int>();
        foreach (var node in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            var kind = node.Type.GetLastToken().ValueText;
            if (
                kind
                is not (
                    "VStack"
                    or "HStack"
                    or "Text"
                    or "Button"
                    or "PrimaryButton"
                    or "Spacer"
                    or "ScrollView"
                    or "TextField"
                    or "Image"
                )
            )
                continue;
            if (Layers.Count == 500)
                throw new InvalidDataException("More than 500 layers in this file.");
            var fields = new List<Field>();
            var first = node.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
            string? caption = null;
            if (kind is "Text" or "Button" or "PrimaryButton" or "TextField")
            {
                if (
                    first is LiteralExpressionSyntax literal
                    && literal.Token.IsKind(SyntaxKind.StringLiteralToken)
                    && literal.Token.Text.StartsWith('"')
                    && !literal.Token.Text.Contains('\n')
                )
                {
                    caption = literal.Token.ValueText;
                    fields.Add(new("Text", literal.Token, 0));
                }
                else
                    caption = first?.ToString() ?? kind;
            }
            SyntaxNode chain = node;
            while (
                chain.Parent is MemberAccessExpressionSyntax member
                && member.Expression == chain
                && member.Parent is InvocationExpressionSyntax call
            )
            {
                chain = call;
                var name = member.Name.Identifier.ValueText;
                var max = name switch
                {
                    "Width" or "Height" => 2048,
                    "FontSize" => 120,
                    "Padding" or "Spacing" or "CornerRadius" => 256,
                    _ => 0,
                };
                if (
                    max > 0
                    && call.ArgumentList.Arguments
                        is [{ Expression: LiteralExpressionSyntax number }]
                    && number.Token.Value is int n
                    && n >= 0
                    && n <= max
                    && number.Token.Text.All(char.IsAsciiDigit)
                )
                    fields.Add(new(name, number.Token, max));
            }
            int id = Layers.Count;
            if (kind is "VStack" or "HStack" or "Text" or "Button" or "TextField" or "Image")
                ReadTransition(node, chain, id);
            if (
                chain.Parent
                    is ArgumentSyntax { Parent.Parent: ObjectCreationExpressionSyntax parent }
                && containers.TryGetValue(parent.SpanStart, out var parentId)
            )
                Layers[parentId].Children.Add(id);
            else
                Roots.Add(id);
            if (kind is "HStack" or "VStack" or "ScrollView")
                containers.Add(node.SpanStart, id);
            Layers.Add(
                new(
                    kind,
                    node.GetLocation().GetLineSpan().StartLinePosition.Line + 1,
                    caption,
                    fields,
                    []
                )
            );
        }
    }

    public void Set(Field field, string value)
    {
        if (
            !Layers.Any(l => l.Fields.Contains(field))
            || value.Length > 4096
            || (
                !field.IsText
                && (
                    !value.All(char.IsAsciiDigit)
                    || !int.TryParse(value, out var n)
                    || n > field.Max
                    || (field.Name == "FontSize" && n == 0)
                )
            )
        )
            throw new InvalidDataException("Invalid property value.");
        Change(field, value);
    }

    private void Change(Field field, string value)
    {
        var current = Value(field);
        if (current == value)
            return;
        Branch();
        edits.Add(new(field, current, value));
        cursor++;
        Assign(field, value);
        OnEdit?.Invoke();
    }

    private void Assign(Field field, string value)
    {
        if (value == field.Start)
            changes.Remove(field);
        else
            changes[field] = value;
    }

    public void Undo()
    {
        if (!CanUndo)
            return;
        var edit = edits[--cursor];
        Assign(edit.Field, edit.Before);
    }

    public void Redo()
    {
        if (!CanRedo)
            return;
        var edit = edits[cursor++];
        Assign(edit.Field, edit.After);
    }

    public string Render() =>
        original
            .WithChanges(
                changes
                    .Where(c => c.Key.Initial == null)
                    .Select(c => new TextChange(
                        c.Key.Token.Span,
                        c.Key.IsText ? SyntaxFactory.Literal(c.Value).Text : c.Value
                    ))
                    .Concat(MotionChanges())
                    .Concat(FlowChanges())
                    .OrderBy(change => change.Span.Start)
            )
            .ToString();
}
