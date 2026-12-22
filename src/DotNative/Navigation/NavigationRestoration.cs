namespace DotNative;

/// <summary>Route-only checkpoint. The application owns serialization and storage.</summary>
public sealed record NavigationSnapshot(int Version, string AccountId, string[] Locations)
{
    public const int CurrentVersion = 1;
}

/// <summary>Application-owned storage. Partition records by account and replace each atomically.</summary>
public interface INavigationStateStore
{
    /// <summary>Return null when no checkpoint exists.</summary>
    Task<NavigationSnapshot?> ReadAsync(string accountId, CancellationToken cancellationToken);

    /// <summary>Replace a checkpoint or delete it when snapshot is null.</summary>
    Task WriteAsync(
        string accountId,
        NavigationSnapshot? snapshot,
        CancellationToken cancellationToken
    );
}

public enum NavigationRestoreResult
{
    Restored,
    Missing,
    Invalid,
    Superseded,
}
