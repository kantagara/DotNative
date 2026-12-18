using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DotNative.Studio;

internal sealed partial class SourceDesign
{
    internal sealed record Link(
        string From,
        string Trigger,
        Field Action,
        TextSpan Span,
        Dictionary<string, string> Options
    );

    internal List<Link> Links { get; } = [];

    public void Connect(Link link, string choice)
    {
        if (!Links.Contains(link) || !link.Options.ContainsKey(choice))
            throw new InvalidDataException("Choose a listed connection.");
        Change(link.Action, choice);
    }

    private void ReadFlow(SyntaxNode root)
    {
        void Add(
            SyntaxNode node,
            string from,
            string trigger,
            string key,
            Dictionary<string, string> choices,
            TextSpan? range = null
        )
        {
            var span = range ?? node.Span;
            if (Links.Any(l => l.Span.OverlapsWith(span)))
                return;
            Links.Add(
                new(from, trigger, new("Destination", node.GetFirstToken(), -1, key), span, choices)
            );
        }

        foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            var owner = type.Identifier.ValueText;
            var navigator = type
                .ParameterList?.Parameters.FirstOrDefault(p => p.Type?.ToString() == "Navigator")
                ?.Identifier.Text;
            Dictionary<string, string> Destinations(string title)
            {
                var options = new Dictionary<string, string>();
                foreach (
                    var name in type.DescendantNodes()
                        .OfType<GenericNameSyntax>()
                        .Where(m =>
                            m.Identifier.Text is "PushAsync" or "PresentAsync"
                            && m.Parent is MemberAccessExpressionSyntax ma
                            && ma.Expression.ToString() == navigator
                        )
                        .Select(m => m.TypeArgumentList.Arguments.FirstOrDefault())
                        .OfType<IdentifierNameSyntax>()
                        .Select(x => x.ToString())
                        .Distinct()
                )
                {
                    options["Push · " + name] = $"{navigator}.PushAsync<{name}>({title})";
                    options["Popup · " + name] =
                        $"{navigator}.PresentAsync<{name}, object>({title})";
                }
                return options;
            }
            if (navigator != null)
            {
                var targets = Destinations("");
                foreach (
                    var button in type.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                )
                {
                    if (
                        targets.Count == 0
                        || button.Ancestors().OfType<ClassDeclarationSyntax>().First() != type
                        || button.Type.ToString() != "Button"
                        || button.ArgumentList?.Arguments is not { Count: 2 } parameters
                        || parameters[1].Expression
                            is not ParenthesizedLambdaExpressionSyntax lambda
                        || lambda.Block is not { Statements.Count: 0 } block
                        || block.ToString().Trim() is not ("{}" or "{ }")
                        || lambda.ParameterList.Parameters.Count != 0
                        || lambda.AsyncKeyword != default
                    )
                        continue;
                    var choices = targets.ToDictionary(k => k.Key, k => "{ _ = " + k.Value + "; }");
                    choices["Unassigned"] = block.ToString();
                    Add(
                        block,
                        owner,
                        parameters[0].Expression.GetFirstToken().ValueText,
                        "Unassigned",
                        choices
                    );
                }
            }

            foreach (var call in type.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Ancestors().OfType<ClassDeclarationSyntax>().First() != type)
                    continue;
                var args = call.ArgumentList.Arguments;
                if (
                    owner is "LoginScreen" or "RegistrationScreen" or "RegistrationCodeScreen"
                    && call.Expression.ToString() == "NavigateAuth"
                    && args.Count == 1
                    && args[0].Expression is MemberAccessExpressionSyntax auth
                    && auth.Expression.ToString() == "ApplicationScreen"
                    && auth.Name.ToString()
                        is "Landing"
                            or "Login"
                            or "Registration"
                            or "RegistrationCode"
                )
                {
                    var routes = new[] { "Landing", "Login", "Registration", "RegistrationCode" };
                    Add(
                        auth.Name,
                        owner,
                        "NavigateAuth",
                        auth.Name.ToString(),
                        routes.ToDictionary(n => n, n => n)
                    );
                }
                if (
                    call.Expression is not MemberAccessExpressionSyntax member
                    || navigator == null
                    || member.Expression.ToString() != navigator
                    || member.Name is not GenericNameSyntax method
                    || method.TypeArgumentList.Arguments.FirstOrDefault()
                        is not IdentifierNameSyntax target
                    || args.Count > 1
                    || args.Any(a =>
                        a.Expression is not LiteralExpressionSyntax
                        || a.NameColon != null && a.NameColon.Name.ToString() != "title"
                    )
                    || call.DescendantTrivia()
                        .Any(t =>
                            !t.IsKind(SyntaxKind.WhitespaceTrivia)
                            && !t.IsKind(SyntaxKind.EndOfLineTrivia)
                        )
                )
                    continue;
                var push = method.Identifier.Text == "PushAsync" && method.Arity == 1;
                var popup =
                    method.Identifier.Text == "PresentAsync"
                    && method.Arity == 2
                    && method.TypeArgumentList.Arguments[1].ToString() == "object"
                    && (args.Count == 0 || args[0].NameColon != null);
                if (!push && !popup)
                    continue;
                // Only rewrite fire-and-forget or awaited statement contexts. A
                // result consumed by business logic must retain its original type.
                if (
                    call.Parent is not AwaitExpressionSyntax { Parent: ExpressionStatementSyntax }
                    && call.Parent
                        is not AssignmentExpressionSyntax
                        {
                            Left: IdentifierNameSyntax { Identifier.Text: "_" }
                        }
                    && call.Parent
                        is not ParenthesizedLambdaExpressionSyntax
                        {
                            Parent: ArgumentSyntax
                            {
                                Parent: ArgumentListSyntax
                                {
                                    Parent: InvocationExpressionSyntax
                                    {
                                        Expression: MemberAccessExpressionSyntax
                                        {
                                            Name.Identifier.Text: "Run"
                                        }
                                    }
                                }
                            }
                        }
                )
                    continue;
                var title = args.Count == 0 ? "" : "title: " + args[0].Expression;
                var options = Destinations(title);
                Add(call, owner, "Navigate", (push ? "Push · " : "Popup · ") + target, options);
            }
            if (owner == "LandingScreen")
                foreach (
                    var button in type.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                )
                    if (
                        button.Type.ToString() == "Button"
                        && button.ArgumentList?.Arguments is { Count: 2 } args
                        && args[1].Expression is IdentifierNameSyntax handler
                        && handler.Identifier.Text is "OpenLogin" or "OpenRegistration"
                    )
                        Add(
                            handler,
                            owner,
                            button
                                .Initializer?.Expressions.FirstOrDefault()
                                ?.GetLastToken()
                                .ValueText
                                ?? "Tap",
                            handler.Identifier.Text[4..],
                            new() { ["Login"] = "OpenLogin", ["Registration"] = "OpenRegistration" }
                        );

            if (owner != "AppRoutes")
                continue;
            foreach (var callback in type.DescendantNodes().OfType<SimpleLambdaExpressionSyntax>())
            {
                if (
                    callback.Parameter.Identifier.Text != "saved"
                    || callback.Block is not { } block
                    || callback.Parent?.Parent?.Parent is not ObjectCreationExpressionSyntax page
                    || page.Type.ToString() != "GameEditorScreen"
                )
                    continue;
                var statements = block.Statements;
                if (
                    statements.Count is not (2 or 4)
                    || statements.Last().ToString() != "QueueRefresh(saved.Id, false);"
                )
                    continue;
                var first = statements[0];
                var pad = new string(
                    ' ',
                    first.GetLocation().GetLineSpan().StartLinePosition.Character
                );
                var newline = original.ToString().Contains("\r\n") ? "\r\n" : "\n";
                var code = string.Join(
                    newline + pad,
                    "var success = new GameSavedPopup(ui, saved.IsEdit, Host.CloseFeature);",
                    "Host.OpenFeature(success);",
                    "success.Enter();"
                );
                var span = TextSpan.FromBounds(first.SpanStart, statements[^2].Span.End);
                const string close = "Host.CloseFeature();";
                var text = original.ToString(span);
                if (text != code && text != close)
                    continue;
                Add(
                    first,
                    "GameEditorScreen",
                    "Save · Success",
                    text == code ? "GameSavedPopup" : "Close editor",
                    new() { ["GameSavedPopup"] = code, ["Close editor"] = close },
                    span
                );
            }
        }
    }

    private IEnumerable<TextChange> FlowChanges()
    {
        foreach (var link in Links)
            if (changes.TryGetValue(link.Action, out var choice))
                yield return new(link.Span, link.Options[choice]);
    }
}
