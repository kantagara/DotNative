using DotNative;
using DotNative.Cognito;
using DotNative.GoogleMobileAds;
using DotNative.ImagePicker;
using DotNative.PdfView;
using DotNative.Plugins;
using DotNative.Toast;
using DotNative.WheelTimePicker;
using Microsoft.Extensions.DependencyInjection;

namespace FaliNamIgrac;

/// <summary>
/// FaliNamIgrac's composition for the comparison: the demo branch of
/// Samples/FaliNamIgrac/Program.cs with every plugin registration replaced by an inert
/// managed stand-in from Shims/. The demo services and all screens are the app's own.
/// </summary>
public static class Program
{
    public static void Main()
    {
        var demoStore = new DemoStore();
        if (DemoBench.IsEnabled)
            DemoBench.Games = DemoListing
                .Select(demoStore.Games, new DemoListingQuery())
                .Select(row => row.Game)
                .ToList();
        var builder = DotNativeApplication.CreateBuilder();
        var services = builder.Services;
        services.AddSingleton<IToast, SliceToast>();
        services.AddSingleton<IImagePicker, NoImagePicker>();
        services.AddSingleton<NoAds>();
        services.AddSingleton<IPlacementMobileAds>(p => p.GetRequiredService<NoAds>());
        services.AddSingleton<IAdConsent>(p => p.GetRequiredService<NoAds>());
        services.AddSingleton<IPdfViewer, NoPdfViewer>();
        services.AddSingleton<IWheelTimePicker, NoTimePicker>();
        services.AddSingleton<IAppointmentMaps>(_ => new AppointmentMapsAdapter(
            _ => Task.FromResult<IReadOnlyList<AppointmentMap>>([]),
            (_, _, _) => Task.CompletedTask
        ));
        services.AddSingleton<IPlatformShare>(_ => new PlatformShareAdapter(
            (_, _) => Task.CompletedTask
        ));
        services.AddSingleton<IAppointmentLocationSource, AppointmentLocationSource>();
        services.AddSingleton<IReportingApi, DemoReportingApi>();
        services.AddSingleton<INotificationDevice, DemoNotificationDevice>();
        services.AddSingleton<IOnboardingDraftStore>(p => new OnboardingDraftStore(
            DotNative.SecureStorage.SecureStorage.Create(
                p.GetRequiredService<IPlatformChannels>(),
                p.GetRequiredService<PresentationTarget>()
            )
        ));
        services.AddSingleton<IRecoveryProgressStore>(p => new RecoveryProgressStore(
            DotNative.SecureStorage.SecureStorage.Create(
                p.GetRequiredService<IPlatformChannels>(),
                p.GetRequiredService<PresentationTarget>()
            )
        ));
        services.AddKeyedSingleton<HttpClient>(
            "features",
            (_, _) =>
                new HttpClient { BaseAddress = DemoMode.Origin, Timeout = Timeout.InfiniteTimeSpan }
        );
        services.AddSingleton<CatalogSearchApi>();
        services.AddSingleton<IMyAppointmentsService>(new DemoAppointmentsService(demoStore));
        services.AddSingleton<IGameEditorApi, DemoGameEditorApi>();
        services.AddSingleton<AccountPhotoUpload>(p => new AccountPhotoUpload(
            p.GetRequiredKeyedService<HttpClient>("features"),
            p.GetRequiredService<ISessionService>(),
            new NoProfilePhotoStorage()
        ));
        services.AddSingleton<ICognitoHostedUi, DemoHostedUi>();
        services.AddSingleton<IApiClient>(new DemoApiClient(demoStore));
        services.AddSingleton<IAccountService>(new DemoAccountService(demoStore));
        services.AddSingleton<IChatService>(new DemoChatService(demoStore));
        services.AddSingleton(_ => new ImageRepository(
            Path.Combine(FniStoragePaths.DataDirectory, "images-v1")
        ));
        services.AddSingleton<IPlacesService, DemoPlacesService>();
        services.AddSingleton<IProfileService, DemoProfileService>();
        services.AddSingleton<DemoSessionService>();
        services.AddSingleton<ISessionService>(p => p.GetRequiredService<DemoSessionService>());
        services.AddSingleton<IGamesApi>(new DemoGamesApi(demoStore));
        services.AddSingleton<IRegistrationService, DemoRegistrationService>();
        builder.Build().Run<App>();
    }
}
