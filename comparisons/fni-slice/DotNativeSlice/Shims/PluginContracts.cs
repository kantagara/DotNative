// Managed stand-ins for the plugin types FaliNamIgrac's screens and services name.
// The slice links no plugin package and no native SDK, so each contract is declared
// here with the same shape, and only what the seven comparison screens need works:
// preferences and secure storage persist to app-private files (what MAUI Essentials
// gives the MAUI slice); everything else is inert.
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotNative;
using DotNative.Plugins;

namespace DotNative.Toast
{
    public interface IToast
    {
        Task ShowAsync(string message, CancellationToken cancellationToken = default);
    }
}

namespace DotNative.Preferences
{
    public interface IPreferences
    {
        Task<T> GetAsync<T>(string key, T fallback, CancellationToken cancellationToken = default);
        Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default);
        Task<bool> ContainsKeyAsync(string key, CancellationToken cancellationToken = default);
        Task RemoveAsync(string key, CancellationToken cancellationToken = default);
        Task ClearAsync(CancellationToken cancellationToken = default);
    }

    public static class Preferences
    {
        private static readonly FniSlice.Shims.FileStore Store = new("preferences.tsv");

        public static IPreferences Create(
            IPlatformChannels? channels,
            PresentationTarget target,
            string? applicationId = null
        ) => new FilePreferences(Store);

        private sealed class FilePreferences(FniSlice.Shims.FileStore store) : IPreferences
        {
            public Task<T> GetAsync<T>(
                string key,
                T fallback,
                CancellationToken cancellationToken = default
            )
            {
                var text = store.Read(key);
                if (text is null)
                    return Task.FromResult(fallback);
                object? value = fallback switch
                {
                    string => text,
                    bool => bool.Parse(text),
                    int => int.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
                    long => long.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
                    double => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
                    _ when typeof(T) == typeof(string) => text,
                    _ => throw new NotSupportedException(typeof(T).Name),
                };
                return Task.FromResult((T)value!);
            }

            public Task SetAsync<T>(
                string key,
                T value,
                CancellationToken cancellationToken = default
            )
            {
                store.Write(
                    key,
                    Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
                );
                return Task.CompletedTask;
            }

            public Task<bool> ContainsKeyAsync(
                string key,
                CancellationToken cancellationToken = default
            ) => Task.FromResult(store.Read(key) is not null);

            public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
            {
                store.Write(key, null);
                return Task.CompletedTask;
            }

            public Task ClearAsync(CancellationToken cancellationToken = default)
            {
                store.Clear();
                return Task.CompletedTask;
            }
        }
    }
}

namespace DotNative.SecureStorage
{
    public interface ISecureStorage
    {
        Task<string?> ReadAsync(string key, CancellationToken cancellationToken = default);
        Task WriteAsync(string key, string? value, CancellationToken cancellationToken = default);
        Task DeleteAsync(string key, CancellationToken cancellationToken = default);
        Task<bool> ContainsKeyAsync(string key, CancellationToken cancellationToken = default);
        Task<IReadOnlyDictionary<string, string>> ReadAllAsync(
            CancellationToken cancellationToken = default
        );
        Task DeleteAllAsync(CancellationToken cancellationToken = default);
    }

    public sealed class SecureStorageUnavailableException(string message, Exception? inner = null)
        : Exception(message, inner);

    /// <summary>Demo data only: an app-private file, not the keystore.</summary>
    public static class SecureStorage
    {
        private static readonly FniSlice.Shims.FileStore Store = new("secure.tsv");

        public static ISecureStorage Create(
            IPlatformChannels? channels,
            PresentationTarget target,
            string? applicationId = null
        ) => new FileSecureStorage(Store);

        private sealed class FileSecureStorage(FniSlice.Shims.FileStore store) : ISecureStorage
        {
            public Task<string?> ReadAsync(
                string key,
                CancellationToken cancellationToken = default
            ) => Task.FromResult(store.Read(key));

            public Task WriteAsync(
                string key,
                string? value,
                CancellationToken cancellationToken = default
            )
            {
                store.Write(key, value);
                return Task.CompletedTask;
            }

            public Task DeleteAsync(string key, CancellationToken cancellationToken = default) =>
                WriteAsync(key, null, cancellationToken);

            public Task<bool> ContainsKeyAsync(
                string key,
                CancellationToken cancellationToken = default
            ) => Task.FromResult(store.Read(key) is not null);

            public Task<IReadOnlyDictionary<string, string>> ReadAllAsync(
                CancellationToken cancellationToken = default
            ) => Task.FromResult(store.All());

            public Task DeleteAllAsync(CancellationToken cancellationToken = default)
            {
                store.Clear();
                return Task.CompletedTask;
            }
        }
    }
}

namespace DotNative.WheelDatePicker
{
    public interface IWheelDatePicker
    {
        Task<DateOnly?> ShowAsync(
            DatePickerOptions? options = null,
            CancellationToken cancellationToken = default
        );
    }

    public enum DatePickerRenderer
    {
        Automatic,
        SharedWheel,
    }

    public sealed record DatePickerOptions
    {
        public DatePickerRenderer Renderer { get; init; } = DatePickerRenderer.Automatic;
        public string? Locale { get; init; }
        public DateOnly MinimumDate { get; init; } = new(1900, 1, 1);
        public DateOnly MaximumDate { get; init; } = new(2100, 12, 31);
        public DateOnly? InitialDate { get; init; }
        public string Title { get; init; } = "Choose date";
        public string ConfirmText { get; init; } = "OK";
        public string CancelText { get; init; } = "Cancel";
        public bool Looping { get; init; } = true;
        public uint BackgroundColor { get; init; } = 0xfff6f6f6;
        public uint TextColor { get; init; } = 0xff000000;
        public string FontFamily { get; init; } = "sans-serif";
        public string TitleFontFamily { get; init; } = "sans-serif";
        public string ActionFontFamily { get; init; } = "sans-serif";
        public EdgeInsets SafeArea { get; init; }
        public float FontSize { get; init; } = 16;
        public uint ItemColor { get; init; } = 0xff000000;
        public float TitleFontSize { get; init; } = 24;
        public float ActionFontSize { get; init; } = 14;
        public byte[]? FontData { get; init; }
        public byte[]? TitleFontData { get; init; }
        public byte[]? ActionFontData { get; init; }
    }

    /// <summary>The comparison screens never open a date picker.</summary>
    public static class WheelDatePicker
    {
        public static Task<DateOnly?> ShowAsync(
            IOverlayPresenter overlays,
            IUiDispatcher dispatcher,
            IPlatformChannels channels,
            PresentationTarget target,
            DatePickerOptions? options = null,
            CancellationToken cancellationToken = default
        ) => Task.FromResult<DateOnly?>(null);
    }
}

namespace DotNative.WheelTimePicker
{
    public interface IWheelTimePicker
    {
        Task<TimeOnly?> ShowAsync(
            TimePickerOptions? options = null,
            CancellationToken cancellationToken = default
        );
    }

    public enum TimePickerRenderer
    {
        Automatic,
        SharedWheel,
    }

    public sealed record TimePickerOptions
    {
        public TimePickerRenderer Renderer { get; init; } = TimePickerRenderer.Automatic;
        public TimeOnly? InitialTime { get; init; }
        public int MinuteInterval { get; init; } = 1;
        public bool Is24Hour { get; init; } = true;
        public string? Locale { get; init; }
        public string Title { get; init; } = "Choose time";
        public string ConfirmText { get; init; } = "OK";
        public string CancelText { get; init; } = "Cancel";
        public bool Looping { get; init; } = true;
        public uint BackgroundColor { get; init; } = 0xfff6f6f6;
        public uint TextColor { get; init; } = 0xff000000;
        public string FontFamily { get; init; } = "sans-serif";
        public string TitleFontFamily { get; init; } = "sans-serif";
        public string ActionFontFamily { get; init; } = "sans-serif";
        public EdgeInsets SafeArea { get; init; }
        public float FontSize { get; init; } = 16;
        public uint ItemColor { get; init; } = 0xff000000;
        public float TitleFontSize { get; init; } = 24;
        public float ActionFontSize { get; init; } = 14;
        public byte[]? FontData { get; init; }
        public byte[]? TitleFontData { get; init; }
        public byte[]? ActionFontData { get; init; }
    }
}

namespace DotNative.GoogleMobileAds
{
    public sealed record AdConsentStatus(bool CanRequestAds, bool PrivacyOptionsRequired);

    public sealed record AdsRequestConfiguration(
        IReadOnlyList<string>? TestDeviceIds = null,
        bool TagForUnderAgeOfConsent = false
    );

    public interface IAdConsent
    {
        Task<AdConsentStatus> GatherAsync(CancellationToken cancellationToken = default);
        Task<AdConsentStatus> GetStatusAsync(CancellationToken cancellationToken = default);
        Task<AdConsentStatus> ShowPrivacyOptionsAsync(
            CancellationToken cancellationToken = default
        );
    }

    public interface IPlacementMobileAds
    {
        Task InitializeAsync(CancellationToken cancellationToken = default);
        Task ConfigureAsync(
            AdsRequestConfiguration configuration,
            CancellationToken cancellationToken = default
        );
        Task<IBannerAd> LoadBannerAsync(
            string adUnitId,
            CancellationToken cancellationToken = default
        );
        Task<IAppOpenAd> LoadAppOpenAdAsync(
            string adUnitId,
            CancellationToken cancellationToken = default
        );
    }

    public interface IBannerAd : IAsyncDisposable
    {
        Element View { get; }
    }

    public interface IAppOpenAd : IAsyncDisposable
    {
        DateTimeOffset LoadedAt { get; }
        Task ShowAsync(CancellationToken cancellationToken = default);
    }
}

namespace DotNative.Firebase
{
    public interface IFirebaseMessaging
    {
        Task<string> GetTokenAsync(CancellationToken cancellationToken = default);
        Task<string> RequestNotificationPermissionAsync(
            CancellationToken cancellationToken = default
        );
        IAsyncEnumerable<IReadOnlyDictionary<string, string>> Messages(
            CancellationToken cancellationToken = default
        );
    }

    public interface IFirebaseRemoteConfig
    {
        Task FetchRemoteConfigAsync(CancellationToken cancellationToken = default);
        Task<string> GetRemoteStringAsync(
            string key,
            CancellationToken cancellationToken = default
        );
    }
}

namespace DotNative.Hive
{
    // Contract only: the slice registers no chat cache, so no box is ever opened.
    public interface IHive
    {
        Task<IHiveBox> OpenBoxAsync(
            string name,
            ReadOnlyMemory<byte> encryptionKey = default,
            CancellationToken cancellationToken = default
        );
    }

    public interface IHiveBox : IDisposable
    {
        void Put<T>(
            string key,
            T value,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type
        );
        T? Get<T>(string key, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type);
    }

    public static class HiveJsonMigration
    {
        public static Task ImportLegacyJsonAsync<T>(
            this IHiveBox box,
            string key,
            string directory,
            string legacyKey,
            System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type,
            CancellationToken cancellationToken = default
        ) => Task.CompletedTask;
    }

    public static class HiveKeys
    {
        public static string Hash(string key)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        }
    }
}

namespace DotNative.Cognito
{
    public sealed record CognitoTokens(
        string AccessToken,
        string RefreshToken,
        int ExpiresIn,
        string IdToken
    );

    public sealed class CognitoProvider
    {
        private CognitoProvider(string identityProvider) => IdentityProvider = identityProvider;

        public string IdentityProvider { get; }
        public static CognitoProvider Google { get; } = new("Google");
        public static CognitoProvider Apple { get; } = new("SignInWithApple");
        public static CognitoProvider Facebook { get; } = new("Facebook");
    }

    public interface ICognitoHostedUi
    {
        Task<CognitoTokens> SignInAsync(
            CognitoProvider provider,
            CancellationToken cancellationToken = default
        );
    }
}

// The two AWS SDK names the account-deletion contract file mentions. Nothing implements them.
namespace Amazon.CognitoIdentityProvider
{
    public interface IAmazonCognitoIdentityProvider
    {
        Task DeleteUserAsync(Model.DeleteUserRequest request, CancellationToken token);
    }
}

namespace Amazon.CognitoIdentityProvider.Model
{
    public sealed class DeleteUserRequest
    {
        public string? AccessToken { get; set; }
    }
}

namespace DotNative.PdfView
{
    public sealed record PdfViewOptions(
        string Title,
        int InitialPage = 0,
        int MaxBytes = 32 * 1024 * 1024,
        int CacheDays = 7,
        int MaxCachedFiles = 20,
        PdfViewLabels? Labels = null
    );

    public sealed record PdfViewLabels(string Close, string PreviousPage, string NextPage);

    public sealed record PdfDownloadProgress(long Bytes, long? TotalBytes);

    public interface IPdfViewer
    {
        Task PresentAsync(
            Uri source,
            PdfViewOptions options,
            IProgress<PdfDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default
        );
    }
}

namespace DotNative.ImagePicker
{
    public interface IImagePicker
    {
        Task<PickedImage?> PickImageAsync(CancellationToken cancellationToken = default);
    }

    public sealed class PickedImage : IAsyncDisposable
    {
        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Stream.Null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

namespace FniSlice.Shims
{
    /// <summary>String key/value file in the app's private data directory.</summary>
    internal sealed class FileStore(string name)
    {
        private readonly object gate = new();
        private Dictionary<string, string>? values;

        private string Path =>
            System.IO.Path.Combine(FaliNamIgrac.FniStoragePaths.DataDirectory, name);

        public string? Read(string key)
        {
            lock (gate)
                return Load().GetValueOrDefault(key);
        }

        public IReadOnlyDictionary<string, string> All()
        {
            lock (gate)
                return new Dictionary<string, string>(Load());
        }

        public void Write(string key, string? value)
        {
            lock (gate)
            {
                var all = Load();
                if (value is null)
                    all.Remove(key);
                else
                    all[key] = value;
                Save(all);
            }
        }

        public void Clear()
        {
            lock (gate)
            {
                Load().Clear();
                Save(values!);
            }
        }

        private Dictionary<string, string> Load()
        {
            if (values is not null)
                return values;
            values = new(StringComparer.Ordinal);
            try
            {
                if (File.Exists(Path))
                    values =
                        JsonSerializer.Deserialize(
                            File.ReadAllText(Path),
                            FileStoreJson.Default.DictionaryStringString
                        ) ?? values;
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                values = new(StringComparer.Ordinal);
            }
            return values;
        }

        private void Save(Dictionary<string, string> all)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temporary = Path + ".tmp";
            File.WriteAllText(
                temporary,
                JsonSerializer.Serialize(all, FileStoreJson.Default.DictionaryStringString)
            );
            File.Move(temporary, Path, overwrite: true);
        }
    }

    [System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
    internal sealed partial class FileStoreJson
        : System.Text.Json.Serialization.JsonSerializerContext;
}
