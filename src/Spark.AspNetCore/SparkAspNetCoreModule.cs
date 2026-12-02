using Microsoft.Extensions.DependencyInjection;
using Spark.AspNetCore.Http;
using Spark.Modularity;
using Spark.Validation;

namespace Spark.AspNetCore;

[DependsOn(typeof(SparkValidationModule))]
public sealed class SparkAspNetCoreModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddExceptionHandler<SparkExceptionHandler>();
}
