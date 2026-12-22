namespace Cnet.Scheduling;

/// <summary>How the scheduler behaves. Defaults suit a bot that runs a handful of small jobs.</summary>
public sealed class CnetSchedulingOptions
{
    /// <summary>
    /// How often the scheduler looks for due jobs. It decides the worst-case lateness of a run, not the
    /// schedule itself, so one second is fine for jobs measured in minutes.
    /// </summary>
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Budget for one run. A job that outlives it is cancelled and the failure is logged as a timeout,
    /// rather than holding the schedule forever. Cancellation is cooperative: the job receives a token
    /// and is expected to pass it along.
    /// </summary>
    public TimeSpan JobTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How late a run may start before it counts as a misfire. Below it, the run happens normally; above
    /// it, <see cref="MisfirePolicy"/> decides what happens to the slots that were missed.
    /// </summary>
    public TimeSpan MisfireThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>What to do with slots that passed while the job was not running.</summary>
    public JobMisfirePolicy MisfirePolicy { get; set; } = JobMisfirePolicy.Skip;

    /// <summary>Cap for <see cref="JobMisfirePolicy.CatchUp"/>, so a long outage cannot start a stampede.</summary>
    public int MaxCatchUpRuns { get; set; } = 5;

    /// <summary>
    /// How long a stopping host waits for running jobs. Whatever is still running when it expires is
    /// cancelled through the same token the job was given.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
