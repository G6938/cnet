namespace Cnet.Scheduling;

/// <summary>
/// What a job does when it wakes to find that one or more of its slots passed while it was not running —
/// the process was down, the host was paused, or the previous run overran the rhythm. The default is
/// <see cref="Skip"/>, because a digest that runs twice is worse than one that runs late.
/// </summary>
public enum JobMisfirePolicy
{
    /// <summary>Drop the missed slots and wait for the next one.</summary>
    Skip,

    /// <summary>Run once immediately for everything that was missed, then resume the normal rhythm.</summary>
    RunOnce,

    /// <summary>Run once per missed slot, up to <see cref="CnetSchedulingOptions.MaxCatchUpRuns"/>.</summary>
    CatchUp,
}
