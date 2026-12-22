using DotNative.Tooling;

namespace DotNative.Studio;

public sealed partial class Workspace
{
    private sealed record Review(
        string Id,
        DateTimeOffset Expires,
        ChartDocument.Change Change,
        bool Approved = false
    );

    private readonly State<Review?> review = new(null);
    private readonly string session = Guid.NewGuid().ToString("N");
    private readonly TimeProvider clock;

    internal Workspace(TimeProvider clock, ThemePreference? preference = null)
    {
        this.clock = clock;
        this.preference = preference;
        LoadTempo();
        if (preference == null)
            return;
        home.Value = string.IsNullOrEmpty(
            Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_KEY")
        );
        recent.Value = preference.LoadRecent();
        options.Value = preference.LoadOptions();
        if (preference.Load() is { } useDark)
            dark.Value = useDark;
        else
            welcome.Value = true;
    }

    public Workspace(
        IUiDispatcher dispatcher,
        IApplicationLifecycle lifecycle,
        DotNative.FilePicker.IFilePicker picker
    )
        : this(TimeProvider.System, ThemePreference.Current())
    {
        ui = dispatcher;
        filePicker = picker;
        playback = new AnimationController(dispatcher);
        lifecycle.Changed += activity =>
        {
            if (activity == ApplicationActivity.Stopping)
            {
                StopLive();
                desktopLifetime.Cancel();
                playback.Dispose();
            }
        };
        if (
            Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_FILE") is { Length: > 0 } relative
            && Path.IsPathFullyQualified(location.Value)
        )
        {
            Browse();
            LoadProject(location.Value);
            if (project != null)
                LoadSource(relative.Replace('/', Path.DirectorySeparatorChar));
        }
        var path =
            Environment.GetEnvironmentVariable("DotNativePreviewAppProject")
            ?? Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_PROJECT");
        StudioChannel? channel;
        try
        {
            if (
                string.IsNullOrWhiteSpace(path)
                || (channel = StudioChannel.ForProject(path)) == null
            )
                return;
        }
        catch (Exception e)
            when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("Studio MCP disabled. Check DOTNATIVE_STUDIO_PROJECT.");
            return;
        }
        var stop = new CancellationTokenSource();
        lifecycle.Changed += activity =>
        {
            if (activity == ApplicationActivity.Stopping)
                stop.Cancel();
        };
        _ = Listen();
        async Task Listen()
        {
            try
            {
                await channel.ServeAsync(Dispatch, stop.Token);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception e)
            {
                Console.Error.WriteLine($"Studio channel stopped ({e.GetType().Name}).");
            }
        }
        Task<StudioReply> Dispatch(StudioRequest request, CancellationToken token)
        {
            var reply = new TaskCompletionSource<StudioReply>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            dispatcher.Post(() =>
            {
                if (token.IsCancellationRequested)
                    return;
                try
                {
                    reply.SetResult(Handle(request));
                }
                catch (Exception e)
                {
                    reply.TrySetException(e);
                }
            });
            return reply.Task.WaitAsync(token);
        }
    }

    private void Cancel()
    {
        dragKey = null;
        status.Value = "";
        review.Value = null;
        proposal.Value = null;
    }

    internal void Approve(string id)
    {
        if (review.Value is { } current && current.Id == id && current.Expires > clock.GetUtcNow())
            review.Value = current with { Approved = true };
    }

    internal StudioReply Handle(StudioRequest request)
    {
        StudioReply Result(string status) => new(status, session, document.Version);
        if (review.Value is { } expired && expired.Expires <= clock.GetUtcNow())
            Cancel();
        if (
            NeedsTheme
            || creating.Value
            || AtHome
            || Coding
            || settingsOpen.Value
            || InProject
            || snapshot.Value != null
            || refreshing
            || running.Value
        )
            return Result("Open the Tempo editor.");
        if (request.Operation == "read")
        {
            return new(
                "Tempo/App.cs · Chart",
                session,
                document.Version,
                property.Value,
                document.Read(property.Value),
                document.Line(property.Value)
            );
        }
        if (request.Session != session || request.Version != document.Version)
            return Result("Stale workspace.");
        if (request.Operation == "propose")
        {
            if (proposal.Value != null)
                return Result("Review or cancel the pending change first.");
            if (
                request.Property != property.Value
                || request.Value is not { } proposed
                || proposed < ChartDocument.Range(property.Value).Min
                || proposed > ChartDocument.Range(property.Value).Max
                || request.Value == document.Read(property.Value)
            )
                return Result("Choose a different in-range value for the selected property.");
            var change = document.Propose(property.Value, request.Value.Value);
            var pending = new Review(
                Guid.NewGuid().ToString("N"),
                clock.GetUtcNow().AddMinutes(2),
                change
            );
            proposal.Value = change;
            review.Value = pending;
            return new(
                "Review in Studio",
                session,
                document.Version,
                change.Property,
                change.Value,
                document.Line(change.Property),
                change.Before,
                change.After,
                pending.Id,
                pending.Expires
            );
        }
        if (
            request.Operation != "apply"
            || review.Value is not { } current
            || current.Id != request.ProposalId
            || current.Change != proposal.Value
            || current.Change.Property != property.Value
        )
            return Result("Unknown or expired proposal.");
        if (!current.Approved)
            return Result("Approval required in Studio.");
        Apply(current.Change);
        return Result("Applied in memory.");
    }
}
