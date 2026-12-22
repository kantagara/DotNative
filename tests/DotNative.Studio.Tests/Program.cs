using DotNative;
using DotNative.Studio;
using DotNative.Tooling;

if (args is ["--source-recovery-child", var recoveryRoot])
{
    SourceTests.EditThenWait(recoveryRoot);
    return;
}

static void Check(bool ok)
{
    if (!ok)
        throw new Exception("Studio fixture assertion failed.");
}
static void Reject(Action action)
{
    try
    {
        action();
    }
    catch (InvalidOperationException)
    {
        return;
    }
    throw new Exception("Expected rejection.");
}
var sample = new Workspace(TimeProvider.System);
MenuItem Command(string title) =>
    sample.BuildMenu().Menus.SelectMany(g => g.Items).Single(i => i.Title == title);
Check(!Command("Save").IsEnabled && !Command("Undo").IsEnabled);
sample.EditStyle("BarWidth:Mon", 24);
Check(Command("Save").IsEnabled && Command("Undo").IsEnabled && !Command("Redo").IsEnabled);
Command("Undo").InvokeAsync().GetAwaiter().GetResult();
Check(!Command("Save").IsEnabled && Command("Redo").IsEnabled);
Command("Redo").InvokeAsync().GetAwaiter().GetResult();
Check(Command("Save").IsEnabled && Command("Undo").IsEnabled);

var profileDir = Directory.CreateTempSubdirectory();
try
{
    var store = new ThemePreference(profileDir.FullName);
    var editor = new Workspace(TimeProvider.System, store);
    editor.Pick(4, 0);
    editor.EditStyle("BarWidth:Mon", 24, true);
    editor.EditStyle("BarWidth:Mon", 26, true);
    editor.Pick(4, 1);
    editor.EditStyle("BarWidth:Tue", 13);
    editor.EditStyle("BarRadius:Tue", 3);
    Check(!File.Exists(store.TempoPath));
    editor.SaveDocument();
    var reloaded = new Workspace(TimeProvider.System, store);
    Check(
        reloaded.ChartSource == editor.ChartSource
            && reloaded.ChartSource.Contains("\"Mon\" => 26")
            && reloaded.ChartSource.Contains("\"Tue\" => 13")
    );
    File.WriteAllText(store.TempoPath, "external");
    editor.SaveDocument();
    Check(File.ReadAllText(store.TempoPath) == "external");
}
finally
{
    profileDir.Delete(true);
}
var doc = ChartDocument.Open();
var original = doc.Source;
var edit = doc.Propose("Padding", 12);
Check(
    doc.Source == original
        && edit.Before.Trim() == ".Padding(22)"
        && edit.After.Trim() == ".Padding(12)"
);
Reject(() => doc.Apply(edit with { Value = 14 }));
doc.Apply(edit);
Check(
    doc.Source == original.Replace(".Padding(22)", ".Padding(12)") && doc.Read("CornerRadius") == 22
);
Reject(() => doc.Apply(edit));
doc.Undo();
Check(doc.Source == original && !doc.CanUndo);
Reject(() => doc.Apply(edit));
var complex = new ChartDocument(original.Replace(".Padding(22)", ".Padding(11 + 11)"));
Reject(() => complex.Propose("Padding", 12));
var annotated = new ChartDocument(original.Replace(".Padding(22)", ".Padding(/* gap */ 22)"));
annotated.Apply(annotated.Propose("Padding", 12));
Check(annotated.Source.Contains(".Padding(/* gap */ 12)"));
Console.WriteLine("PASS Studio chart diff, approval, undo, comments and expression rejection");

var clock = new ManualTime();
var workspace = new Workspace(clock);
var state = workspace.Handle(new("read"));
Check(state.Value == 22 && state.Line > 0);
var propose = new DotNative.Tooling.StudioRequest(
    "propose",
    state.Session,
    state.Version,
    "Padding",
    12
);
Check(workspace.Handle(propose with { Session = "other" }).ProposalId == null);
Check(workspace.Handle(propose with { Property = "Spacing" }).ProposalId == null);
var proposal = workspace.Handle(propose);
var apply = new DotNative.Tooling.StudioRequest(
    "apply",
    state.Session,
    state.Version,
    ProposalId: proposal.ProposalId
);
Check(workspace.Handle(apply).Status.Contains("Approval required"));
workspace.Approve(proposal.ProposalId!);
clock.Now = clock.Now.AddMinutes(3);
Check(workspace.Handle(apply).Status.Contains("expired"));
var second = workspace.Handle(propose);
workspace.Approve(second.ProposalId!);
Check(workspace.Handle(apply).Status.Contains("Unknown"));
apply = apply with { ProposalId = second.ProposalId };
Check(workspace.Handle(apply).Version == 1);
Check(workspace.Handle(apply).Status.Contains("Stale"));
Check(workspace.Handle(new("read")).Value == 12);
Console.WriteLine("PASS Studio session, selection, approval, expiry, tampering and replay");

var layers = new Workspace(clock);
var chartState = layers.Handle(new("read"));
var change = layers.Handle(new("propose", chartState.Session, 0, "Padding", 12));
layers.Approve(change.ProposalId!);
layers.Pick(2);
Check(layers.Handle(new("read")) is { Property: "TotalSize", Value: 40 });
Check(
    layers.Handle(new("apply", chartState.Session, 0, ProposalId: change.ProposalId)).Version == 0
);
layers.Pick(4);
Check(layers.Handle(new("read")) is { Property: "BarWidth", Value: 23 });
var days = ChartDocument.Open();
var tue = days.Propose("BarWidth:Tue", 15);
Check(tue.After.Contains("\"Tue\" => 15"));
days.Apply(tue);
days.Apply(days.Propose("BarWidth:Fri", 16));
days.Apply(days.Propose("BarWidth", 21));
Check(
    days.Read("BarWidth:Tue") == 15
        && days.Read("BarWidth:Mon") == 21
        && days.Read("BarWidth:Fri") == 16
);
days.Undo();
Check(days.Read("BarWidth:Sun") == 23);
days.Redo();
days.Apply(days.Propose("BarWidth:Tue", 21));
Check(!days.HasOverride("BarWidth:Tue") && days.HasOverride("BarWidth:Fri"));
days.Apply(days.Propose("BarWidth:Fri", 21));
days.Apply(days.Propose("BarWidth", 23));
Check(days.Source == original);
days.Apply(days.Propose("DaySize:Sat", 16));
Check(days.Read("DaySize:Sat") == 16 && days.Read("DaySize:Tue") == 12);
var method = days.MethodText("DaySize");
var preview = days.PreviewMethod("DaySize", method.Replace("=> 16", "=> 18"));
Check(preview.Read("DaySize:Sat") == 18 && days.Read("DaySize:Sat") == 16);
days.Commit(preview);
days.Undo();
Check(days.Read("DaySize:Sat") == 16);
var fixture = ChartDocument.Open();
foreach (
    var (name, initial, next) in new (string, int, int)[]
    {
        ("HeadingSize", 15, 18),
        ("CountSize", 15, 12),
        ("TotalSize", 40, 50),
        ("DaySize", 12, 14),
        ("BarGap", 9, 6),
        ("BarWidth", 23, 13),
        ("BarRadius", 7, 2),
        ("CornerRadius", 22, 12),
        ("Spacing", 6, 7),
        ("Padding", 22, 12),
    }
)
{
    Check(fixture.Read(name) == initial);
    fixture.Apply(fixture.Propose(name, next));
    Check(fixture.Read(name) == next);
    fixture.Undo();
    Check(fixture.Source == original && fixture.Read(name) == initial);
}
var source = new VStack(new Text("old")).Padding(22).WithKey("identity");
Element[] children = [new Text("new")];
var copy = source.WithChildren(children);
children[0] = new Text("later");
Check(
    copy.Key == source.Key
        && copy.Style == source.Style
        && copy.Children[0] is Text { Value: "new" }
        && source.Children[0] is Text { Value: "old" }
);
Console.WriteLine(
    "PASS layer selection, invalidation, ten literal edits and immutable stack copies"
);

var redo = ChartDocument.Open();
redo.Apply(redo.Propose("Padding", 12));
redo.Undo();
Check(redo.CanRedo);
redo.Redo();
Check(!redo.CanRedo && redo.Expression("Padding") == ".Padding(12)");
redo.Undo();
redo.Apply(redo.Propose("Spacing", 5));
Check(!redo.CanRedo);
Console.WriteLine("PASS redo, source expression and branching history");

var temp = Directory.CreateTempSubdirectory("studio-theme-");
try
{
    var settings = new ThemePreference(temp.FullName);
    var first = new Workspace(clock, settings);
    Check(first.NeedsTheme);
    first.PreviewTheme(false);
    Check(first.NeedsTheme && settings.Load() == null);
    first.ConfirmTheme();
    Check(first.AtHome && first.Recent.Length == 0);
    var folder = Path.Combine(temp.FullName, "Sample");
    Directory.CreateDirectory(folder);
    File.WriteAllText(
        Path.Combine(folder, "App.cs"),
        "class App { object Build()=>new Text(\"Hello\"); }"
    );
    first.LoadProject(folder);
    first.LoadProject(folder);
    Check(!first.AtHome && first.Recent.Length == 1);
    var reopened = new Workspace(clock, settings);
    Check(!reopened.NeedsTheme && !reopened.IsDark && reopened.AtHome);
    Check(reopened.Recent.Single() == folder);
    reopened.RememberProject(folder, true);
    Check(settings.LoadRecent().Length == 0 && File.Exists(Path.Combine(folder, "App.cs")));
    reopened.ChooseTheme(true);
    var third = new Workspace(clock, settings);
    Check(!third.NeedsTheme && third.IsDark);
    third.SetOptions(new(true, true, true));
    var persisted = new Workspace(clock, settings);
    Check(persisted.Options == new EditorOptions(true, true, true) && persisted.IsDark);
    File.WriteAllText(Path.Combine(temp.FullName, "editor.txt"), "999");
    Check(new Workspace(clock, settings).Options == default);
    File.WriteAllText(Path.Combine(temp.FullName, "theme.txt"), "bad-data");
    Check(new Workspace(clock, settings).NeedsTheme);
    Check(!new ThemePreference("").Save(true));
}
finally
{
    temp.Delete(true);
}
Console.WriteLine("PASS first launch, light and dark preferences, invalid and unavailable storage");

var chartFixture = ChartDocument.Open();
var marker =
    Array.FindIndex(chartFixture.Source.Split('\n'), s => s.Trim() == ".TrackSource()") + 1;
var picked = new PreviewNode(
    1,
    null,
    0,
    "VStack",
    "App",
    22,
    6,
    22,
    0,
    new(0, 0, 375, 200),
    new("App.cs", marker, "Chart")
);
var frame = new PreviewSnapshot("session", "mac", "42", [picked], 1);
Check(chartFixture.CanOpenChart(frame, picked, frame));
Check(!chartFixture.CanOpenChart(frame, picked, frame with { Revision = "43" }));
Check(!chartFixture.CanOpenChart(frame, picked, frame with { SessionId = "other" }));
Check(!chartFixture.MatchesChart(frame with { Nodes = [picked, picked with { Id = 2 }] }, picked));
Check(!chartFixture.MatchesChart(frame, picked with { Padding = 12 }));
SourceTests.Run();
MotionTests.Run();
FlowTests.Run();

sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}
