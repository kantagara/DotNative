// Stand-ins for the FaliNamIgrac files the slice leaves out because they exist only to
// call the AWS SDK, and for the plugin services its composition root resolves.
using DotNative;
using DotNative.GoogleMobileAds;
using DotNative.ImagePicker;
using DotNative.PdfView;
using DotNative.Toast;
using DotNative.WheelTimePicker;

namespace FaliNamIgrac;

public sealed class UnsupportedAuthenticationChallengeException(string challenge)
    : InvalidOperationException(
        "This account requires an additional sign-in challenge that this app cannot yet complete."
    )
{
    public string Challenge { get; } = challenge;
}

public interface IGroupPhotoStorage
{
    Task<string> UploadAsync(string groupId, byte[] photo, CancellationToken token);
}

public sealed class GroupPhotoStorage(ISessionService session) : IGroupPhotoStorage
{
    public Task<string> UploadAsync(string groupId, byte[] photo, CancellationToken token)
    {
        _ = session;
        throw new NotSupportedException("The comparison slice has no backend.");
    }
}

internal sealed class NoProfilePhotoStorage : IProfilePhotoStorage
{
    public Task UploadAsync(string userId, byte[] photo, CancellationToken token) =>
        throw new NotSupportedException("The comparison slice has no backend.");
}

/// <summary>
/// The toast the other three apps draw with their own controls: a short text near the bottom
/// that leaves after two seconds, shown with the framework's overlay (no native toast plugin).
/// </summary>
internal sealed class SliceToast(IOverlayPresenter overlays, IUiDispatcher dispatcher) : IToast
{
    public Task ShowAsync(string message, CancellationToken cancellationToken = default) =>
        overlays.ShowAsync<bool>(
            close =>
            {
                _ = Task.Delay(2000, CancellationToken.None)
                    .ContinueWith(_ => dispatcher.Post(() => close(true)), TaskScheduler.Default);
                return new VStack(
                    new Text(message)
                        .TextStyle(new TextStyle { Font = FniAssets.Font("Medium") })
                        .FontSize(14)
                        .ForegroundColor(Color.White)
                        .TextAlignment(TextAlignment.Center)
                        .Padding(20, 12)
                        .BackgroundColor(new Color(50, 50, 50))
                        .CornerRadius(22)
                )
                    .WidthPercent(100)
                    .HeightPercent(100)
                    .Padding(24, 0, 24, 120)
                    .MainAlignment(MainAxisAlignment.End)
                    .CrossAlignment(CrossAxisAlignment.Center);
            },
            cancellationToken
        );
}

internal sealed class NoImagePicker : IImagePicker
{
    public Task<PickedImage?> PickImageAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<PickedImage?>(null);
}

internal sealed class NoTimePicker : IWheelTimePicker
{
    public Task<TimeOnly?> ShowAsync(
        TimePickerOptions? options = null,
        CancellationToken cancellationToken = default
    ) => Task.FromResult<TimeOnly?>(null);
}

internal sealed class NoPdfViewer : IPdfViewer
{
    public Task PresentAsync(
        Uri source,
        PdfViewOptions options,
        IProgress<PdfDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default
    ) => Task.CompletedTask;
}

/// <summary>No ad SDK: consent says ads cannot be requested, so nothing is ever loaded.</summary>
internal sealed class NoAds : IPlacementMobileAds, IAdConsent
{
    private static readonly AdConsentStatus Denied = new(false, false);

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task ConfigureAsync(
        AdsRequestConfiguration configuration,
        CancellationToken cancellationToken = default
    ) => Task.CompletedTask;

    public Task<IBannerAd> LoadBannerAsync(
        string adUnitId,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException("The comparison slice has no ad SDK.");

    public Task<IAppOpenAd> LoadAppOpenAdAsync(
        string adUnitId,
        CancellationToken cancellationToken = default
    ) => throw new NotSupportedException("The comparison slice has no ad SDK.");

    public Task<AdConsentStatus> GatherAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Denied);

    public Task<AdConsentStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Denied);

    public Task<AdConsentStatus> ShowPrivacyOptionsAsync(
        CancellationToken cancellationToken = default
    ) => Task.FromResult(Denied);
}
