using DotNative;
using DotNative.Studio;
using DotNative.Tooling;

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
    first.ChooseTheme(false);
    var reopened = new Workspace(clock, settings);
    Check(!reopened.NeedsTheme && !reopened.IsDark);
    reopened.ChooseTheme(true);
    var third = new Workspace(clock, settings);
    Check(!third.NeedsTheme && third.IsDark);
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
