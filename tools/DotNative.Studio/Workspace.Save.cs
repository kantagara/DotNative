namespace DotNative.Studio;

public sealed partial class Workspace
{
    private string? savedTempo;
    private bool tempoExists;
    private bool TempoDirty => document.Source != savedTempo;
    private string TempoPath =>
        preference?.TempoPath ?? throw new IOException("No Studio profile.");
    internal string ChartSource => document.Source;

    private void LoadTempo()
    {
        savedTempo = document.Source;
        if (preference == null)
            return;
        try
        {
            if (!File.Exists(TempoPath))
                return;
            if (new FileInfo(TempoPath).Length > 1024 * 1024)
                throw new InvalidDataException();
            var saved = File.ReadAllText(TempoPath);
            var candidate = new ChartDocument(saved);
            // Only restore the two trusted method shapes supported by the preview.
            var restored = document.PreviewMethod("Padding", candidate.MethodText("Padding"));
            restored = restored.PreviewMethod("BarWidth", candidate.MethodText("BarWidth"));
            if (restored.Source != saved)
                throw new InvalidDataException();
            document = restored;
            savedTempo = saved;
            tempoExists = true;
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or InvalidDataException
                        or UnauthorizedAccessException
                        or InvalidOperationException
                        or ArgumentException
            )
        {
            status.Value = "Could not restore Tempo. Saved copy protected.";
        }
    }

    private void SaveTempo()
    {
        try
        {
            var path = TempoPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, document.Source);
                if (tempoExists)
                {
                    if (File.ReadAllText(path) != savedTempo)
                        throw new IOException("Tempo changed on disk.");
                    var backup = temp + ".bak";
                    File.Replace(temp, path, backup);
                    if (File.ReadAllText(backup) != savedTempo)
                        throw new IOException($"Conflict preserved at {backup}");
                    File.Delete(backup);
                }
                else
                    File.Move(temp, path);
                tempoExists = true;
                savedTempo = document.Source;
                status.Value = "Saved · Tempo/App.cs";
            }
            finally
            {
                File.Delete(temp);
            }
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            status.Value = "Save failed · " + ex.Message;
        }
    }
}
