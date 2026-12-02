using Spark.Modularity;
using Spark.ObjectMapping;

namespace Spark.ObjectMapping.Mapperly;

/// <summary>Composes the Mapperly source-generator integration with Spark object mapping.</summary>
[DependsOn(typeof(SparkObjectMappingModule))]
public sealed class SparkObjectMappingMapperlyModule : SparkModule;
