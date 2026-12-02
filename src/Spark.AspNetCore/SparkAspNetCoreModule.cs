using Microsoft.Extensions.DependencyInjection;
using Spark.AspNetCore.Http;
using Spark.Modularity;

namespace Spark.AspNetCore;

public sealed class SparkAspNetCoreModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddExceptionHandler<SparkExceptionHandler>();
}
