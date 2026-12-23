using DotNative;

internal static class IdleMemoryTests
{
    private const long Burst = IdleMemory.Worthwhile;

    public static void Run()
    {
        ReleasesOnceAfterAQuietPeriod();
        WaitsWhileUpdatesContinue();
        IgnoresSmallBursts();
        ReleasesAgainOnlyAfterAnotherBurst();
    }

    private sealed class Fixture
    {
        public readonly ManualTime Time = new();
        public long Allocated;
        public int Releases;
        public readonly IdleMemory Memory;

        public Fixture() => Memory = new(Time, () => Allocated, () => Releases++);

        public void Update(long allocated)
        {
            Allocated += allocated;
            Memory.Updated();
        }

        public void Expect(int releases, string what)
        {
            if (Releases != releases)
                throw new Exception($"{what}: expected {releases} releases, got {Releases}");
        }
    }

    private static void ReleasesOnceAfterAQuietPeriod()
    {
        var idle = new Fixture();
        idle.Update(Burst);
        idle.Time.Advance(IdleMemory.Quiet / 2);
        idle.Expect(0, "Before the quiet period ends");
        idle.Time.Advance(IdleMemory.Quiet);
        idle.Expect(1, "After it");
        idle.Time.Advance(IdleMemory.Quiet * 10);
        idle.Expect(1, "While nothing happens");
    }

    private static void WaitsWhileUpdatesContinue()
    {
        var idle = new Fixture();
        for (int i = 0; i < 20; i++)
        {
            idle.Update(Burst);
            idle.Time.Advance(IdleMemory.Quiet / 4);
        }
        idle.Expect(0, "During a feed");
        if (idle.Memory.IsQuiet)
            throw new Exception("A feed is not quiet");
        idle.Time.Advance(IdleMemory.Quiet);
        idle.Expect(1, "After the feed");
        if (!idle.Memory.IsQuiet)
            throw new Exception("The end of the feed is quiet");
    }

    private static void IgnoresSmallBursts()
    {
        var idle = new Fixture();
        idle.Update(Burst - 1);
        idle.Time.Advance(IdleMemory.Quiet * 2);
        idle.Expect(0, "After a small update");
        idle.Update(1);
        idle.Time.Advance(IdleMemory.Quiet * 2);
        idle.Expect(1, "Small updates add up");
    }

    private static void ReleasesAgainOnlyAfterAnotherBurst()
    {
        var idle = new Fixture();
        idle.Update(Burst);
        idle.Time.Advance(IdleMemory.Quiet);
        idle.Update(1);
        idle.Time.Advance(IdleMemory.Quiet * 2);
        idle.Expect(1, "A blinking cursor");
        idle.Update(Burst);
        idle.Time.Advance(IdleMemory.Quiet);
        idle.Expect(2, "A second burst");
    }

    /// <summary>A clock that moves only on request and runs due timers inline.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan duration)
        {
            long end = _now + duration.Ticks;
            while (_timers.Where(timer => timer.Due <= end).MinBy(timer => timer.Due) is { } next)
            {
                _now = next.Due;
                next.Fire();
            }
            _now = end;
        }

        private sealed class ManualTimer(ManualTime time, Action callback) : ITimer
        {
            public long Due { get; private set; } = long.MaxValue;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime < TimeSpan.Zero ? long.MaxValue : time._now + dueTime.Ticks;
                return true;
            }

            public void Fire()
            {
                Due = long.MaxValue;
                callback();
            }

            public void Dispose() => Due = long.MaxValue;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
