namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly State<bool> creating = new(false);
    private readonly State<string> newName = new("MyApp"),
        newParent = new(DefaultFolder());
    private readonly State<string?> newId = new(null);

    private static string DefaultFolder()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(documents)
            ? documents
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    private void BeginProject()
    {
        if (Coding || NeedsTheme || settingsOpen.Value || snapshot.Value != null)
            return;
        RequestSwitch(CreateProjectForm);
    }

    private void CreateProjectForm()
    {
        sourceMessage.Value = "";
        creating.Value = true;
    }

    private string ApplicationId =>
        newId.Value ?? "com.example." + newName.Value.Trim().ToLowerInvariant();

    internal void CreateProject(string parent, string name, string id)
    {
        SourceAction(() =>
        {
            if (sourceFile?.Design.Dirty == true)
                throw new InvalidDataException("Save pending edits before creating a project.");
            var path = ProjectTemplate.Create(parent.Trim(), name.Trim(), id.Trim());
            creating.Value = false;
            LoadProject(path);
            if (project?.Project == path)
                LoadSource("App.cs");
        });
    }

    private Element NewProject(float width, float height)
    {
        TextField Input(string title, string value, Action<string> change) => new TextField(
                value,
                v =>
                {
                    sourceMessage.Value = "";
                    change(v);
                }
            ).Semantics(label: title).FontSize(EditorSize(14)).TextColor(Ink).BackgroundColor(Paper).CornerRadius(5).Height(36);
        var folder = Input("Location", newParent.Value, v => newParent.Value = v);
        var items = new List<Element>
        {
            Type("New Project", 22, Ink, true),
            Type("DotNative App   ·   C#   ·   .NET 10", 13, Muted),
            Rule(),
            Type("Name", 13, Ink, true),
            Input("Name", newName.Value, v => newName.Value = v),
            Type("Location", 13, Ink, true),
            filePicker != null
                ? Row(
                    folder.Grow().FlexBasis(0),
                    StartAction("Browse…", () => _ = ChoosePath(true, true))
                )
                : folder,
            Type("Application ID", 13, Ink, true),
            Input("Application ID", ApplicationId, v => newId.Value = v),
            Type(Path.Combine(newParent.Value, newName.Value), 12, Muted),
        };
        if (sourceMessage.Value != "")
            items.Add(Type(sourceMessage.Value, 13, Removed));
        items.Add(
            Row(
                new Spacer(),
                StartAction(
                    "Cancel",
                    () =>
                    {
                        creating.Value = false;
                        sourceMessage.Value = "";
                    }
                ),
                StartAction(
                    "Create",
                    () => CreateProject(newParent.Value, newName.Value, ApplicationId),
                    true
                )
            )
        );
        return new ScrollView(
            new VStack(
                new VStack(items.ToArray())
                    .Spacing(12)
                    .Width(Math.Clamp(width - 40, 270, 540))
                    .Padding(26)
                    .CornerRadius(10)
                    .BackgroundColor(Surface)
            )
                .Padding(0, 24)
                .MinHeight(height)
                .MainAlignment(MainAxisAlignment.Center)
                .CrossAlignment(CrossAxisAlignment.Center)
        )
            .HeightPercent(100)
            .BackgroundColor(Stage);
    }
}
