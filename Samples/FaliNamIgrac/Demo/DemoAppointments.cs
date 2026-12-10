using System.Globalization;

namespace FaliNamIgrac;

// Appointment detail and organizer actions against the shared demo store.
internal sealed class DemoAppointmentsService(DemoStore store) : IMyAppointmentsService
{
    public Task<AppointmentSnapshot> LoadAsync(string gameId, int userId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var game = store.FindGame(gameId);
            if (game is null || game.Deleted)
                return Task.FromException<AppointmentSnapshot>(
                    new KeyNotFoundException("Appointment not found.")
                );
            return Task.FromResult(Snapshot(game));
        }
    }

    public Task ExecuteAsync(
        string gameId,
        int userId,
        AppointmentCommand command,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var game = store.FindGame(gameId);
            if (game is null || game.Deleted)
                return Task.FromException(new KeyNotFoundException("Appointment not found."));
            var organizer = game.Game.OrganizerId.ToString(CultureInfo.InvariantCulture);
            var self = userId.ToString(CultureInfo.InvariantCulture);
            var player = command.PlayerId?.ToString(CultureInfo.InvariantCulture);
            switch (command.Action)
            {
                case AppointmentAction.Apply:
                    if (game.Seats.Any(seat => seat.PlayerId == self))
                        break;
                    game.Seats.Add(
                        new DemoSeat(self, DemoAccount.FirstName, DemoAccount.LastName, "PENDING")
                    );
                    break;
                case AppointmentAction.Withdraw:
                    game.Seats.RemoveAll(seat =>
                        seat.PlayerId == self && seat.PlayerId != organizer
                    );
                    break;
                case AppointmentAction.Accept:
                    SetStatus(game, player, organizer, "ACCEPTED");
                    break;
                case AppointmentAction.Reject:
                    SetStatus(game, player, organizer, "REJECTED");
                    break;
                case AppointmentAction.Remove:
                case AppointmentAction.Ban:
                    game.Seats.RemoveAll(seat =>
                        seat.PlayerId == player && seat.PlayerId != organizer
                    );
                    break;
                case AppointmentAction.Delete:
                    game.Deleted = true;
                    break;
                case AppointmentAction.Rate:
                    // Ratings are not persisted in demo mode.
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(command));
            }
            return Task.CompletedTask;
        }
    }

    private static void SetStatus(DemoGame game, string? playerId, string organizer, string status)
    {
        if (playerId is null || playerId == organizer)
            return;
        var index = game.Seats.FindIndex(seat => seat.PlayerId == playerId);
        if (index < 0)
            return;
        var seat = game.Seats[index];
        game.Seats[index] = seat with { Status = status };
    }

    // Caller must hold store.Gate. The organizer is never listed as a player, matching the backend.
    private static AppointmentSnapshot Snapshot(DemoGame game)
    {
        var organizer = game.Game.OrganizerId.ToString(CultureInfo.InvariantCulture);
        return new AppointmentSnapshot(
            game.Game.Id,
            game.Game.OrganizerId,
            game.Game.Organizer,
            game.Game.Date.DateTime.Date,
            TimeOnly.Parse(game.Game.Start, CultureInfo.InvariantCulture).ToTimeSpan(),
            TimeOnly.Parse(game.Game.End, CultureInfo.InvariantCulture).ToTimeSpan(),
            game.Game.SportId,
            false,
            false,
            game.Seats.Where(seat => seat.PlayerId != organizer)
                .Select(seat => new AppointmentPlayer(
                    int.Parse(seat.PlayerId, CultureInfo.InvariantCulture),
                    seat.FirstName + " " + seat.LastName,
                    seat.Status
                ))
                .ToArray()
        );
    }
}

// The game editor needs a configured backend. Demo mode rejects edits without contacting one.
internal sealed class DemoGameEditorApi : IGameEditorApi
{
    public Task<GameEditorAppointment> LoadAsync(string id, CancellationToken token) =>
        Task.FromException<GameEditorAppointment>(new NotSupportedException(DemoText.Unavailable));

    public Task<string> CreateAsync(GameEditorCreate request, CancellationToken token) =>
        Task.FromException<string>(new NotSupportedException(DemoText.Unavailable));

    public Task UpdateAsync(string id, GameEditorUpdate request, CancellationToken token) =>
        Task.FromException(new NotSupportedException(DemoText.Unavailable));
}

// Moderation is off in demo mode: nobody is banned or an admin, and writes are refused locally.
internal sealed class DemoReportingApi : IReportingApi
{
    public Task CreateAsync(
        ReportingAccount account,
        int reportedUserId,
        string reason,
        CancellationToken token
    ) => Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task<ReportingBanStatus> BanAsync(ReportingAccount account, CancellationToken token) =>
        Task.FromResult(new ReportingBanStatus(false));

    public Task<bool> AdminAsync(ReportingAccount account, CancellationToken token) =>
        Task.FromResult(false);

    public Task<IReadOnlyList<ModerationReport>> ReportsAsync(
        ReportingAccount account,
        CancellationToken token
    ) => Task.FromResult<IReadOnlyList<ModerationReport>>([]);

    public Task UpdateAsync(
        ReportingAccount account,
        int reportId,
        UpdateUserReport decision,
        CancellationToken token
    ) => Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task RevokeAsync(ReportingAccount account, int reportId, CancellationToken token) =>
        Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task<int> UnbanAsync(ReportingAccount account, int userId, CancellationToken token) =>
        Task.FromException<int>(new NotSupportedException(DemoText.Unavailable));
}
