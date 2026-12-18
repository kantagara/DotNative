using DotNative.Tooling;

namespace DotNative.Studio;

public sealed partial class Workspace
{
    // The endpoint is diagnostic input. Never open a path received over the pipe.
    private async void OpenChart(PreviewSnapshot view, PreviewNode node)
    {
        if (refreshing)
            return;
        refreshing = true;
        var versionAtPick = document.Version;
        try
        {
            var path = ProjectDiscovery.Resolve(
                Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_PROJECT")
                    ?? throw new InvalidOperationException()
            );
            var inspector =
                PreviewInspector.ForProject(path) ?? throw new InvalidOperationException();
            var current = await inspector.CaptureAsync();
            if (
                snapshot.Value != view
                || view.Nodes[selection.Value].Id != node.Id
                || versionAtPick != document.Version
                || !document.CanOpenChart(view, node, current)
            )
            {
                status.Value = "Preview changed. Refresh and pick again.";
                return;
            }
            if (Path.GetFileName(path) != "DotNative.Studio.csproj")
            {
                var source = new SourceProject(path);
                var files = source.Files.Where(f => Path.GetFileName(f) == "App.cs").ToArray();
                if (
                    files.Length != 1
                    || source.Open(files[0]).Design.Render().ReplaceLineEndings()
                        != document.Source.ReplaceLineEndings()
                )
                {
                    status.Value = "Source differs from the Tempo fixture. Read only.";
                    return;
                }
            }
            running.Value = false;
            Pick(0);
            snapshot.Value = null;
            status.Value = "Tempo · in-memory edit";
        }
        catch (Exception e)
            when (e
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or InvalidOperationException
                        or OperationCanceledException
                        or System.Text.Json.JsonException
                        or InvalidDataException
            )
        {
            status.Value = "Cannot verify source. Refresh the preview.";
        }
        finally
        {
            refreshing = false;
        }
    }
}
