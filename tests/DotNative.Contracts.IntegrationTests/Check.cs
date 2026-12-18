/// <summary>Assertions for the integration tests.</summary>
internal static class Check
{
    internal static void True(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    internal static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{what} differ.\nExpected: {expected}\nActual:   {actual}");
    }

    internal static void Contains(string text, string part, string what)
    {
        if (!text.Contains(part, StringComparison.Ordinal))
            throw new Exception($"{what}: expected to find '{part}' in:\n{text}");
    }

    internal static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what)
    {
        if (!expected.SequenceEqual(actual))
            throw new Exception(
                $"{what} differ.\nExpected: {string.Join(", ", expected)}\nActual:   {string.Join(", ", actual)}"
            );
    }

    /// <summary>Requires exactly <typeparamref name="T"/> (no subclass) when <paramref name="exact"/>.</summary>
    internal static T Throws<T>(Action action, bool exact = false)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            if (exact && error.GetType() != typeof(T))
                throw new Exception(
                    $"Expected exactly {typeof(T).Name} but got {error.GetType().Name}: {error.Message}"
                );
            return error;
        }
        catch (Exception other)
        {
            throw new Exception(
                $"Expected {typeof(T).Name} but got {other.GetType().Name}: {other.Message}"
            );
        }
        throw new Exception($"Expected {typeof(T).Name} but nothing was thrown.");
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
}
