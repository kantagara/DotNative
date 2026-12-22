using DotNative.FilePicker;
using DotNative.Plugins;

namespace DotNative.Studio;

public sealed partial class Workspace
{
    private readonly CancellationTokenSource desktopLifetime = new();
    private IFilePicker? filePicker;

    private Task PickProjectAsync() => ChoosePath(false, false);

    private Task PickFolderAsync() => ChoosePath(true, false);

    private async Task ChoosePath(bool folder, bool parent)
    {
        if (filePicker == null)
        {
            OpenPath(null);
            return;
        }
        try
        {
            var path = folder
                ? await filePicker.PickFolderAsync(desktopLifetime.Token)
                : await filePicker.PickFilteredFilePathAsync(["csproj"], desktopLifetime.Token);
            if (path != null)
                ui?.Post(() =>
                {
                    if (creating.Value != parent)
                        return;
                    if (parent)
                    {
                        newParent.Value = path;
                        sourceMessage.Value = "";
                    }
                    else
                        OpenPath(path);
                });
        }
        catch (OperationCanceledException) when (desktopLifetime.IsCancellationRequested) { }
        catch (Exception ex)
            when (ex is PluginException or NotSupportedException or InvalidOperationException)
        {
            ui?.Post(() =>
            {
                if (!parent)
                    OpenPath(null);
                sourceMessage.Value = ex.Message;
            });
        }
    }
}
