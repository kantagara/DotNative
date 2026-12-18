using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DotNative.WinUI;

public static unsafe partial class WinUIBridge
{
    // Called only by the opt-in dev host. The native message loop arms the
    // shield before pointer routing so picking cannot click the underlying app.
    [UnmanagedCallersOnly(
        EntryPoint = "dotnative_winui_inspect",
        CallConvs = [typeof(CallConvCdecl)]
    )]
    public static uint Inspect(nint handle, uint command)
    {
        try
        {
            var renderer = Renderers[handle];
            if (command == 1)
                renderer.Picker ??= new PreviewPicker(renderer);
            return renderer.Picker?.Command(command) ?? 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"WinUI inspection unavailable: {error.GetType().Name}");
            return 0;
        }
    }

    private sealed class PreviewPicker
    {
        private readonly Renderer renderer;
        private readonly Border shield = new()
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsHitTestVisible = false,
        };

        private readonly Border outline = new()
        {
            IsHitTestVisible = false,
            BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.DodgerBlue),
            BorderThickness = new Thickness(2),
        };

        private uint selected;
        private Element? owner;

        internal PreviewPicker(Renderer renderer)
        {
            this.renderer = renderer;
            ((Grid)renderer.Source.Content).Children.Add(shield);
            shield.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    var point = e.GetCurrentPoint(shield);
                    if (point.Properties.IsLeftButtonPressed)
                        Pick(point.Position);
                }
                catch (Exception error)
                {
                    // A failure escaping a XAML event handler terminates the process.
                    selected = 0;
                    owner = null;
                    Console.Error.WriteLine($"WinUI hit testing failed: {error}");
                }
            };
        }

        internal uint Command(uint command)
        {
            if (command is 1 or 2)
                shield.IsHitTestVisible = command == 1;
            if (
                command == 3
                || (
                    owner != null
                    && (
                        !owner.Active
                        || !renderer.Elements.TryGetValue(selected, out var current)
                        || current != owner
                    )
                )
            )
                Clear();
            return selected;
        }

        internal void Clear()
        {
            if (outline.Parent is Grid parent)
                parent.Children.Remove(outline);
            selected = 0;
            owner = null;
        }

        private void Pick(Point point)
        {
            // Restrict the hit test to the app, excluding the shield and
            // off-screen measurement controls. Walk from the frontmost hit.
            // LINQ FirstOrDefault probes ICollection<UIElement>. Its WinRT
            // projection is unavailable under NativeAOT. Use IIterable directly.
            using var hits = VisualTreeHelper
                .FindElementsInHostCoordinates(point, renderer.Root)
                .GetEnumerator();
            SelectFrom(hits.MoveNext() ? hits.Current : null);
        }

        internal void SelectFrom(DependencyObject? hit)
        {
            Clear();
            for (
                DependencyObject? view = hit;
                view != null;
                view = VisualTreeHelper.GetParent(view)
            )
            {
                if (view is not Border border)
                    continue;
                foreach (var (id, element) in renderer.Elements)
                {
                    if (!element.Active || element.Root != border)
                        continue;
                    element.AddInspectionOutline(outline);
                    selected = id;
                    owner = element;
                    return;
                }
            }
        }
    }
}
