using Microsoft.Extensions.DependencyInjection;
using Riok.Mapperly.Abstractions;
using Spark.Modularity;
using Spark.ObjectMapping;
using Spark.ObjectMapping.DependencyInjection;
using Spark.ObjectMapping.Mapperly;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkObjectMappingTests
{
    [Fact]
    public void AddSparkObjectMapper_RegistersExplicitStronglyTypedMapper()
    {
        var services = new ServiceCollection();
        services.AddSparkObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();
        services.AddSparkApplication<ObjectMappingHostModule>();
        using var provider = services.BuildServiceProvider();

        var mapper = provider.GetRequiredService<ISparkObjectMapper<CreateUserRequest, UserResponse>>();
        var response = mapper.Map(new CreateUserRequest("Ada", IsAdministrator: true));

        Assert.Equal("Ada", response.Name);
        Assert.False(response.IsAdministrator);
    }

    [Fact]
    public void AddSparkObjectMapper_RejectsDuplicateSourceDestinationPair()
    {
        var services = new ServiceCollection();
        services.AddSparkObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddSparkObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>());
    }
}

[DependsOn(typeof(SparkObjectMappingMapperlyModule))]
public sealed class ObjectMappingHostModule : SparkModule;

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
public partial class CreateUserMapper : ISparkObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
