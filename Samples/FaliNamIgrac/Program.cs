using DotNative;
using DotNative.Cognito;
using DotNative.Firebase;
using DotNative.GoogleMobileAds;
using DotNative.Hive;
using DotNative.ImagePicker;
using DotNative.MapLauncher;
using DotNative.PdfView;
using DotNative.Plugins;
using DotNative.Share;
using DotNative.Toast;
using DotNative.WheelTimePicker;
using Microsoft.Extensions.DependencyInjection;

namespace FaliNamIgrac;

public static class Program
{
    public static void Main()
    {
        DotNetEnv.Env.NoClobber().TraversePath().Load();
        // Non-null only in demo mode (see Core/DemoMode.cs). Every demo branch below keys off it.
        var demoStore = DemoMode.IsEnabled ? new DemoStore() : null;
        if (DemoBench.IsEnabled && demoStore is not null)
            DemoBench.Games = demoStore.Games.Select(row => row.Game).ToList();
        var builder = DotNativeApplication.CreateBuilder();
        var services = builder.Services;
        services.AddToast();
        services.AddImagePicker();
        if (demoStore is null)
            services.AddFirebase(
                target => new FirebaseAppOptions(
                    ApiKey: target.Platform == NativePlatform.IOS
                        ? BackendConfiguration.IosFirebaseApiKey
                        : BackendConfiguration.AndroidFirebaseApiKey,
                    ApplicationId: target.Platform == NativePlatform.IOS
                        ? BackendConfiguration.IosFirebaseAppId
                        : BackendConfiguration.AndroidFirebaseAppId,
                    ProjectId: BackendConfiguration.FirebaseProjectId,
                    MessagingSenderId: BackendConfiguration.FirebaseSenderId,
                    StorageBucket: BackendConfiguration.FirebaseStorageBucket,
                    BundleId: target.Platform == NativePlatform.IOS
                        ? BackendConfiguration.IosBundleId
                        : ""
                ),
                startup: new FirebaseStartupOptions(
                    LogAppOpen: true,
                    RequestNotificationPermission: false
                )
            );
        services.AddPlacementMobileAds();
        services.AddMapLauncher();
        services.AddShare();
        services.AddPdfViewer();
        services.AddSingleton<IAppointmentMaps>(p =>
        {
            var maps = p.GetRequiredService<IMapLauncher>();
            return new AppointmentMapsAdapter(
                async ct =>
                    (await maps.InstalledMapsAsync(ct))
                        .Select(m =>
                            m.App == MapApp.Apple ? AppointmentMap.Apple : AppointmentMap.Google
                        )
                        .ToArray(),
                (map, location, ct) =>
                    maps.ShowMarkerAsync(
                        map == AppointmentMap.Apple ? MapApp.Apple : MapApp.Google,
                        location.Latitude,
                        location.Longitude,
                        location.Title,
                        ct
                    )
            );
        });
        services.AddSingleton<IPlatformShare>(p => new PlatformShareAdapter(
            (uri, ct) =>
                p.GetRequiredService<IShare>()
                    .ShareTextAsync(uri.AbsoluteUri, cancellationToken: ct)
        ));
        services.AddSingleton<IAppointmentLocationSource, AppointmentLocationSource>();
        if (demoStore is null)
            services.AddSingleton<IReportingApi>(p => new ReportingApi(
                p.GetRequiredKeyedService<HttpClient>("features")
            ));
        else
            services.AddSingleton<IReportingApi, DemoReportingApi>();
        services.AddWheelTimePicker();
        if (demoStore is null)
            services.AddSingleton<INotificationDevice, FirebaseNotificationDevice>();
        else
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
                new HttpClient
                {
                    BaseAddress = demoStore is null
                        ? new Uri(BackendConfiguration.ApiUrl.TrimEnd('/') + "/")
                        : DemoMode.Origin,
                    Timeout = Timeout.InfiniteTimeSpan,
                }
        );
        // In demo mode CatalogSearchApi reads through DemoApiClient, so filters and sorting run unchanged.
        services.AddSingleton<CatalogSearchApi>();
        if (demoStore is null)
            services.AddSingleton<IMyAppointmentsService>(p => new MyAppointmentsService(
                p.GetRequiredKeyedService<HttpClient>("features"),
                p.GetRequiredService<ISessionService>()
            ));
        else
            services.AddSingleton<IMyAppointmentsService>(new DemoAppointmentsService(demoStore));
        if (demoStore is null)
            services.AddSingleton<IGameEditorApi>(p => new GameEditorApi(
                p.GetRequiredKeyedService<HttpClient>("features"),
                p.GetRequiredService<ISessionService>(),
                new CognitoExecuteApiSigner(
                    new Uri(BackendConfiguration.ApiUrl),
                    BackendConfiguration.Region,
                    BackendConfiguration.IdentityPoolId,
                    $"cognito-idp.{BackendConfiguration.Region}.amazonaws.com/{BackendConfiguration.PoolId}",
                    p.GetRequiredService<ISessionService>().IdTokenAsync
                ).SignAsync
            ));
        else
            services.AddSingleton<IGameEditorApi, DemoGameEditorApi>();
        services.AddSingleton<AccountPhotoUpload>(p => new AccountPhotoUpload(
            p.GetRequiredKeyedService<HttpClient>("features"),
            p.GetRequiredService<ISessionService>(),
            new CognitoProfilePhotoStorage(p.GetRequiredService<ISessionService>())
        ));
        services.AddCognitoHostedUi(
            new CognitoHostedUiConfiguration(
                "falinamigracauth-dev.auth.us-east-1.amazoncognito.com",
                demoStore is null ? BackendConfiguration.ClientId : "demo",
                "falinamigrac://oauth/"
            )
        );
        if (demoStore is not null)
            services.AddSingleton<ICognitoHostedUi, DemoHostedUi>();
        if (demoStore is null)
            services.AddSingleton<IApiClient, ApiClient>();
        else
            services.AddSingleton<IApiClient>(new DemoApiClient(demoStore));
        if (demoStore is null)
            services.AddSingleton<IAccountService, AccountService>();
        else
            services.AddSingleton<IAccountService>(new DemoAccountService(demoStore));
        if (demoStore is null)
            services.AddSingleton<IChatService, ChatService>();
        else
            services.AddSingleton<IChatService>(new DemoChatService(demoStore));
        services.AddHive(
            Path.Combine(FniStoragePaths.DataDirectory, "hive"),
            recoverCorruptBoxes: true
        );
        services.AddSingleton<IChatCache>(provider => new ChatCache(
            provider.GetRequiredService<IHive>(),
            Path.Combine(FniStoragePaths.DataDirectory, "chat-v1")
        ));
        services.AddSingleton(_ => new ImageRepository(
            Path.Combine(FniStoragePaths.DataDirectory, "images-v1")
        ));
        if (demoStore is null)
            services.AddSingleton<IPlacesService, PlacesService>();
        else
            services.AddSingleton<IPlacesService, DemoPlacesService>();
        if (demoStore is null)
            services.AddSingleton<IProfileService, ProfileService>();
        else
            services.AddSingleton<IProfileService, DemoProfileService>();
        if (demoStore is null)
            services.AddSingleton<ISessionService, SessionService>();
        else
        {
            services.AddSingleton<DemoSessionService>();
            services.AddSingleton<ISessionService>(p => p.GetRequiredService<DemoSessionService>());
        }
        if (demoStore is null)
            services.AddSingleton<IGamesApi, GamesApi>();
        else
            services.AddSingleton<IGamesApi>(new DemoGamesApi(demoStore));
        if (demoStore is null)
            services.AddSingleton<IRegistrationService, RegistrationService>();
        else
            services.AddSingleton<IRegistrationService, DemoRegistrationService>();
        builder.Build().Run<App>();
    }
}
