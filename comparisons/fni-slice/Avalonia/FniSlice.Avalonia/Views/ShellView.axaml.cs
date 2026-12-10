using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FniSlice.Avalonia.Services;

namespace FniSlice.Avalonia.Views;

public partial class ShellView : UserControl
{
    private bool firstFrameMarked;

    public ShellView()
    {
        AvaloniaXamlLoader.Load(this);
        Loaded += (_, _) =>
        {
            // The first screen is on screen now: log the startup marker once.
            if (!firstFrameMarked)
            {
                firstFrameMarked = true;
                FirstFrame.Mark();
            }
        };
    }
}
