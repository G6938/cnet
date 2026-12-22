namespace Cnet.Scheduling;

/// <summary>How an interval schedule measures its next run.</summary>
public enum JobTiming
{
    /// <summary>Keep the rhythm: the next run is due one interval after the last due time, however long
    /// the previous run took. Slots missed while the bot was down or busy are what a misfire policy decides.</summary>
    FixedRate,

    /// <summary>Wait one interval after the previous run finished, so a slow job never piles up.</summary>
    FixedDelay,
}

/// <summary>
/// When a job runs. Two shapes cover the jobs a bot actually has: an interval, and once a day at a
/// wall-clock time. Both are computed in UTC so a deployment's time zone never moves a job silently.
/// </summary>
public sealed class JobSchedule
{
    private readonly TimeSpan? _interval;
    private readonly TimeOnly? _dailyAt;

    private JobSchedule(TimeSpan? interval, TimeOnly? dailyAt, JobTiming timing)
    {
        _interval = interval;
        _dailyAt = dailyAt;
        Timing = timing;
    }

    /// <summary>Every <paramref name="interval"/>, measured as <paramref name="timing"/> says.</summary>
    public static JobSchedule Every(TimeSpan interval, JobTiming timing = JobTiming.FixedRate)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), interval, "A schedule's interval must be positive.");
        }

        return new JobSchedule(interval, null, timing);
    }

    /// <summary>Once a day at <paramref name="utcTime"/>, with the first run on the next occurrence.</summary>
    public static JobSchedule DailyAt(TimeOnly utcTime) => new(null, utcTime, JobTiming.FixedRate);

    /// <summary>The interval of an interval schedule, or <c>null</c> for a daily one.</summary>
    public TimeSpan? Interval => _interval;

    /// <summary>How the interval is measured; meaningful only for interval schedules.</summary>
    public JobTiming Timing { get; }

    /// <summary>The first moment strictly after <paramref name="after"/> this schedule is due.</summary>
    public DateTimeOffset NextOccurrence(DateTimeOffset after)
    {
        if (_interval is { } interval)
        {
            return after + interval;
        }

        var time = _dailyAt!.Value;
        var candidate = new DateTimeOffset(after.UtcDateTime.Date.Add(time.ToTimeSpan()), TimeSpan.Zero);
        return candidate > after ? candidate : candidate.AddDays(1);
    }

    /// <summary>
    /// The first due time after <paramref name="finishedAt"/>, given that the run for
    /// <paramref name="dueTime"/> has just completed. A fixed-rate schedule keeps counting from the due
    /// time, a fixed-delay one counts from the completion — that difference is the whole point of the
    /// two timings.
    /// </summary>
    public DateTimeOffset NextAfterRun(DateTimeOffset dueTime, DateTimeOffset finishedAt)
    {
        if (_interval is not { } interval)
        {
            return NextOccurrence(finishedAt);
        }

        if (Timing == JobTiming.FixedDelay)
        {
            return finishedAt + interval;
        }

        // Fixed rate: advance in whole intervals from the slot that just ran until it is in the future.
        var next = dueTime + interval;
        if (next > finishedAt)
        {
            return next;
        }

        var missed = (long)((finishedAt - next).Ticks / interval.Ticks) + 1;
        return next + TimeSpan.FromTicks(interval.Ticks * missed);
    }

    public override string ToString() => _interval is { } interval
        ? $"every {interval} ({Timing})"
        : $"daily at {_dailyAt!.Value:HH\\:mm} UTC";
}
