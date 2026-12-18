namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> flowFilter = new(false);
    private readonly State<int> connection = new(-1);
    private string? shownScene;

    private void SelectConnection(SourceDesign design, int index)
    {
        StopLive();
        playback?.Stop();
        connection.Value = index;
        simulating.Value = false;
        arrived.Value = false;
        camera.Value = FlowViewport.Default;
        wire.Value = null;
        routePage.Value =
            index < 0
                ? 0
                : Array.IndexOf(
                    design.Links[index].Options.Keys.ToArray(),
                    design.Value(design.Links[index].Action)
                ) / 2;
        shownScene = null;
        SyncScene(design);
    }

    private void SyncScene(SourceDesign design)
    {
        if (
            connection.Value < 0
            || ui == null
            || Path.GetFileName(project?.Project) != "FaliNamIgrac.csproj"
        )
            return;
        var link = design.Links[connection.Value];
        routePage.Value = Array.IndexOf(link.Options.Keys.ToArray(), design.Value(link.Action)) / 2;
        var scene = design.Value(link.Action) switch
        {
            "GameSavedPopup" => "saved",
            "Login" => "route",
            "Registration" => "register",
            "Landing" => "orbit",
            _ => null,
        };
        if (scene == shownScene)
            return;
        shownScene = scene;
        StopLive();
        if (scene == null)
            return;
        playback?.SnapTo(1);
        StartLive(scene);
    }

    private Element FlowEditor(SourceDesign design, float width, float height)
    {
        var link = design.Links[connection.Value];
        var target = design.Value(link.Action);
        var sources = new List<Element> { Type("Actions", 15, Ink, true), Rule() };
        for (var i = 0; i < design.Links.Count; i++)
        {
            var index = i;
            var item = design.Links[i];
            sources.Add(
                ActionButton(
                    item.Trigger + "  ·  " + item.Action.Line,
                    () => SelectConnection(design, index),
                    i == connection.Value
                )
            );
        }
        var choices = new List<Element> { Type("Destination", 15, Ink, true), Rule() };
        foreach (var choice in link.Options.Keys)
            choices.Add(
                ActionButton(
                    choice,
                    () => UpdateSource(() => design.Connect(link, choice)),
                    choice == target
                )
            );
        if (link.Trigger == "Save · Success")
        {
            choices.Add(Rule());
            choices.Add(Type("On failure the editor stays open.", 13, Muted));
            choices.Add(Type("QueueRefresh runs after either success action.", 13, Muted));
        }
        var narrow = width < 900;
        var boardWidth = narrow ? Math.Max(290, width) : width - 430;
        var boardHeight = narrow ? 530 : height;
        var controls = new List<Element>
        {
            ActionButton(
                "−",
                () => camera.Value = camera.Value.Zoom(.82f, System.Numerics.Vector2.Zero)
            ),
            Type($"{camera.Value.Scale:P0}", 12, Ink),
            ActionButton(
                "+",
                () => camera.Value = camera.Value.Zoom(1.22f, System.Numerics.Vector2.Zero)
            ),
            ActionButton("Fit", () => camera.Value = FlowViewport.Default),
            new Spacer(),
        };
        if (link.Options.Count > 2)
        {
            var pages = (link.Options.Count + 1) / 2;
            controls.Add(
                ActionButton(
                    $"{routePage.Value + 1} / {pages}  ›",
                    () => routePage.Value = (routePage.Value + 1) % pages
                )
            );
        }
        var percent = playback?.Value ?? 1;
        if (live.Value)
            client?.Seek(percent * percent * (3 - 2 * percent));
        var body = new List<Element>();
        if (simulating.Value)
        {
            var name = arrived.Value ? target : link.From;
            var picture = arrived.Value && live.Value ? frame.Value : Thumbnail(name);
            var size = Math.Min(boardHeight - 152, (boardWidth - 32) * 812 / 375);
            void Advance()
            {
                if (playback?.IsAnimating == true)
                    playback.Stop();
                arrived.Value = !arrived.Value;
                if (arrived.Value && live.Value)
                    Play(600);
            }
            body.Add(
                new VStack(
                    Type(Caption(name), 14, Ink, true),
                    FrameCard(name, picture, size * 375 / 812, size, true).OnTap(Advance),
                    ActionButton(arrived.Value ? "Back" : link.Trigger, Advance, true)
                )
                    .Height(boardHeight - 68)
                    .Width(boardWidth)
                    .Spacing(12)
                    .MainAlignment(MainAxisAlignment.Center)
                    .CrossAlignment(CrossAxisAlignment.Center)
            );
        }
        else
        {
            body.Add(Row(controls.ToArray()).Height(56).Padding(12, 0));
            body.Add(FlowCanvas(design, boardWidth, boardHeight - 124));
        }
        if (live.Value)
            body.Add(
                Row(
                        ActionButton(
                            playback?.IsAnimating == true ? "Stop" : "Replay",
                            () =>
                            {
                                if (simulating.Value)
                                    arrived.Value = true;
                                Play(600);
                            },
                            true
                        ),
                        new Slider(percent, v => playback?.SnapTo(v), 0, 1)
                            .Grow()
                            .FlexBasis(0)
                            .Height(24)
                            .Semantics(label: "Flow time"),
                        Type(
                            failed.Value ? "Preview unavailable"
                                : frame.Value == null ? "Loading"
                                : "FNI destination",
                            12,
                            Muted
                        )
                    )
                    .Padding(12, 0)
                    .Height(68)
            );
        else
            body.Add(
                Row(Type(link.Trigger + "  →  " + target, 12, Ink, true)).Padding(14, 0).Height(68)
            );
        if (design.Dirty)
        {
            choices.Add(Rule());
            choices.Add(Type("Pending C#", 13, Ink, true));
            foreach (
                var change in design.Links.Where(l =>
                    design.Value(l.Action) != design.SavedValue(l.Action)
                )
            )
                choices.Add(Type(change.Options[design.Value(change.Action)], 12, Muted));
        }
        choices.Insert(0, Type(link.Trigger, 13, Blue, true));
        choices.Insert(0, Type(link.From, 14, Ink, true));
        sources.Add(Rule());
        sources.Add(Type("Screens", 14, Ink, true));
        if (project != null)
        {
            if (flowFiles == null)
                sources.Add(
                    ActionButton(
                        "Find screens",
                        () => SourceAction(() => flowFiles = project.AnimationFiles(true))
                    )
                );
            else
                foreach (var file in flowFiles)
                    sources.Add(
                        ActionButton(
                            Path.GetFileNameWithoutExtension(file),
                            () => OpenFlowFile(file),
                            sourceFile?.Name == file
                        )
                    );
        }
        var center = new VStack(body.ToArray())
            .Width(boardWidth)
            .Height(boardHeight)
            .BackgroundColor(Stage);
        var left = new VStack(sources.ToArray()).Spacing(10).Padding(14);
        var right = new VStack(choices.ToArray()).Spacing(10).Padding(14);
        if (narrow)
            return new ScrollView(new VStack(center, right, left)).Height(height);
        return new HStack(
            new ScrollView(left).Width(198).Height(height),
            center,
            new ScrollView(right).Width(232).Height(height)
        ).Height(height);
    }

    private string[]? flowFiles;

    private void OpenFlowFile(string file)
    {
        if (sourceFile?.Design.Dirty == true)
        {
            sourceMessage.Value = "Review pending edits before changing screens.";
            return;
        }
        LoadSource(file);
        if (sourceFile?.Name == file && sourceFile.Design.Links.Count > 0 && connection.Value < 0)
            SelectConnection(sourceFile.Design, 0);
    }
}
