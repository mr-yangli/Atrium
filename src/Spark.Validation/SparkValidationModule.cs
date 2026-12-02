using Spark.Modularity;
using Spark.Validation.DependencyInjection;

namespace Spark.Validation;

/// <summary>Registers Spark's validation contracts and default DataAnnotations validator.</summary>
public sealed class SparkValidationModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddSparkValidation();
}
