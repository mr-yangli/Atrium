using Microsoft.Extensions.Hosting;

namespace Atrium.Modularity;

public sealed class AtriumApplicationHostedService(AtriumApplication application) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
        => application.InitializeAsync(cancellationToken).AsTask();

    public Task StopAsync(CancellationToken cancellationToken)
        => application.ShutdownAsync(cancellationToken).AsTask();
}
