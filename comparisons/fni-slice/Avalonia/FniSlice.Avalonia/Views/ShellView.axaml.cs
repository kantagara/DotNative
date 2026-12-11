using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FniSlice.Avalonia.Services;
using FniSlice.Avalonia.ViewModels;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Views;

public partial class ShellView : UserControl
{
    private TopLevel? top;
    private bool started;
    private double bottom;

    public ShellView()
    {
        AvaloniaXamlLoader.Load(this);
        AttachedToVisualTree += (_, _) =>
        {
            top = TopLevel.GetTopLevel(this);
            if (top is not null)
                top.BackRequested += (_, e) =>
                    e.Handled = (DataContext as ShellViewModel)?.Back() ?? false;
            if (top?.InsetsManager is { } insets)
            {
                // The pages draw under the status and navigation bars and pad themselves, like the real app.
                insets.DisplayEdgeToEdgePreference = true;
                insets.SafeAreaChanged += (_, _) => Update();
            }
            if (top?.InputPane is { } pane)
                pane.StateChanged += (_, _) => Update();
            Update();
        };
        SizeChanged += (_, _) => Update();
        // A tap outside a text box closes the keyboard, like the real app.
        AddHandler(
            PointerPressedEvent,
            (_, e) =>
            {
                var source = e.Source as Visual;
                if (
                    source?.FindAncestorOfType<TextBox>(true) is null
                    && source?.FindAncestorOfType<Button>(true) is null
                )
                    top?.FocusManager?.ClearFocus();
            },
            RoutingStrategies.Tunnel
        );
    }

    /// <summary>Passes the insets and the keyboard height to the pages; the first call also fixes the scale and opens the first page.</summary>
    private void Update()
    {
        if (top is null || Bounds.Width <= 0 || DataContext is not ShellViewModel shell)
            return;
        if (!started)
        {
            Scale.Set(Bounds.Width, Bounds.Height);
            this.FindControl<LayoutTransformControl>("Scaler")!.LayoutTransform =
                new ScaleTransform(Scale.R, Scale.R);
        }
        var safe = top.InsetsManager?.SafeAreaPadding ?? default;
        var keyboard = top.InputPane is { State: InputPaneState.Open } pane
            ? pane.OccludedRect.Height
            : 0;
        // Some platforms count the keyboard into the bottom safe area: keep the value from before it opened.
        if (keyboard <= 0)
            bottom = safe.Bottom;
        else
            keyboard = Math.Max(keyboard, safe.Bottom);
        shell.SetInsets(safe.Top / Scale.R, bottom / Scale.R, keyboard / Scale.R);
        // The page has just shrunk above the keyboard: scroll the box being typed in back into view.
        if (keyboard > 0)
            Dispatcher.UIThread.Post(
                () =>
                {
                    var focused = top.FocusManager?.GetFocusedElement() as Control;
                    focused?.BringIntoView();
                    focused?.FindAncestorOfType<LoginView>()?.ShowSignIn();
                },
                DispatcherPriority.Loaded
            );
        if (started)
            return;
        started = true;
        _ = shell.StartAsync();
        // The first screen is laid out and drawn after this: log the startup marker once.
        Dispatcher.UIThread.Post(StartupProbe.MarkFirstFrame, DispatcherPriority.Loaded);
    }
}
