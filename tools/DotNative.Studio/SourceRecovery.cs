using System.Security.Cryptography;
using System.Text;

namespace DotNative.Studio;

// One UTF-8 copy per source path in the user's Studio profile. Never write to the project.
internal sealed class SourceRecovery(string directory, string sourcePath)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private readonly string path = Path.Combine(
        directory,
        Hash(Utf8.GetBytes(sourcePath)) + ".draft"
    );
    private string? revision;

    // Serialize compare-and-replace across Studio instances. A stale editor cannot
    // remove or replace another instance's more recent checkpoint.
    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        return File.Open(
            path + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None
        );
    }

    private byte[]? Read()
    {
        if (!File.Exists(path))
            return null;
        using var input = File.OpenRead(path);
        if (input.Length > 1024 * 1024 + 160)
            throw new InvalidDataException("Oversized recovery record.");
        var bytes = new byte[input.Length];
        input.ReadExactly(bytes);
        return bytes;
    }

    internal SourceDesign? Restore(byte[] baseline, string original, out string message)
    {
        message = "";
        using var gate = Lock();
        if (Read() is not { } bytes)
            return null;
        try
        {
            var parts = Utf8.GetString(bytes).Split('\n', 2);
            if (parts.Length == 2 && parts[0] == Header(baseline, parts[1]))
            {
                if (parts[1] == original)
                {
                    File.Delete(path);
                    return null;
                }
                var draft = SourceFile.Parse(parts[1]);
                revision = Hash(bytes);
                return draft;
            }
        }
        catch (Exception e)
            when (e is InvalidDataException or ArgumentException or OverflowException)
        {
            // Keep the original bytes for manual recovery.
        }
        var conflict = Path.Combine(directory, $"conflict-{Guid.NewGuid():N}.txt");
        File.Move(path, conflict);
        message = $"Disk changed or draft invalid. Copy kept at {conflict}";
        return null;
    }

    private static string Header(byte[] baseline, string text) =>
        $"// Studio v1 {Hash(baseline)} {Hash(Utf8.GetBytes(text))}";

    internal void Update(byte[] baseline, string? text)
    {
        if (text == null && revision == null)
            return;
        using var gate = Lock();
        var current = Read();
        if ((current == null ? null : Hash(current)) != revision)
            throw new IOException("Another editor changed the recovery copy.");
        if (text == null)
        {
            File.Delete(path);
            revision = null;
            return;
        }
        if (Utf8.GetByteCount(text) > 1024 * 1024)
            throw new InvalidDataException("Draft exceeds 1 MiB.");
        var bytes = Utf8.GetBytes(Header(baseline, text) + "\n" + text);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (
                var stream = File.Open(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None
                )
            )
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
            revision = Hash(bytes);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
