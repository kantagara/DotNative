namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> home = new(false);
    private readonly State<string[]> recent = new([]);
    private readonly State<string> searchProject = new("");
    internal bool AtHome => home.Value;
    internal string[] Recent => recent.Value;

    private static bool SameProject(string a, string b) =>
        string.Equals(
            a,
            b,
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal
        );

    internal void RememberProject(string path, bool remove = false)
    {
        var previous = recent.Value.Where(p => !SameProject(p, path));
        recent.Value = (remove ? previous : previous.Prepend(path)).Take(20).ToArray();
        if (preference?.SaveRecent(recent.Value) == false)
            sourceMessage.Value = "Could not save recent projects.";
    }

    private void ShowProjects()
    {
        RequestSwitch(OpenProjectsHome);
    }

    private void OpenProjectsHome()
    {
        LeaveProject();
        searchProject.Value = "";
        home.Value = true;
    }

    private Element ProjectHome(float width, float height)
    {
        var compact = width < 670;
        var side = compact ? 0 : 215;
        var pad = compact ? 16 : 34;
        var body = new List<Element>
        {
            Row(
                    Type("Projects", 23, Ink, true),
                    new Spacer(),
                    StartAction("Open Folder…", () => _ = PickFolderAsync()),
                    StartAction("Open Project…", () => _ = PickProjectAsync()),
                    StartAction("New Project…", BeginProject, true)
                )
                .Height(44),
            new TextField(searchProject.Value, text => searchProject.Value = text)
            {
                Placeholder = "Search projects",
            }
                .Height(36)
                .BackgroundColor(Paper)
                .TextColor(Ink)
                .CornerRadius(6)
                .FontSize(EditorSize(14))
                .Semantics(label: "Search projects"),
        };
        if (sourceMessage.Value != "")
            body.Add(Type(sourceMessage.Value, 13, Removed));
        if (saveFailed.Value)
            body.Add(Type("Theme could not be saved.", 13, Removed));
        body.Add(Type("Recent projects", 13, Muted, true).Margin(0, 12, 0, 0));
        var paths = recent
            .Value.Where(p => p.Contains(searchProject.Value, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (paths.Length == 0)
            body.Add(
                Type(
                        recent.Value.Length == 0
                            ? "Open a folder or .csproj to get started."
                            : "No projects match your search.",
                        14,
                        Muted
                    )
                    .Margin(0, 6, 0, 16)
            );
        foreach (var path in paths)
        {
            var title = path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(path)
                : Path.GetFileName(path);
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var location =
                user.Length > 0
                && path.StartsWith(user + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    ? "~" + path[user.Length..]
                    : path;
            body.Add(
                Row(
                        Row(
                                Mark("file", Blue, 20),
                                new VStack(Type(title, 15, Ink, true), Type(location, 12, Muted))
                                    .Spacing(4)
                                    .Grow()
                                    .FlexBasis(0)
                            )
                            .Grow()
                            .FlexBasis(0)
                            .Semantics(label: "Open " + title)
                            .OnTap(() => LoadProject(path)),
                        StartAction("Open", () => LoadProject(path))
                            .Semantics(label: "Open " + title),
                        StartAction("Remove", () => RememberProject(path, true))
                            .Semantics(label: "Remove " + title + " from recent projects")
                    )
                    .Padding(0, 5)
            );
        }
        body.Add(Rule());
        body.Add(Type("Samples", 13, Muted, true));
        body.Add(
            Row(
                Mark("bars", Blue, 20),
                new VStack(
                    Type("Tempo", 15, Ink, true),
                    Type("Weekly activity chart", 12, Muted)
                ).Spacing(4),
                new Spacer(),
                StartAction(
                    "Open sample",
                    () =>
                    {
                        home.Value = false;
                        sourceMessage.Value = "";
                    }
                )
            )
        );
        if (compact)
            body.Add(SettingsButton());
        var list = new ScrollView(new VStack(body.ToArray()).Spacing(14).Padding(pad, 28))
            .Width(width - side)
            .Height(height)
            .BackgroundColor(Surface);
        if (compact)
            return list;
        return new HStack(
            new VStack(
                Row(
                        Row(Mark("logo", Color.White, 19))
                            .Padding(6)
                            .CornerRadius(7)
                            .BackgroundColor(Accent),
                        Type("DotNative Studio", 15, Ink, true)
                    )
                    .Margin(0, 10, 0, 24),
                Row(Mark("layers", Blue, 16), Type("Projects", 14, Blue, true))
                    .Padding(12, 10)
                    .CornerRadius(6)
                    .BackgroundColor(Tint),
                new Spacer(),
                SettingsButton()
            )
                .Width(side)
                .Height(height)
                .Padding(15, 20)
                .BackgroundColor(Stage),
            list
        ).Height(height);
    }
}
