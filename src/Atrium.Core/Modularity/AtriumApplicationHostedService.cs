using Microsoft.Extensions.Hosting;

namespace Atrium.Modularity;

/// <summary>Bridges host start/stop to the module lifecycle.</summary>
public sealed class AtriumApplicationHostedService(AtriumApplication application) : IHostedService
{
    /// <summary>Initializes modules; a failure here fails startup rather than the first request.</summary>
    public Task StartAsync(CancellationToken cancellationToken)
        => application.InitializeAsync(cancellationToken).AsTask();

    /// <summary>Shuts modules down.</summary>
    public Task StopAsync(CancellationToken cancellationToken)
        => application.ShutdownAsync(cancellationToken).AsTask();
}
