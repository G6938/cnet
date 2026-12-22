namespace Cnet.Scheduling;

/// <summary>
/// Work that runs on a schedule. A job is resolved from the container for every run, so it may take
/// scoped services — a bot client, a session store, a database context — without being a singleton.
/// </summary>
public interface IScheduledJob
{
    /// <summary>
    /// Runs once. Throwing is safe: the failure is logged with the job's name and the schedule keeps
    /// its own rhythm, because a broken run should not cancel the next one.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);
}
