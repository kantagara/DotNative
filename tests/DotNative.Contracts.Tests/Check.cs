/// <summary>Assertions and snapshot helpers.</summary>
internal static class Check
{
    internal static void True(bool condition, string message = "Assertion failed.")
    {
        if (!condition)
            throw new Exception(message);
    }

    internal static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception(
                $"{what ?? "Values"} differ.\nExpected: {expected}\nActual:   {actual}"
            );
    }

    internal static void Sequence<T>(
        IEnumerable<T> expected,
        IEnumerable<T> actual,
        string? what = null
    )
    {
        if (!expected.SequenceEqual(actual))
            throw new Exception(
                $"{what ?? "Sequences"} differ.\nExpected: {string.Join(", ", expected)}\nActual:   {string.Join(", ", actual)}"
            );
    }

    internal static TException Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException error)
        {
            return error;
        }
        throw new Exception("Expected " + typeof(TException).Name + " but nothing was thrown.");
    }

    internal static string RepositoryRoot
    {
        get
        {
            for (
                var directory = new DirectoryInfo(AppContext.BaseDirectory);
                directory is not null;
                directory = directory.Parent
            )
                if (File.Exists(Path.Combine(directory.FullName, "global.json")))
                    return directory.FullName;
            throw new InvalidOperationException("Repository root not found.");
        }
    }

    internal static string SnapshotDirectory =>
        Path.Combine(RepositoryRoot, "tests", "DotNative.Contracts.Tests", "Snapshots");

    /// <summary>Compares text with Snapshots/&lt;name&gt;; UPDATE_SNAPSHOTS=1 rewrites the file instead.</summary>
    internal static void Snapshot(string name, string actual)
    {
        actual = actual.Replace("\r\n", "\n");
        var path = Path.Combine(SnapshotDirectory, name);
        if (Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1")
        {
            Directory.CreateDirectory(SnapshotDirectory);
            File.WriteAllText(path, actual);
            return;
        }
        if (!File.Exists(path))
            throw new Exception(
                $"Snapshot {name} is missing. Run with UPDATE_SNAPSHOTS=1 to create it."
            );
        var expected = File.ReadAllText(path).Replace("\r\n", "\n");
        if (expected == actual)
            return;
        var expectedLines = expected.Split('\n');
        var actualLines = actual.Split('\n');
        var line = 0;
        while (
            line < expectedLines.Length
            && line < actualLines.Length
            && expectedLines[line] == actualLines[line]
        )
            line++;
        throw new Exception(
            $"Snapshot {name} differs at line {line + 1}.\nExpected: {(line < expectedLines.Length ? expectedLines[line] : "<end>")}\nActual:   {(line < actualLines.Length ? actualLines[line] : "<end>")}\nRun with UPDATE_SNAPSHOTS=1 to accept."
        );
    }
}
