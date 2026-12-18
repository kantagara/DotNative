using DotNative;
using DotNative.Skia;
using FaliNamIgrac;
using SkiaSharp;

internal static class NavigationTests
{
    internal static void Run(string output)
    {
        using var renderer = new SkiaRenderer();
        using var preview = new ApplicationPreview(renderer);
        preview.Frame(375, 812);
        Save("routes-login");
        foreach (
            var page in new[]
            {
                ApplicationScreen.Landing,
                ApplicationScreen.Registration,
                ApplicationScreen.ResetPassword,
                ApplicationScreen.Login,
            }
        )
        {
            preview.Fixture.Router.Go(page);
            preview.Settle();
            if (preview.Fixture.Presentation.CurrentScreen.Value != page)
                throw new Exception("Route command did not reach " + page);
            Save("routes-" + page);
        }
        preview.Fixture.SignIn();
        preview.Settle();
        Save("routes-home");
        if (preview.Fixture.Session.State is not SessionState.SignedIn)
            throw new Exception("Fixture sign in failed");
        preview.Fixture.Dispatcher.Finish(preview.Fixture.Session.SignOutAsync(default));
        preview.Settle();
        Save("routes-signed-out");
        if (preview.Fixture.Presentation.CurrentScreen.Value != ApplicationScreen.Landing)
            throw new Exception("Logout did not return to landing");
        Console.WriteLine(
            "PASS actual FNI route graph: login, landing, registration, recovery, authenticated home and sign-out"
        );

        void Save(string name)
        {
            using var bitmap = new SKBitmap(375, 812);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            renderer.Draw(canvas);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = File.Create(Path.Combine(output, name + ".png"));
            data.SaveTo(stream);
        }
    }
}
