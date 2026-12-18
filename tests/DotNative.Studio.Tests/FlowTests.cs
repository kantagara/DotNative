using System.Numerics;
using DotNative.Studio;

internal static class FlowTests
{
    public static void Run()
    {
        static void Check(bool value)
        {
            if (!value)
                throw new Exception("Flow assertion failed");
        }
        var camera = FlowViewport.Default.Pan(new Vector2(90, -25));
        var world = new Vector2(10, 20);
        var anchor = camera.Screen(world);
        Check(camera.Zoom(2, anchor).Screen(world) == anchor);
        Check(camera.Zoom(.01f, anchor).Scale == .35f);
        Check(camera.Zoom(20, anchor).Scale == 3);
        Vector2[] cards = [new(30, 40), new(90, 200)];
        Check(FlowViewport.Drop(new(85, 205), cards, 50, 100) == 1);
        Check(FlowViewport.Drop(new(5, 0), cards, 50, 100) == 0);
        Check(FlowViewport.Drop(new(80, 100), cards, 50, 100) == -1);
        var samples = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "../../../../../Samples")
        );
        var project = new SourceProject(Path.Combine(samples, "FaliNamIgrac"));
        var files = project.AnimationFiles(true);
        foreach (
            var file in new[]
            {
                "Routes.cs",
                "LandingScreen.cs",
                "LoginScreen.cs",
                "RegistrationScreen.cs",
            }
        )
        {
            var model = project.Open(files.Single(f => Path.GetFileName(f) == file)).Design;
            if (file == "Routes.cs")
                Check(model.Layers.Count == 0 && model.Motions.Count == 0);
            var source = model.Render();
            foreach (var link in model.Links)
            {
                var next = link.Options.Keys.First(k => k != link.Action.Start);
                model.Connect(link, next);
                Check(model.Dirty && model.ReviewFields.Any(r => r.Field == link.Action));
                var edited = model.Render();
                Check(edited != source);
                var reopened = new SourceDesign(edited);
                Check(reopened.Links.Any(l => l.Action.Start == next));
                if (file == "Routes.cs")
                {
                    Check(
                        !edited.Contains("new GameSavedPopup")
                            && edited.Contains("QueueRefresh(saved.Id, false);")
                    );
                    reopened.Connect(reopened.Links.Single(), "GameSavedPopup");
                    Check(reopened.Render() == source);
                }
                model.Undo();
                Check(!model.Dirty && model.Render() == source);
                model.Redo();
                Check(model.Render() == edited);
                model.Undo();
            }
        }
        var empty = new SourceDesign(
            """class Page(Navigator n){void Init(){_ = n.PushAsync<Cart>(); var b = new Button("Shop",()=>{});}}"""
        );
        empty.Connect(empty.Links.Single(l => l.Trigger == "Shop"), "Popup · Cart");
        Check(new SourceDesign(empty.Render()).Links.Count == 2);
        empty.Undo();
        Check(!empty.Dirty);
        var widgets = new SourceProject(Path.Combine(samples, "WidgetSamples"));
        var home = widgets.Open(Path.Combine("Screens", "HomeScreen.cs")).Design;
        var first = home.Links.First();
        home.Connect(first, "Popup · CartScreen");
        Check(
            home.Render()
                .Contains("navigator.PresentAsync<CartScreen, object>(title: \"Your cart\")")
        );
        var reloaded = new SourceDesign(home.Render());
        Check(reloaded.Links.First().Action.Start == "Popup · CartScreen");
        Check(
            new SourceDesign(
                "class C(Navigator n){async Task F(){var result=await n.PresentAsync<Page,object>();}}"
            )
                .Links
                .Count == 0
        );
        Console.WriteLine(
            "PASS FNI navigation, popup success, WidgetSamples modal, review, undo and reload"
        );
    }
}
