# Spark.ObjectMapping.Mapperly

Compile-time object mapping integration for Spark. The package references Riok.Mapperly and exposes its compile-time attributes and analyzer to consuming projects; it does not add Mapperly runtime assets.

```csharp
using Riok.Mapperly.Abstractions;
using Spark.ObjectMapping;

[Mapper]
public partial class CreateUserMapper : ISparkObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
```

Mapperly generates the mapper implementation. Spark's compile-time generator discovers all concrete `ISparkObjectMapper<,>` implementations and creates one registration method; call it once from the owning module:

```csharp
using Spark.Modularity;
using Spark.ObjectMapping.DependencyInjection;
using Spark.ObjectMapping.Mapperly;

[DependsOn(typeof(SparkObjectMappingMapperlyModule))]
public sealed class OrdersApplicationModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddSparkObjectMappers();
}
```

The generated registration is scoped and duplicate source/destination pairs produce a compile-time error. No runtime assembly scanning or reflection-based mapping is used. Use Mapperly's ignore attributes to prevent untrusted request fields from overwriting server-controlled state.
