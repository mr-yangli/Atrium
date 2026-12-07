using Motte.Modularity;

namespace Motte.ObjectMapping.Mapperly;

/// <summary>Composes the Mapperly source-generator integration with Motte object mapping.</summary>
[DependsOn(typeof(MotteObjectMappingModule))]
public sealed class MotteObjectMappingMapperlyModule : MotteModule;
