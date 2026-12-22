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

    private Action? pendingSwitch;
    internal SourceFile? CurrentFile => sourceFile;
    internal bool ReviewingSource => reviewing.Value;

    private void RequestSwitch(Action? next)
    {
        if (Coding || reviewing.Value)
            return;
        StopLive();
        shownScene = null;
        playback?.Stop();
        if (sourceFile?.Design.Dirty == true)
        {
            pendingSwitch = next;
            sourceMessage.Value = "";
            reviewing.Value = true;
            return;
        }
        if (next != null)
            SourceAction(next);
    }

    internal void CancelSwitch()
    {
        pendingSwitch = null;
        reviewing.Value = false;
        sourceMessage.Value = "";
        if (sourceFile != null)
            SyncScene(sourceFile.Design);
    }

    internal void ResolveReview(bool save)
    {
        if (!reviewing.Value || sourceFile is not { } file)
            return;
        SourceAction(() =>
        {
            // A failed save leaves the diff, buffer and destination available for retry.
            if (save)
                file.Save();
            var next = pendingSwitch;
            pendingSwitch = null;
            reviewing.Value = false;
            next?.Invoke();
            // A failed open throws before the edited file is released.
            if (!save)
                file.DiscardRecovery();
            if (!save && sourceFile == file)
            {
                sourceFile = null;
                browsing.Value = true;
                sourceSelection.Value = 0;
            }
            if (save && next == null)
            {
                SyncScene(file.Design);
                sourceMessage.Value = "Saved";
            }
        });
    }

    private void Browse() => RequestSwitch(OpenBrowser);

    private void OpenBrowser()
    {
        Cancel();
        home.Value = false;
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
        RequestSwitch(() =>
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidDataException("Enter a project folder or .csproj path.");
            var opened = new SourceProject(path);
            Cancel();
            sourceFile = null;
            project = opened;
            home.Value = false;
            RememberProject(opened.Project);
            flowFiles = null;
            animationFiles.Value = null;
            flowFilter.Value = false;
            location.Value = opened.Project;
            browsing.Value = true;
            filter.Value = "";
        });

    internal void LoadSource(string relative, bool flowScreen = false) =>
        RequestSwitch(() =>
        {
            if (project == null)
                throw new InvalidDataException("Open a project first.");
            var file = project.Open(relative);
            if (preference?.RecoveryDirectory is { } directory)
                file.EnableRecovery(
                    directory,
                    sourceFile?.Name != relative || !sourceFile.Design.Dirty
                );
            sourceFile = file;
            SelectMotion(file.Design.Motions.FirstOrDefault(m => !m.Style));
            var flowOnly = file.Design.Layers.Count == 0 && file.Design.Motions.Count == 0;
            SelectConnection(
                file.Design,
                (flowScreen || flowFilter.Value || flowOnly) && file.Design.Links.Count > 0 ? 0 : -1
            );
            sourceSelection.Value = 0;
            reviewing.Value = file.Recovered;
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

    private Element FilePreview(string name)
    {
        var peek = project!.Preview(name);
        var shapes = peek
            .Kinds.Select(
                (kind, i) =>
                    (Element)
                        new VStack()
                            .Height(kind is "Image" or "Button" or "PrimaryButton" ? 8 : 4)
                            .Width(
                                kind is "Button" or "PrimaryButton" ? 46
                                : i % 2 == 0 ? 36
                                : 26
                            )
                            .CornerRadius(2)
                            .BackgroundColor(
                                kind is "Button" or "PrimaryButton" ? Accent
                                : kind == "Image" ? Blue
                                : Dim
                            )
            )
            .ToArray();
        Element thumbnail =
            shapes.Length == 0
                ? Mark(peek.Motion ? "play" : "frame", Blue, 18)
                : new VStack(shapes).Spacing(3);
        return Row(
                new VStack(thumbnail)
                    .Width(66)
                    .Height(52)
                    .BackgroundColor(Surface)
                    .CornerRadius(5)
                    .Padding(8, 4)
                    .MainAlignment(MainAxisAlignment.Center),
                new VStack(Type(name, 13, Ink, true), Type(peek.Title, 12, Muted))
                    .Spacing(4)
                    .Grow()
                    .FlexBasis(0),
                StartAction("Open", () => LoadSource(name)).Semantics(label: "Open " + name)
            )
            .Padding(10, 7)
            .BackgroundColor(Paper)
            .CornerRadius(6);
    }

    private Element ProjectBrowser(float width, float height)
    {
        var controls = new List<Element>
        {
            Row(
                Mark("file", Blue, 20),
                Type("Open project", 19, Ink, true),
                SettingsButton(),
                new Spacer(),
                ActionButton(
                    sourceFile == null ? "Projects" : "Back to editor",
                    () =>
                    {
                        if (sourceFile == null)
                            ShowProjects();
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
                    Placeholder = "Find a file or preview text",
                }
                    .TextColor(Ink)
                    .BackgroundColor(Paper)
                    .CornerRadius(5)
                    .Height(34)
            );
            controls.Add(
                Row(
                    ActionButton(
                        "All UI",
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
                .Where(f =>
                    f.Contains(filter.Value, StringComparison.OrdinalIgnoreCase)
                    || project
                        .Preview(f)
                        .Title.Contains(filter.Value, StringComparison.OrdinalIgnoreCase)
                )
                .Take(101)
                .ToArray();
            foreach (var name in matches.Take(100))
                controls.Add(FilePreview(name));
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

    private void History(bool redo)
    {
        if (sourceFile is not { } file)
            return;
        var before = file.Design;
        file.History(redo);
        if (file.Design != before)
        {
            StopLive();
            SelectMotion(null);
            sourceSelection.Value = 0;
            SelectConnection(file.Design, -1);
        }
        UpdateSource(() => { });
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
            Type(
                pendingSwitch != null ? "Save changes before switching?"
                    : file.Recovered ? "Review recovered changes"
                    : "Review changes",
                19,
                Ink,
                true
            ),
            Type(Path.Combine(project!.Root, file.Name), 13, Muted),
            Rule(),
        };
        if (design.CodeChanged)
        {
            var old = file.Baseline.Split('\n');
            var current = design.Render().Split('\n');
            int start = 0,
                end = 0,
                limit = Math.Min(old.Length, current.Length);
            while (start < limit && old[start] == current[start])
                start++;
            while (end < limit - start && old[^(end + 1)] == current[^(end + 1)])
                end++;
            rows.Add(Type($"C# · line {start + 1}", 13, Ink, true));
            rows.Add(Type(string.Join("\n", old[start..^end].Select(x => "− " + x)), 13, Removed));
            rows.Add(
                Type(string.Join("\n", current[start..^end].Select(x => "+ " + x)), 13, Added)
            );
        }
        else
            foreach (var (owner, field) in design.ReviewFields)
            {
                if (design.SavedValue(field) == design.Value(field))
                    continue;
                rows.Add(Type($"{owner}  ·  {field.Name}  ·  line {field.Line}", 13, Ink, true));
                rows.Add(
                    Type(
                        "−  "
                            + (
                                design.SavedValue(field) == ""
                                    ? "Default"
                                    : design.SavedValue(field)
                            ),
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
                ActionButton(pendingSwitch == null ? "Back" : "Cancel", CancelSwitch),
                ActionButton("Discard edits", () => ResolveReview(false)),
                new Spacer(),
                ActionButton("Save file", () => ResolveReview(true), true)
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
        var bar = Row(
                StartAction("Projects", ShowProjects),
                ActionButton("Files", Browse).Width(62),
                Type(Path.GetFileName(file.Name) + (design.Dirty ? "  •" : ""), 13, Ink, true)
                    .MinWidth(0)
                    .Grow()
                    .FlexBasis(0),
                ActionButton("Code", OpenCode),
                ActionButton("Save", SaveDocument, design.Dirty),
                ModeTabs(design, width),
                SettingsButton(),
                Tool("undo", "Undo", () => History(false), false, file.CanUndo),
                Tool("redo", "Redo", () => History(true), false, file.CanRedo),
                ActionButton(
                    design.Dirty ? "Review" : "Reload",
                    () =>
                    {
                        if (design.Dirty)
                            RequestSwitch(null);
                        else
                            LoadSource(file.Name);
                    },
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
                    file.RecoveryMessage != "" ? file.RecoveryMessage
                        : sourceMessage.Value != "" ? sourceMessage.Value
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
