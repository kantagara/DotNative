namespace DotNative.Studio;

public sealed partial class Workspace
{
    public override MenuBar BuildMenu()
    {
        if (closing.Value)
            return new MenuBar(
                new Menu(
                    "File",
                    new MenuItem("Cancel Close", () => ResolveClose(null)).Shortcut(Key.Escape)
                )
            );
        if (settingsOpen.Value)
            return new MenuBar(
                new Menu(
                    "File",
                    new MenuItem(
                        "Close Settings",
                        () =>
                        {
                            if (settingsOpen.Value)
                                ToggleSettings();
                        }
                    ).Shortcut(Key.Escape)
                ),
                new Menu(
                    "Edit",
                    new MenuItem("Settings…", ToggleSettings)
                        .Shortcut(Key.Comma, Modifier.Primary)
                        .Role(MenuRole.Settings)
                )
            );
        var available =
            !NeedsTheme && !creating.Value && !settingsOpen.Value && snapshot.Value == null;
        var canOpen = available && !Coding && !reviewing.Value;
        var workspace = available && !AtHome && !browsing.Value;
        var editing = workspace && !Coding && !reviewing.Value && !running.Value;
        var dirty = sourceFile?.Design.Dirty ?? TempoDirty;
        var canSave = workspace && (Coding || (dirty && review.Value == null));
        const Modifier primary = Modifier.Primary;
        const Modifier shifted = primary | Modifier.Shift;
        const Modifier layout = primary | Modifier.Alt;

        return new MenuBar(
            new Menu(
                "File",
                new MenuItem("New Project…", BeginProject)
                    .Shortcut(Key.N, primary)
                    .Enabled(canOpen),
                new MenuItem("Open Project…", PickProjectAsync)
                    .Shortcut(Key.O, primary)
                    .Enabled(canOpen),
                new MenuItem("Open Folder…", PickFolderAsync)
                    .Shortcut(Key.O, shifted)
                    .Enabled(canOpen),
                new MenuItem("Save", SaveDocument).Shortcut(Key.S, primary).Enabled(canSave),
                new MenuItem("Settings…", ToggleSettings)
                    .Shortcut(Key.Comma, primary)
                    .Role(MenuRole.Settings)
                    .Enabled(!NeedsTheme && !creating.Value)
            ),
            new Menu(
                "Edit",
                new MenuItem("Undo", UndoDocument)
                    .Shortcut(Key.Z, primary)
                    .Role(MenuRole.Undo)
                    .Enabled(editing && (sourceFile?.CanUndo ?? document.CanUndo)),
                new MenuItem("Redo", RedoDocument)
                    .Shortcut(Key.Z, shifted)
                    .Role(MenuRole.Redo)
                    .Enabled(editing && (sourceFile?.CanRedo ?? document.CanRedo))
            ),
            new Menu(
                "View",
                new MenuItem("Code", OpenCode).Shortcut(Key.K, shifted).Enabled(editing),
                new MenuItem("Narrow Outline", () => Resize(false, Width(false) - 16))
                    .Shortcut(Key.LeftBracket, layout)
                    .Role(MenuRole.Layout)
                    .Enabled(editing),
                new MenuItem("Widen Outline", () => Resize(false, Width(false) + 16))
                    .Shortcut(Key.RightBracket, layout)
                    .Role(MenuRole.Layout)
                    .Enabled(editing),
                new MenuItem("Narrow Inspector", () => Resize(true, Width(true) - 16))
                    .Shortcut(Key.Minus, layout)
                    .Role(MenuRole.Layout)
                    .Enabled(editing),
                new MenuItem("Widen Inspector", () => Resize(true, Width(true) + 16))
                    .Shortcut(Key.Equal, layout)
                    .Role(MenuRole.Layout)
                    .Enabled(editing),
                new MenuItem("Reset Panes", ResetPanes)
                    .Shortcut(Key.D0, layout)
                    .Role(MenuRole.Layout)
                    .Enabled(editing)
            )
        );
    }

    private void UndoDocument()
    {
        if (InProject)
            History(false);
        else
            Undo();
    }

    private void RedoDocument()
    {
        if (InProject)
            History(true);
        else
            Redo();
    }

    private void ResetPanes()
    {
        leftWidth.Value = 220;
        rightWidth.Value = 278;
    }

    internal void OpenPath(string? path)
    {
        if (closing.Value || NeedsTheme || Coding || settingsOpen.Value || snapshot.Value != null)
            return;
        if (reviewing.Value)
            return;
        if (creating.Value)
        {
            if (path != null)
                newParent.Value = path;
            return;
        }
        if (path == null)
            Browse();
        else
        {
            LoadProject(path);
            if (!AtHome && sourceMessage.Value != "" && sourceFile == null)
                browsing.Value = true;
        }
    }

    internal void SaveDocument()
    {
        if (reviewing.Value)
        {
            ResolveReview(true);
            return;
        }
        if (Coding)
        {
            CloseCode(true);
            if (Coding)
                return;
        }
        if (sourceFile is { } file)
        {
            SourceAction(() =>
            {
                file.Save();
                reviewing.Value = false;
                SyncScene(file.Design);
                sourceMessage.Value = "Saved";
            });
        }
        else if (!InProject && review.Value == null)
        {
            dragKey = null;
            SaveTempo();
        }
    }
}
