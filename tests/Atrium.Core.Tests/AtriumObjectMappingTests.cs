using Microsoft.Extensions.DependencyInjection;
using Riok.Mapperly.Abstractions;
using Atrium.Modularity;
using Atrium.ObjectMapping;
using Atrium.ObjectMapping.DependencyInjection;
using Atrium.ObjectMapping.Mapperly;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumObjectMappingTests
{
    [Fact]
    public void AddAtriumObjectMapper_RegistersExplicitStronglyTypedMapper()
    {
        var services = new ServiceCollection();
        services.AddAtriumObjectMappers();
        services.AddAtriumApplication<ObjectMappingHostModule>();
        using var provider = services.BuildServiceProvider();

        var mapper = provider.GetRequiredService<IAtriumObjectMapper<CreateUserRequest, UserResponse>>();
        var response = mapper.Map(new CreateUserRequest("Ada", IsAdministrator: true));

        Assert.Equal("Ada", response.Name);
        Assert.False(response.IsAdministrator);
    }

    [Fact]
    public void AddAtriumObjectMapper_RejectsDuplicateSourceDestinationPair()
    {
        var services = new ServiceCollection();
        services.AddAtriumObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddAtriumObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>());
    }
}

[DependsOn(typeof(AtriumObjectMappingMapperlyModule))]
public sealed class ObjectMappingHostModule : AtriumModule;

public sealed record CreateUserRequest(string Name, bool IsAdministrator);

public sealed class UserResponse
{
    public UserResponse()
    {
    }

    public string Name { get; set; } = string.Empty;

    public bool IsAdministrator { get; set; }
}

[Mapper]
public partial class CreateUserMapper : IAtriumObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
