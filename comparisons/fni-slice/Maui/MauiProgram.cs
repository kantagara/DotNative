using Microsoft.Maui.Handlers;

namespace FniSlice.Maui;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("MPLUSRounded1c-Regular.ttf", "Regular");
                fonts.AddFont("MPLUSRounded1c-Medium.ttf", "Medium");
                fonts.AddFont("MPLUSRounded1c-Bold.ttf", "Bold");
                fonts.AddFont("MPLUSRounded1c-ExtraBold.ttf", "ExtraBold");
                fonts.AddFont("MaterialIcons-Regular.otf", "Icons");
            });

        // Text fields are drawn by the screens (rounded box, own border): remove the native chrome.
        EntryHandler.Mapper.AppendToMapping(
            "Plain",
            (handler, _) =>
            {
#if ANDROID
                handler.PlatformView.Background = null;
                handler.PlatformView.SetPadding(0, 0, 0, 0);
#elif IOS
                handler.PlatformView.BorderStyle = UIKit.UITextBorderStyle.None;
                // No password-manager integration (the other apps have none): a one-time-code field
                // is never offered "Save Password?" after sign-in.
                handler.PlatformView.TextContentType = UIKit.UITextContentType.OneTimeCode;
#endif
            }
        );
        EditorHandler.Mapper.AppendToMapping(
            "Plain",
            (handler, _) =>
            {
#if ANDROID
                handler.PlatformView.Background = null;
                handler.PlatformView.SetPadding(0, 0, 0, 0);
#elif IOS
                handler.PlatformView.BackgroundColor = UIKit.UIColor.Clear;
#endif
            }
        );

        return builder.Build();
    }
}
