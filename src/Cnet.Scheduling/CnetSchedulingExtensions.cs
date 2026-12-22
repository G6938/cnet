using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Cnet.Scheduling;

public static class CnetSchedulingExtensions
{
    /// <summary>
    /// Registers the scheduler. Jobs added through <see cref="AddJob{TJob}"/> run whether this is
    /// called before or after them, because the hosted service resolves its registrations lazily.
    /// </summary>
    public static IServiceCollection AddCnetScheduling(
        this IServiceCollection services,
        Action<CnetSchedulingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = services.AddOptions<CnetSchedulingOptions>();
        if (configure is not null)
        {
            options.Configure(configure);
        }

        options
            .Validate(
                o => o.TickInterval > TimeSpan.Zero,
                "CnetSchedulingOptions.TickInterval must be positive.")
            .Validate(
                o => o.JobTimeout > TimeSpan.Zero,
                "CnetSchedulingOptions.JobTimeout must be positive.");

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IScheduledJobLock, InProcessJobLock>();

        // One scheduler per container, reachable both as itself (for diagnostics and tests) and as the
        // hosted service the host starts.
        if (services.All(descriptor => descriptor.ServiceType != typeof(SchedulerService)))
        {
            services.AddSingleton<SchedulerService>();
            services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<SchedulerService>());
        }
        return services;
    }

    /// <summary>
    /// Adds a job. The job type is resolved per run, so it may take scoped services; registering the
    /// same name twice replaces the earlier schedule instead of running the job twice.
    /// </summary>
    public static IServiceCollection AddJob<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(
        System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>(
        this IServiceCollection services,
        JobSchedule schedule,
        string? name = null,
        bool runOnStart = false)
        where TJob : class, IScheduledJob
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(schedule);

        services.TryAddTransient<TJob>();
        services.AddSingleton(new JobRegistration(name ?? typeof(TJob).Name, typeof(TJob), schedule, runOnStart));
        return services;
    }
}
