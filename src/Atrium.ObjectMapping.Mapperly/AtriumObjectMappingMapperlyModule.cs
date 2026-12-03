using Atrium.Modularity;
using Atrium.ObjectMapping;

namespace Atrium.ObjectMapping.Mapperly;

/// <summary>Composes the Mapperly source-generator integration with Atrium object mapping.</summary>
[DependsOn(typeof(AtriumObjectMappingModule))]
public sealed class AtriumObjectMappingMapperlyModule : AtriumModule;
