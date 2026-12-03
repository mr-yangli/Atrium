# Atrium.ObjectMapping.Mapperly

Compile-time object mapping integration for Atrium. The package references Riok.Mapperly and exposes its compile-time attributes and analyzer to consuming projects; it does not add Mapperly runtime assets.

```csharp
using Riok.Mapperly.Abstractions;
using Atrium.ObjectMapping;

[Mapper]
public partial class CreateUserMapper : IAtriumObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
```

Mapperly generates the mapper implementation. Atrium's compile-time generator discovers all concrete `IAtriumObjectMapper<,>` implementations and creates one registration method; call it once from the owning module:

```csharp
using Atrium.Modularity;
using Atrium.ObjectMapping.DependencyInjection;
using Atrium.ObjectMapping.Mapperly;

[DependsOn(typeof(AtriumObjectMappingMapperlyModule))]
public sealed class OrdersApplicationModule : AtriumModule
{
    public override void ConfigureServices(AtriumModuleContext context)
        => context.Services.AddAtriumObjectMappers();
}
```

The generated registration is scoped and duplicate source/destination pairs produce a compile-time error. No runtime assembly scanning or reflection-based mapping is used. Use Mapperly's ignore attributes to prevent untrusted request fields from overwriting server-controlled state.
