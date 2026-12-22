using System.Collections.Immutable;
using DotNative.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

internal static class ComponentStateTests
{
    private const string Children = """
        using DotNative;
        using System;
        class Counter : Component
        {
            readonly State<int> count = new(0);
            public override Element Build() => new Text(count.Value.ToString());
        }
        sealed class Derived : Counter { }
        sealed class Editor : Component
        {
            State<string> Draft { get; } = new State<string>("");
        }
        sealed class Label : Component { }
        sealed class Panel : Component { public Element? Content { get; init; } }
        sealed class Controlled(State<int> source) : Component
        {
            readonly State<int> state = source;
            static readonly State<int> shared = new(0);
        }

        """;

    public static void Register(Action<string, Action> run)
    {
        run(
            "DNUI001 reports a stateful child at the construction site",
            () =>
                Verify(
                    """
                    class Parent : Component
                    {
                        public override Element Build() => new VStack(new Counter(), new Label());
                    }
                    """,
                    "new Counter()"
                )
        );
        run(
            "DNUI001 recognizes inherited state, properties and target-typed construction",
            () =>
                Verify(
                    """
                    class Parent : Component
                    {
                        public override Element Build(BuildContext context)
                        {
                            Derived child = new();
                            return new VStack(child, new Editor());
                        }
                    }
                    """,
                    "new()",
                    "new Editor()"
                )
        );
        run(
            "DNUI001 allows retained, stateless, deferred and controlled children",
            () =>
                Verify(
                    """
                    class Parent : Component
                    {
                        readonly Counter child = new();
                        readonly State<int> value = new(0);
                        Counter? lazy;
                        public override Element Build()
                        {
                            Func<Element> create = () => new Editor();
                            Element Factory() => new Counter();
                            return new VStack(child, new Label(), lazy ??= new Counter(), new Controlled(value));
                        }
                        public Element Build(int n) => new Counter();
                    }
                    class Other { public virtual Element Build() => new Label(); }
                    class Unrelated : Other { public override Element Build() => new Editor(); }
                    """
                )
        );
        run(
            "DNUI001 allows caches filled behind a check",
            () =>
                Verify(
                    """
                    class Parent : Component
                    {
                        readonly System.Collections.Generic.Dictionary<int, Counter> rows = new();
                        Counter? first;
                        Element? second;
                        Counter Third { get; set; } = null!;
                        public override Element Build()
                        {
                            if (first is null)
                                first = new Counter();
                            if (Third == null)
                            {
                                Third = new();
                            }
                            if (!rows.TryGetValue(1, out var row))
                                rows[1] = row = new Counter();
                            return new VStack(first, second ?? (second = new Editor()), Third, row);
                        }
                    }
                    """
                )
        );
        run(
            "DNUI001 reports fields replaced on every build and conditional children",
            () =>
                Verify(
                    """
                    class Parent : Component
                    {
                        readonly State<bool> open = new(false);
                        Counter? child;
                        public override Element Build()
                        {
                            child = new Counter();
                            Element? local = null;
                            if (open.Value)
                                local = new Panel { Content = new Derived() };
                            return new VStack(child, local ?? new Label(), open.Value ? new Editor() : new Label());
                        }
                    }
                    """,
                    "new Counter()",
                    "new Derived()",
                    "new Editor()"
                )
        );
    }

    private static void Verify(string source, params string[] expected)
    {
        var compilation = TestCompilation.Create([("Test.cs", Children + source)]);
        foreach (var d in compilation.GetDiagnostics())
            Check.True(d.Severity != DiagnosticSeverity.Error, d.ToString());
        var diagnostics = compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new ComponentStateAnalyzer()))
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();
        foreach (var d in diagnostics)
        {
            Check.Equal("DNUI001", d.Id);
            Check.Equal(DiagnosticSeverity.Warning, d.Severity);
        }
        Check.Sequence(
            expected,
            diagnostics
                .OrderBy(d => d.Location.SourceSpan.Start)
                .Select(d => d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan))
        );
    }
}
