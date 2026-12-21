using Cnet.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Cnet.Pipeline;

public sealed class LazyUpdateScopes
{
    internal LazyUpdateScopes(IServiceProvider root, IServiceCollection registrations)
    {
        foreach (var descriptor in registrations)
        {
            if (!descriptor.IsKeyedService && descriptor.Lifetime != ServiceLifetime.Singleton
                && (descriptor.ServiceType == typeof(IUpdateMiddleware)
                    || descriptor.ServiceType == typeof(CnetRouter)
                    || descriptor.ServiceType == typeof(CnetClient)
                    || descriptor.ServiceType == typeof(IEnumerable<IUpdateMiddleware>)))
            {
                throw new InvalidOperationException("UseLazyScopes requires singleton middleware, router and client registrations.");
            }
        }

        Client = root.GetRequiredService<CnetClient>();
        Pipeline = root.GetRequiredService<UpdatePipeline>();
        _factory = root.GetRequiredService<IServiceScopeFactory>();
    }

    private readonly IServiceScopeFactory _factory;
    public CnetClient Client { get; }
    public UpdatePipeline Pipeline { get; }

    public DeferredServices Open() => new(_factory);

    public sealed class DeferredServices : IServiceProvider, IAsyncDisposable
    {
        private readonly IServiceScopeFactory _factory;
        private IServiceScope? _scope;
        private readonly object _sync = new();
        private bool _disposed;

        internal DeferredServices(IServiceScopeFactory factory) => _factory = factory;

        public object? GetService(Type serviceType) => Services.GetService(serviceType);

        internal IServiceProvider Services
        {
            get
            {
                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    return (_scope ??= _factory.CreateScope()).ServiceProvider;
                }
            }
        }

        public ValueTask DisposeAsync()
        {
            IServiceScope? scope;
            lock (_sync)
            {
                _disposed = true;
                scope = _scope;
                _scope = null;
            }

            if (scope is IAsyncDisposable asyncScope)
            {
                return asyncScope.DisposeAsync();
            }

            scope?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
