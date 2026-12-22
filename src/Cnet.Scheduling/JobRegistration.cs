namespace Cnet.Scheduling;

/// <summary>
/// One job and the rhythm it runs on. <see cref="RunOnStart"/> exists for the jobs whose first run
/// should not wait for a whole interval — a warm-up, a cache fill, a poll of something that moved
/// while the bot was down.
/// </summary>
public sealed record JobRegistration(string Name, Type JobType, JobSchedule Schedule, bool RunOnStart);

/// <summary>The scheduler's per-job state: when it is next due, and whether a run is still going.</summary>
internal sealed class JobState(DateTimeOffset firstDue)
{
    public DateTimeOffset NextDue { get; set; } = firstDue;

    public DateTimeOffset StartedAt { get; set; }

    public int Running;

    public int Runs;

    public int Failures;

    public int Missed;

    /// <summary>Runs still owed to a misfire policy that catches up.</summary>
    public int Pending;
}
