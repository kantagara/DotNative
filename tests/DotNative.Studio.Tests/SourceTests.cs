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

    public static void Run()
    {
        var folder = Directory.CreateTempSubdirectory("studio-project-");
        try
        {
            string At(string path) => Path.Combine(folder.FullName, path);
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
            var project = new SourceProject(folder.FullName);
            Check(project.Files is ["App.cs"]);
            Reject(() => project.Open("../App.cs"));
            var workspace = new Workspace(TimeProvider.System);
            workspace.LoadProject(folder.FullName);
            workspace.LoadSource("App.cs");
            Check(workspace.Handle(new("read")).Status == "Open the Tempo editor.");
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
