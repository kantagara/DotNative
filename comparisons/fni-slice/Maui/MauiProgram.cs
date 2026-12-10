using CommunityToolkit.Maui;

namespace FniSlice.Maui;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.UseMauiCommunityToolkit()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("MPLUSRounded1c-Regular.ttf", "MPLUSRoundedRegular");
				fonts.AddFont("MPLUSRounded1c-Medium.ttf", "MPLUSRoundedMedium");
				fonts.AddFont("MPLUSRounded1c-Bold.ttf", "MPLUSRoundedBold");
				fonts.AddFont("MaterialIcons-Regular.otf", "MaterialIcons");
			});

		return builder.Build();
	}
}
