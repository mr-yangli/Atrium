using Microsoft.Extensions.Hosting;

namespace Spark.Modularity;

public sealed class SparkApplicationHostedService(SparkApplication application) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
        => application.InitializeAsync(cancellationToken).AsTask();

    public Task StopAsync(CancellationToken cancellationToken)
        => application.ShutdownAsync(cancellationToken).AsTask();
}
