using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class ProfileTabView : UserControl
{
    public ProfileTabView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ProfileTabViewModel vm)
                vm.OpenUrl = OpenUrlAsync;
        };
    }

    /// <summary>Opens the photo picker and shows the chosen image in place of the initials.</summary>
    private async void OnPickPhoto(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not ProfileTabViewModel vm || TopLevel.GetTopLevel(this) is not { } top)
            return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Change photo",
            AllowMultiple = false,
            FileTypeFilter = [FilePickerFileTypes.ImageAll],
        });
        if (files.Count == 0)
            return;
        await using var stream = await files[0].OpenReadAsync();
        vm.Photo = new Bitmap(stream);
    }

    /// <summary>Terms and privacy PDFs open in the system browser.</summary>
    private async Task OpenUrlAsync(string url)
    {
        if (TopLevel.GetTopLevel(this) is { } top)
            await top.Launcher.LaunchUriAsync(new Uri(url));
    }
}
