using Microsoft.Extensions.DependencyInjection;
using Spark.Modularity;
using Spark.ObjectMapping;
using Spark.ObjectMapping.DependencyInjection;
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

    [DependsOn(typeof(SparkObjectMappingModule))]
    public sealed class ObjectMappingHostModule : SparkModule;

    public sealed record CreateUserRequest(string Name, bool IsAdministrator);

    public sealed record UserResponse(string Name, bool IsAdministrator);

    public sealed class CreateUserMapper : ISparkObjectMapper<CreateUserRequest, UserResponse>
    {
        public UserResponse Map(CreateUserRequest source) => new(source.Name, IsAdministrator: false);
    }
}
