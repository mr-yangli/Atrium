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

Register each source/destination pair explicitly in the owning module:

```csharp
using Spark.Modularity;
using Spark.ObjectMapping.DependencyInjection;
using Spark.ObjectMapping.Mapperly;

[DependsOn(typeof(SparkObjectMappingMapperlyModule))]
public sealed class OrdersApplicationModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.AddSparkObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();
}
```

The registration is scoped and fails during service configuration if the same pair is registered more than once. No runtime assembly scanning or reflection-based mapping is used. Use Mapperly's ignore attributes to prevent untrusted request fields from overwriting server-controlled state.
