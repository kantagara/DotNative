using System.Diagnostics;
using System.Text;
using DotNative.Studio;

internal static class SourceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Project source assertion failed.");
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException)
        {
            return;
        }
        throw new Exception("Expected source operation to fail.");
    }

    private static void CheckNavigation(string root, string otherProject)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "Switch"));
        string At(string name) => Path.Combine(folder.FullName, name);
        const string original = "class Page { object Build() => new Text(\"Hello\"); }";
        var edited = original.Replace("Hello", "Edited");
        var external = original.Replace("Hello", "External");
        File.WriteAllText(At("Switch.csproj"), "<Project/>");
        File.WriteAllText(At("First.cs"), original);
        File.WriteAllText(At("Second.cs"), original);
        var close = new Workspace(TimeProvider.System);
        close.LoadProject(folder.FullName);
        close.LoadSource("First.cs");
        Check(
            close.ConfirmCloseAsync(default).IsCompletedSuccessfully
                && close.ConfirmCloseAsync(default).Result
        );
        close.CurrentFile!.ReplaceDesign(SourceFile.Parse(edited));
        var pending = close.ConfirmCloseAsync(default);
        Check(!pending.IsCompleted);
        close.OpenPath(otherProject);
        Check(!close.ReviewingSource && close.CurrentFile!.Design.Dirty);
        var cancel = close.BuildMenu().Menus.Single().Items.Single();
        Check(
            cancel.Gesture
                == new DotNative.MenuShortcut(DotNative.Key.Escape, DotNative.Modifier.None)
        );
        cancel.InvokeAsync().GetAwaiter().GetResult();
        Check(!pending.WaitAsync(TimeSpan.FromSeconds(2)).Result && close.CurrentFile.Design.Dirty);
        pending = close.ConfirmCloseAsync(default);
        File.WriteAllText(At("First.cs"), external);
        close.ResolveClose(true);
        Check(!pending.IsCompleted && File.ReadAllText(At("First.cs")) == external);
        File.WriteAllText(At("First.cs"), original);
        close.ResolveClose(true);
        Check(
            pending.WaitAsync(TimeSpan.FromSeconds(2)).Result
                && File.ReadAllText(At("First.cs")) == edited
        );
        close = new Workspace(TimeProvider.System);
        close.LoadProject(folder.FullName);
        close.LoadSource("First.cs");
        close.CurrentFile!.ReplaceDesign(SourceFile.Parse(original));
        pending = close.ConfirmCloseAsync(default);
        close.ResolveClose(false);
        Check(
            pending.WaitAsync(TimeSpan.FromSeconds(2)).Result
                && File.ReadAllText(At("First.cs")) == edited
        );
        File.WriteAllText(At("First.cs"), original);

        var workspace = new Workspace(TimeProvider.System);
        workspace.LoadProject(folder.FullName);
        workspace.LoadSource("First.cs");
        var first = workspace.CurrentFile!;
        first.ReplaceDesign(SourceFile.Parse(edited));

        workspace.LoadSource("Second.cs");
        Check(workspace.ReviewingSource && workspace.CurrentFile == first);
        workspace.CancelSwitch();
        Check(!workspace.ReviewingSource && first.Design.Dirty && first.CanUndo);
        Check(File.ReadAllText(At("First.cs")) == original);

        workspace.LoadSource("Missing.cs");
        workspace.ResolveReview(false);
        Check(workspace.CurrentFile == first && first.Design.Dirty);
        workspace.LoadSource("Second.cs", flowScreen: true);
        workspace.OpenPath(otherProject); // A late picker result must not replace this switch.
        File.WriteAllText(At("First.cs"), external);
        workspace.SaveDocument();
        Check(workspace.ReviewingSource && workspace.CurrentFile == first && first.Design.Dirty);
        Check(File.ReadAllText(At("First.cs")) == external);

        File.WriteAllText(At("First.cs"), original);
        workspace.SaveDocument();
        Check(!workspace.ReviewingSource && workspace.CurrentFile?.Name == "Second.cs");
        Check(File.ReadAllText(At("First.cs")) == edited);
        workspace.CurrentFile!.ReplaceDesign(SourceFile.Parse(edited));
        workspace.OpenPath(At("Missing.csproj"));
        workspace.ResolveReview(false);
        Check(workspace.CurrentFile is { Name: "Second.cs", Design.Dirty: true });
        workspace.OpenPath(otherProject);
        Check(workspace.ReviewingSource);
        workspace.ResolveReview(false);
        Check(!workspace.ReviewingSource && workspace.CurrentFile == null);
        Check(File.ReadAllText(At("Second.cs")) == original);
        workspace.LoadSource("App.cs");
        Check(workspace.CurrentFile?.Name == "App.cs");
        folder.Delete(true);
        Console.WriteLine("PASS Studio switch cancel, failed open, conflict, retry and discard");
    }

    private static Workspace Recover(string root)
    {
        var profile = new ThemePreference(Path.Combine(root, "profile"));
        Check(profile.Save(false));
        var editor = new Workspace(TimeProvider.System, profile);
        editor.LoadProject(root);
        editor.LoadSource("Page.cs");
        return editor;
    }

    public static void EditThenWait(string root)
    {
        var file = Recover(root).CurrentFile!;
        file.Design.Set(file.Design.Layers[0].Fields.Single(f => f.IsText), "Draft");
        File.WriteAllText(Path.Combine(root, "ready"), "");
        Thread.Sleep(30000);
    }

    private static void CheckRecovery(string parent)
    {
        var root = Directory.CreateDirectory(Path.Combine(parent, "Recovery test")).FullName;
        var path = Path.Combine(root, "Page.cs");
        var copies = Path.Combine(root, "profile", "Recovery");
        const string original = "class Page { object Build() => new Text(\"Hello\"); }";
        var draft = original.Replace("Hello", "Draft");
        var external = original.Replace("Hello", "External");
        File.WriteAllText(Path.Combine(root, "Test.csproj"), "<Project/>");
        File.WriteAllText(path, original, Encoding.UTF8);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
            start.ArgumentList.Add(typeof(SourceTests).Assembly.Location);
        start.ArgumentList.Add("--source-recovery-child");
        start.ArgumentList.Add(root);
        using (var child = Process.Start(start)!)
        {
            try
            {
                Check(
                    SpinWait.SpinUntil(
                        () => child.HasExited || File.Exists(Path.Combine(root, "ready")),
                        15000
                    )
                );
                Check(!child.HasExited);
            }
            finally
            {
                if (!child.HasExited)
                    child.Kill();
                child.WaitForExit();
            }
        }
        var recovered = Recover(root);
        Check(recovered.ReviewingSource && recovered.CurrentFile!.Design.Render() == draft);
        Check(File.ReadAllText(path) == original);
        recovered.CancelSwitch();
        recovered.LoadSource("Missing.cs");
        recovered.ResolveReview(false);
        var retry = Recover(root);
        Check(retry.ReviewingSource);
        retry.ResolveReview(false);
        Check(!Recover(root).ReviewingSource && File.ReadAllText(path) == original);

        var editor = Recover(root).CurrentFile!;
        editor.ReplaceDesign(SourceFile.Parse(draft));
        editor.History(false);
        Check(!Recover(root).ReviewingSource);
        editor.History(true);
        var competing = Recover(root);
        Check(competing.ReviewingSource);
        editor.ReplaceDesign(SourceFile.Parse(original.Replace("Hello", "Latest")));
        competing.ResolveReview(false);
        var latest = Recover(root);
        Check(latest.CurrentFile!.Design.Render().Contains("Latest"));
        latest.SaveDocument();
        Check(!Recover(root).ReviewingSource && File.ReadAllText(path).Contains("Latest"));
        Check(File.ReadAllBytes(path).AsSpan().StartsWith(Encoding.UTF8.Preamble));

        Recover(root).CurrentFile!.ReplaceDesign(SourceFile.Parse(draft));
        File.WriteAllText(path, external);
        var conflict = Recover(root);
        Check(!conflict.ReviewingSource && conflict.CurrentFile!.Design.Render() == external);
        Check(
            File.ReadAllText(Directory.GetFiles(copies, "conflict-*.txt").Single()).EndsWith(draft)
        );
        Check(File.ReadAllText(path) == external);
        conflict.CurrentFile!.ReplaceDesign(SourceFile.Parse(draft));
        File.WriteAllText(Directory.GetFiles(copies, "*.draft").Single(), "broken");
        Check(!Recover(root).ReviewingSource && File.ReadAllText(path) == external);
        Check(Directory.GetFiles(copies, "conflict-*.txt").Length == 2);
        Directory.Delete(root, true);
        Console.WriteLine(
            "PASS killed Studio editing process, recovery, discard, save, stale writer and damaged draft"
        );
    }

    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("studio-project-");
        try
        {
            string At(string path) => Path.Combine(folder.FullName, path);
            var generated = ProjectTemplate.Create(folder.FullName, "Demo.Test", "dev.demo.test");
            Check(File.Exists(generated) && File.ReadAllText(generated).Contains("dev.demo.test"));
            var app = new SourceProject(generated);
            Check(app.Open("App.cs").Design.Layers.Count > 0);
            Check(
                File.ReadAllText(Path.Combine(app.Root, "App.cs")).Contains("namespace Demo.Test;")
            );
            Check(File.Exists(Path.Combine(app.Root, ".gitignore")));
            Check(
                File.ReadAllBytes(
                    Path.Combine(
                        app.Root,
                        "Platform",
                        "Android",
                        "gradle",
                        "wrapper",
                        "gradle-wrapper.jar"
                    )
                )
                    is [80, 75, ..]
            );
            Reject(() => ProjectTemplate.Create(folder.FullName, "Demo.Test", "other.app"));
            Reject(() => ProjectTemplate.Create(folder.FullName, "../outside", "bad.id"));
            Reject(() => ProjectTemplate.Create(folder.FullName, "Valid", "bad/id"));
            Check(File.ReadAllText(generated).Contains("dev.demo.test"));
            CheckNavigation(folder.FullName, generated);
            CheckRecovery(folder.FullName);
            Directory.Delete(app.Root, true);
            File.WriteAllText(At("Demo.csproj"), "<Project/>");
            Directory.CreateDirectory(At("obj"));
            File.WriteAllText(At("obj/Generated.cs"), "");
            File.WriteAllText(At("Skipped.g.cs"), "");
            var file = At("App.cs");
            var source =
                "class App { object Build() => new VStack(\r\n"
                + "new Text(\"Hi\").FontSize(18), // keep\r\n"
                + "new HStack(new Text(name).FontSize(18).Padding(size), new Button(\"Go\", Click)))"
                + ".Spacing(6).Padding(18); }\r\n";
            File.WriteAllText(file, source, Encoding.UTF8);
            File.WriteAllText(At("Service.cs"), "class Service {}");
            File.WriteAllText(At("Invalid.cs"), "class Invalid {");
            File.WriteAllText(At("Generated.cs"), "// <auto-generated/>\n" + source);
            var project = new SourceProject(folder.FullName);
            Check(
                project.Preview("App.cs").Title == "Hi"
                    && project.Preview("App.cs").Kinds is ["Text", "Text", "Button"]
            );
            Check(project.Files is ["App.cs"]);
            Reject(() => project.Open("../App.cs"));
            var workspace = new Workspace(TimeProvider.System);
            workspace.LoadProject(folder.FullName);
            workspace.LoadSource("App.cs");
            Check(workspace.Handle(new("read")).Status == "Open the Tempo editor.");
            var code = project.Open("App.cs");
            Reject(() => SourceFile.Parse("class Broken {"));
            Reject(() => SourceFile.Parse("class Empty {}"));
            code.ReplaceDesign(SourceFile.Parse(source.Replace("Hi", "Live")));
            Check(
                code.Design.Dirty
                    && code.Design.Layers[1].Caption == "Live"
                    && File.ReadAllText(file) == source
            );
            code.History(false);
            Check(!code.Design.Dirty && code.CanRedo);
            code.History(true);
            code.Save();
            Check(!code.Design.Dirty && File.ReadAllText(file).Contains("Live"));
            code.History(false);
            Check(code.Design.Dirty);
            code.Save();
            Check(File.ReadAllText(file) == source);
            var doc = project.Open("App.cs");
            var ui = doc.Design;
            Check(
                ui.Roots is [0]
                    && ui.Layers[0].Children is [1, 2]
                    && ui.Layers[2].Children is [3, 4]
            );
            var size = ui.Layers[3].Fields.Single();
            Check(size.Name == "FontSize" && size.Line == 3);
            Reject(() => ui.Set(size, "1 + 2"));
            Reject(() => ui.Set(size, "999"));
            ui.Set(size, "30");
            var text = ui.Layers[1].Fields[0];
            ui.Set(text, "Ćao \"N\"");
            Check(File.ReadAllText(file) == source && ui.Dirty);
            ui.Undo();
            Check(ui.Value(text) == "Hi");
            ui.Redo();
            doc.Save();
            var expected = source
                .Replace("Hi", "Ćao \\\"N\\\"")
                .Replace("name).FontSize(18)", "name).FontSize(30)");
            Check(
                !ui.Dirty
                    && File.ReadAllText(file) == expected
                    && File.ReadAllBytes(file).AsSpan().StartsWith(Encoding.UTF8.Preamble)
            );
            ui.Undo();
            Check(ui.Dirty);
            ui.Redo();
            Check(!ui.Dirty);
            ui.Set(size, "17");
            doc.Save();
            Check(
                new SourceProject(At("Demo.csproj"))
                    .Open("App.cs")
                    .Design.Layers[3]
                    .Fields.Single()
                    .Token.ValueText == "17"
            );
            ui.Set(size, "20");
            File.WriteAllText(file, "// IDE change");
            Reject(doc.Save);
            Check(File.ReadAllText(file) == "// IDE change" && ui.Dirty);
            File.WriteAllText(file, "class Bad {");
            Reject(() => project.Open("App.cs"));
            File.WriteAllBytes(file, [0xff, 0xfe, 1, 0]);
            Reject(() => project.Open("App.cs"));
            if (!OperatingSystem.IsWindows())
            {
                File.Delete(file);
                File.CreateSymbolicLink(file, At("Demo.csproj"));
                Reject(doc.Save);
                Reject(() => project.Open("App.cs"));
                Check(File.ReadAllText(At("Demo.csproj")) == "<Project/>");
            }
        }
        finally
        {
            folder.Delete(true);
        }
        Console.WriteLine(
            "PASS project discovery, C# literal edits, history, encoding, conflicts and links"
        );
    }
}
