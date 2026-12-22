using System.Text;
using DotNative.Tooling;

namespace DotNative.Studio;

// Browse source on disk without evaluating MSBuild or running project code.
internal sealed class SourceProject
{
    public string Project { get; }
    public string Root { get; }

    internal sealed record Peek(string Title, string[] Kinds, bool Motion, bool Flow);

    private readonly Dictionary<string, Peek> previews = new();

    internal Peek Preview(string name) => previews[name];

    internal void Index(string name, SourceDesign design)
    {
        var title = design
            .Layers.FirstOrDefault(l => l.Fields.Any(f => f.IsText))
            ?.Fields.First(f => f.IsText);
        var label =
            title != null
                ? design.Value(title)
                : design.Motions.FirstOrDefault(m => !m.Style)?.Name
                    ?? design.Links.FirstOrDefault()?.From
                    ?? design.Layers.FirstOrDefault()?.Kind
                    ?? "";
        label = label.ReplaceLineEndings(" ");
        previews[name] = new(
            label.Length > 38 ? label[..38] + "…" : label,
            design
                .Layers.Where(l => l.Kind is not ("VStack" or "HStack" or "ScrollView"))
                .Take(4)
                .Select(l => l.Kind)
                .ToArray(),
            design.Motions.Any(m => !m.Style || design.Value(m.Curve) != "None"),
            design.Links.Count > 0
        );
    }

    public string[] Files { get; }

    public SourceProject(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim()));
        if (Directory.Exists(full))
        {
            Root = full;
            var projects = Directory.EnumerateFiles(full, "*.csproj").Take(2).ToArray();
            Project = projects.Length == 1 ? projects[0] : full;
        }
        else
        {
            Project = ProjectDiscovery.Resolve(full);
            Root = Path.GetDirectoryName(Project)!;
        }
        CheckPath(Project);
        var files = new List<string>();
        var folders = new Stack<string>();
        folders.Push(Root);
        int visited = 0;
        while (folders.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                if (++visited > 50000)
                    throw new InvalidDataException("Choose a smaller project folder.");
                var name = Path.GetFileName(entry);
                if (
                    name.StartsWith('.')
                    || name is "bin" or "obj" or "artifacts" or "node_modules" or "target"
                )
                    continue;
                var attributes = File.GetAttributes(entry);
                if (attributes.HasFlag(FileAttributes.ReparsePoint))
                    continue;
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    folders.Push(entry);
                    continue;
                }
                if (
                    name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
                    && !name.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase)
                )
                    files.Add(Path.GetRelativePath(Root, entry));
            }
        }
        long total = 0;
        foreach (var relative in files)
        {
            try
            {
                var size = new FileInfo(Path.Combine(Root, relative)).Length;
                if (size > 1024 * 1024)
                    continue;
                total += size;
                if (total <= 32 * 1024 * 1024)
                    Index(relative, new SourceFile(this, relative).Design);
            }
            catch (Exception ex)
                when (ex
                        is IOException
                            or InvalidDataException
                            or UnauthorizedAccessException
                            or ArgumentException
                            or InvalidOperationException
                            or OverflowException
                )
            {
                continue;
            }
            if (total > 32 * 1024 * 1024)
                throw new InvalidDataException("Choose a smaller folder (32 MiB source limit).");
        }
        Files = previews
            .Keys.OrderBy(f => f != "App.cs")
            .ThenBy(f => f, StringComparer.Ordinal)
            .ToArray();
        if (Files.Length == 0)
            throw new InvalidDataException(
                "No supported components, animations or routes in this folder."
            );
    }

    internal void CheckPath(string file)
    {
        for (string? p = file; p != null; p = Path.GetDirectoryName(p))
        {
            if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked files or folders cannot be edited.");
            if (p == Root)
                return;
        }
        throw new InvalidDataException("Source outside project.");
    }

    public string[] AnimationFiles(bool flow = false) =>
        Files.Where(f => flow ? previews[f].Flow : previews[f].Motion).ToArray();

    public SourceFile Open(string relative)
    {
        if (!Files.Contains(relative))
            throw new InvalidDataException("Select a listed C# source file.");
        return new(this, relative);
    }
}

internal sealed class SourceFile
{
    private readonly SourceProject project;
    private readonly string path;
    private readonly UTF8Encoding encoding;
    private byte[] baseline;
    public string Name { get; }
    public SourceDesign Design { get; private set; }
    internal string Baseline => encoding.GetString(baseline.AsSpan(encoding.Preamble.Length));

    internal static SourceDesign Parse(string source)
    {
        if (
            source.Contains('\0')
            || source.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidDataException("Select a handwritten UTF-8 source file.");
        var design = new SourceDesign(source);
        if (design.Layers.Count == 0 && design.Motions.Count == 0 && design.Links.Count == 0)
            throw new InvalidDataException("No supported UI, animations or navigation.");
        return design;
    }

    private readonly Stack<SourceDesign> older = new(),
        newer = new();
    public bool CanUndo => Design.CanUndo || older.Count > 0;
    public bool CanRedo => Design.CanRedo || newer.Count > 0;

    private SourceRecovery? recovery;
    internal string RecoveryMessage { get; private set; } = "";
    internal bool Recovered { get; private set; }

    internal void EnableRecovery(string directory, bool restore)
    {
        recovery = new(directory, path);
        if (!restore)
            return;
        try
        {
            var draft = recovery.Restore(baseline, Baseline, out var message);
            RecoveryMessage = message;
            if (draft != null)
            {
                older.Push(Design);
                Design = draft;
                Design.CodeBaseline = Baseline;
                Design.OnEdit = Edited;
                Recovered = true;
            }
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            RecoveryMessage = $"Recovery unavailable: {e.Message}";
        }
    }

    private void Edited()
    {
        newer.Clear();
        Checkpoint();
    }

    private void Checkpoint()
    {
        if (recovery == null)
            return;
        try
        {
            recovery.Update(baseline, Design.Dirty ? Design.Render() : null);
            RecoveryMessage = "";
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException
                        or ArgumentException
            )
        {
            RecoveryMessage = $"Recovery unavailable: {e.Message}";
        }
    }

    internal void DiscardRecovery() => recovery?.Update(baseline, null);

    public void ReplaceDesign(SourceDesign next)
    {
        if (next.Render() == Design.Render())
            return;
        Design.Branch();
        older.Push(Design);
        newer.Clear();
        Design = next;
        Design.CodeBaseline = Baseline;
        Design.OnEdit = Edited;
        Checkpoint();
    }

    public void History(bool redo)
    {
        var from = redo ? newer : older;
        if (redo ? Design.CanRedo : Design.CanUndo)
        {
            if (redo)
                Design.Redo();
            else
                Design.Undo();
        }
        else if (from.TryPop(out var other))
        {
            (redo ? older : newer).Push(Design);
            Design = other;
            Design.CodeBaseline = Baseline;
            Design.OnEdit = Edited;
        }
        Checkpoint();
    }

    internal SourceFile(SourceProject project, string name)
    {
        this.project = project;
        Name = name;
        path = Path.Combine(project.Root, name);
        baseline = Read();
        encoding = new(baseline.AsSpan().StartsWith(Encoding.UTF8.Preamble), true);
        var source = encoding.GetString(baseline.AsSpan(encoding.Preamble.Length));
        if (
            source.Contains('\0')
            || source.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)
        )
            throw new InvalidDataException("Select a handwritten UTF-8 source file.");
        Design = Parse(source);
        Design.OnEdit = Edited;
    }

    private byte[] Read()
    {
        project.CheckPath(path);
        using var input = File.OpenRead(path);
        if (input.Length > 1024 * 1024)
            throw new InvalidDataException("Select a source file up to 1 MiB.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    public void Save()
    {
        if (!Design.Dirty)
            return;
        var source = Design.Render();
        SourceDesign.Validate(source);
        byte[] bytes = [.. encoding.Preamble, .. encoding.GetBytes(source)];
        if (bytes.Length > 1024 * 1024)
            throw new InvalidDataException("Edited source exceeds 1 MiB.");
        project.CheckPath(path);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            throw new IOException("File is read-only.");
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".studio-{Guid.NewGuid():N}.tmp");
        var backup = temp + ".bak";
        try
        {
            using (
                var output = new FileStream(
                    temp,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
                output.Write(bytes);
                output.Flush(true);
            }
            if (!Read().AsSpan().SequenceEqual(baseline))
                throw new IOException("File changed on disk. Reload before editing again.");
            File.Replace(temp, path, backup);
            // Preserve a racing writer's version even if it arrived after the last check.
            if (!File.ReadAllBytes(backup).AsSpan().SequenceEqual(baseline))
                throw new IOException($"Conflicting version preserved in {backup}");
            baseline = bytes;
            Design.MarkSaved();
            Checkpoint();
            project.Index(Name, Design);
            File.Delete(backup);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
