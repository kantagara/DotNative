namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> browsing = new(false),
        reviewing = new(false);
    private readonly State<string> location = new(
        Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_OPEN") ?? ""
    );
    private readonly State<string> sourceMessage = new(""),
        filter = new("");
    private readonly State<int> sourceSelection = new(0),
        sourceRevision = new(0);
    private SourceProject? project;
    private SourceFile? sourceFile;
    private bool InProject => browsing.Value || sourceFile != null;

    private void Browse()
    {
        Cancel();
        StopLive();
        playback?.Stop();
        browsing.Value = true;
        sourceMessage.Value = "";
        filter.Value = "";
    }

    private void SourceAction(Action action)
    {
        sourceMessage.Value = "";
        try
        {
            action();
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            sourceMessage.Value = ex.Message;
        }
        sourceRevision.Value++;
    }

    internal void LoadProject(string path) =>
        SourceAction(() =>
        {
            if (sourceFile?.Design.Dirty == true)
                throw new InvalidDataException("Review pending edits before changing projects.");
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException("Enter a project folder or .csproj path.");
            var opened = new SourceProject(path);
            Cancel();
            sourceFile = null;
            project = opened;
            flowFiles = null;
            animationFiles.Value = null;
            flowFilter.Value = false;
            location.Value = opened.Project;
            browsing.Value = true;
            filter.Value = "";
        });

    internal void LoadSource(string relative) =>
        SourceAction(() =>
        {
            if (project == null || sourceFile?.Design.Dirty == true)
                throw new InvalidDataException("Review pending edits before switching files.");
            var file = project.Open(relative);
            sourceFile = file;
            SelectMotion(file.Design.Motions.FirstOrDefault(m => !m.Style));
            var flowOnly = file.Design.Layers.Count == 0 && file.Design.Motions.Count == 0;
            SelectConnection(
                file.Design,
                (flowFilter.Value || flowOnly) && file.Design.Links.Count > 0 ? 0 : -1
            );
            sourceSelection.Value = 0;
            reviewing.Value = false;
            browsing.Value = false;
        });

    private void LeaveProject()
    {
        project = null;
        sourceFile = null;
        browsing.Value = false;
        reviewing.Value = false;
        sourceMessage.Value = "";
        sourceRevision.Value++;
    }

    private Element ProjectBrowser(float width, float height)
    {
        var controls = new List<Element>
        {
            Row(
                Mark("file", Blue, 20),
                Type("Open project", 19, Ink, true),
                new Spacer(),
                ActionButton(
                    sourceFile == null ? "Back to Tempo" : "Back to editor",
                    () =>
                    {
                        if (sourceFile == null)
                            LeaveProject();
                        else
                            browsing.Value = false;
                    }
                )
            ),
            Type("Project folder or .csproj path", 13, Muted),
            Row(
                new TextField(location.Value, value => location.Value = value)
                {
                    Placeholder = "Paste an absolute path",
                }
                    .Grow()
                    .FlexBasis(0)
                    .TextColor(Ink)
                    .BackgroundColor(Paper)
                    .CornerRadius(5)
                    .Height(36)
                    .Semantics(label: "Project path"),
                ActionButton("Open", () => LoadProject(location.Value), true)
            ),
        };
        if (sourceMessage.Value.Length > 0)
            controls.Add(Type(sourceMessage.Value, 13, Removed));
        if (project != null)
        {
            controls.Add(Rule());
            controls.Add(
                Row(
                    Type(Path.GetFileName(project.Project), 14, Ink, true),
                    new Spacer(),
                    Type(
                        project.Files.Length == 1 ? "1 file" : $"{project.Files.Length} files",
                        12,
                        Muted
                    )
                )
            );
            controls.Add(
                new TextField(filter.Value, v => filter.Value = v)
                {
                    Placeholder = "Filter source files",
                }
                    .TextColor(Ink)
                    .BackgroundColor(Paper)
                    .CornerRadius(5)
                    .Height(34)
            );
            controls.Add(
                Row(
                    ActionButton(
                        "All files",
                        () =>
                        {
                            animationFiles.Value = null;
                            flowFilter.Value = false;
                        },
                        animationFiles.Value == null
                    ),
                    ActionButton(
                        "Animations",
                        () =>
                            SourceAction(() =>
                            {
                                animationFiles.Value = project.AnimationFiles();
                                flowFilter.Value = false;
                            }),
                        animationFiles.Value != null && !flowFilter.Value
                    ),
                    ActionButton(
                        "Flow",
                        () =>
                            SourceAction(() =>
                            {
                                animationFiles.Value = flowFiles = project.AnimationFiles(true);
                                flowFilter.Value = true;
                            }),
                        flowFilter.Value
                    )
                )
            );
            var matches = (animationFiles.Value ?? project.Files)
                .Where(f => f.Contains(filter.Value, StringComparison.OrdinalIgnoreCase))
                .Take(101)
                .ToArray();
            foreach (var name in matches.Take(100))
                controls.Add(
                    Row(Mark("file"), Type(name).Grow().FlexBasis(0), Mark("right", Dim, 13))
                        .Padding(10, 7)
                        .BackgroundColor(Paper)
                        .CornerRadius(5)
                        .OnTap(() => LoadSource(name))
                );
            if (matches.Length > 100)
                controls.Add(Type("Showing 100 files. Type to narrow the list.", 12, Muted));
            if (matches.Length == 0)
                controls.Add(Type("No matching source files.", 13, Muted));
        }
        return new ScrollView(
            new VStack(Panel(controls.ToArray()).Width(Math.Max(260, Math.Min(640, width - 36))))
                .CrossAlignment(CrossAxisAlignment.Center)
                .Padding(0, 32)
                .MinHeight(height)
        )
            .HeightPercent(100)
            .BackgroundColor(Stage);
    }

    private void UpdateSource(Action action)
    {
        action();
        if (sourceFile != null)
            SyncScene(sourceFile.Design);
        if (activeMotion.Value is { Style: true } m && sourceFile?.Design.Value(m.Curve) == "None")
            SelectMotion(null);
        sourceRevision.Value++;
        sourceMessage.Value = "";
    }

    private Element ReviewSource(SourceFile file, float width, float height)
    {
        var design = file.Design;
        var rows = new List<Element>
        {
            Type("Review changes", 19, Ink, true),
            Type(Path.Combine(project!.Root, file.Name), 13, Muted),
            Rule(),
        };
        foreach (var (owner, field) in design.ReviewFields)
        {
            if (design.SavedValue(field) == design.Value(field))
                continue;
            rows.Add(Type($"{owner}  ·  {field.Name}  ·  line {field.Line}", 13, Ink, true));
            rows.Add(
                Type(
                    "−  " + (design.SavedValue(field) == "" ? "Default" : design.SavedValue(field)),
                    14,
                    Removed
                )
            );
            rows.Add(Type("+  " + design.Value(field), 14, Added));
        }
        if (sourceMessage.Value.Length > 0)
            rows.Add(Type(sourceMessage.Value, 13, Removed));
        rows.Add(
            Row(
                ActionButton(
                    "Back",
                    () =>
                    {
                        reviewing.Value = false;
                        SyncScene(design);
                    }
                ),
                ActionButton(
                    "Discard edits",
                    () =>
                        SourceAction(() =>
                        {
                            sourceFile = null;
                            browsing.Value = true;
                            sourceSelection.Value = 0;
                            reviewing.Value = false;
                        })
                ),
                new Spacer(),
                ActionButton(
                    "Save file",
                    () =>
                        SourceAction(() =>
                        {
                            file.Save();
                            SyncScene(design);
                            reviewing.Value = false;
                            sourceMessage.Value = "Saved";
                        }),
                    true
                )
            )
        );
        return new ScrollView(
            new VStack(Panel(rows.ToArray()).Width(Math.Max(300, Math.Min(640, width - 36))))
                .CrossAlignment(CrossAxisAlignment.Center)
                .Padding(0, 32)
                .MinHeight(height)
        )
            .HeightPercent(100)
            .BackgroundColor(Stage);
    }

    private Element ModeTabs(SourceDesign design, float width)
    {
        var flow = connection.Value >= 0;
        var animation = design.Motions.FirstOrDefault(m => !m.Style);
        var scene = activeMotion.Value is { } current
            ? FniPreviewClient.Scene(project?.Project, sourceFile?.Name, current.Name)
            : null;
        var tabs = new List<Element>();
        if (design.Layers.Count > 0)
            tabs.Add(
                ActionButton(
                        "Design",
                        () =>
                        {
                            SelectConnection(design, -1);
                            SelectMotion(null);
                        },
                        !flow && activeMotion.Value == null
                    )
                    .Width(84)
            );
        if (design.Links.Count > 0)
            tabs.Add(
                ActionButton(
                        "Flow",
                        () =>
                        {
                            if (flow)
                            {
                                simulating.Value = false;
                                arrived.Value = false;
                            }
                            else
                                SelectConnection(design, 0);
                        },
                        flow && !simulating.Value
                    )
                    .Width(84)
            );
        if (animation != null)
            tabs.Add(
                ActionButton(
                        "Animate",
                        () =>
                        {
                            SelectConnection(design, -1);
                            SelectMotion(animation);
                        },
                        !flow && activeMotion.Value != null && !live.Value
                    )
                    .Width(84)
            );
        if (flow || scene != null && ui != null)
            tabs.Add(
                ActionButton(
                        "Preview",
                        () =>
                        {
                            if (flow)
                            {
                                simulating.Value = true;
                                arrived.Value = false;
                            }
                            else if (scene != null && !live.Value)
                                StartLive(scene);
                        },
                        flow ? simulating.Value : live.Value
                    )
                    .Width(84)
            );
        return width >= 900
            ? Row(tabs.ToArray()).Width(Math.Max(0, tabs.Count * 92 - 8))
            : new VStack();
    }

    private Element ProjectEditor(float width, float height)
    {
        _ = sourceRevision.Value;
        if (browsing.Value || sourceFile == null)
            return ProjectBrowser(width, height);
        var file = sourceFile;
        if (reviewing.Value)
            return ReviewSource(file, width, height);
        var design = file.Design;
        void Switch(Action action)
        {
            StopLive();
            shownScene = null;
            playback?.Stop();
            if (design.Dirty)
                reviewing.Value = true;
            else
                action();
        }
        var bar = Row(
                ActionButton("Files", () => Switch(Browse)).Width(70),
                Type(file.Name + (design.Dirty ? "  •" : ""), 13, Ink, true).Grow().FlexBasis(0),
                ModeTabs(design, width),
                Tool(dark.Value ? "sun" : "moon", "Switch theme", () => ChooseTheme(!dark.Value)),
                Tool("undo", "Undo", () => UpdateSource(design.Undo), false, design.CanUndo),
                Tool("redo", "Redo", () => UpdateSource(design.Redo), false, design.CanRedo),
                ActionButton(
                    design.Dirty ? "Review" : "Reload",
                    () => Switch(() => LoadSource(file.Name)),
                    design.Dirty
                )
            )
            .Padding(12, 8)
            .Height(52)
            .BackgroundColor(Surface)
            .BorderBottom(new(1, Edge));
        var bottom = Row(
                Type(Path.GetFileName(project!.Project), 12, Muted),
                new Spacer(),
                Type(
                    sourceMessage.Value != "" ? sourceMessage.Value
                        : design.Dirty ? "Unsaved changes"
                        : connection.Value >= 0 ? "Flow"
                        : activeMotion.Value != null ? "Motion preview"
                        : "Static preview",
                    12,
                    Muted
                )
            )
            .Padding(12, 0)
            .Height(29)
            .BackgroundColor(Surface)
            .BorderTop(new(1, Edge));
        var compact = width < 900;
        var header = new VStack(
            bar,
            compact ? ModeTabs(design, 1000) : new VStack()
        ).BackgroundColor(Surface);
        var h = Math.Max(280, height - (compact ? 129 : 81));
        if (connection.Value >= 0)
            return new VStack(header, FlowEditor(design, width, h), bottom).BackgroundColor(
                Surface
            );
        Element timeline = new VStack();
        if (activeMotion.Value is { } motion)
        {
            timeline = Timeline(design, motion, width);
            h = Math.Max(260, h - TimelineHeight);
        }
        budget = width >= 930 ? width - 14 - 395 : 0;
        if (budget == 0)
            return new ScrollView(
                new VStack(
                    header,
                    SourceOutline(design),
                    SourceCanvas(design, width, 440),
                    timeline,
                    SourceProperties(design),
                    bottom
                ).BackgroundColor(Surface)
            ).HeightPercent(100);
        var left = Math.Min(leftWidth.Value, budget - MinRight);
        var right = Math.Min(rightWidth.Value, budget - left);
        return new VStack(
            bar,
            new HStack(
                new ScrollView(SourceOutline(design)).Width(left).Height(h),
                Grip(false, h),
                SourceCanvas(design, width - left - right - 14, h).Grow().FlexBasis(0),
                Grip(true, h),
                activeMotion.Value is { } editing
                && h >= (editing.Durations.Length == 1 ? 480 : 595)
                    ? (Element)SourceProperties(design).Width(right).Height(h)
                    : new ScrollView(SourceProperties(design)).Width(right).Height(h)
            ),
            timeline,
            bottom
        )
            .HeightPercent(100)
            .BackgroundColor(Surface);
    }
}
