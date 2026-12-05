using Microsoft.Extensions.DependencyInjection;
using Atrium.AspNetCore;
using Atrium.AspNetCore.Security;
using Atrium.Authorization;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Pins the registration precedence the design states as "an explicit registration wins". A module is
/// allowed to improve on another module's placeholder — that is how the web subject beats the ambient one
/// and how account data beats a deny-all membership check. It is not allowed to silently discard what the
/// deployment registered, because the host learns about that from behavior, weeks later, not from a message.
/// </summary>
public sealed class AtriumRegistrationPrecedenceTests
{
    [Fact]
    public void WebModuleReplacesTheAmbientSubjectDefault()
    {
        using var provider = Build(static services => { });
        using var scope = provider.CreateScope();

        Assert.IsType<HttpContextCurrentUser>(scope.ServiceProvider.GetRequiredService<ICurrentUser>());
    }

    [Fact]
    public void HostRegisteredSubjectSurvivesTheWebModule()
    {
        using var provider = Build(static services => services.AddScoped<ICurrentUser, TestCurrentUser>());
        using var scope = provider.CreateScope();

        Assert.IsType<TestCurrentUser>(scope.ServiceProvider.GetRequiredService<ICurrentUser>());
    }

    [Fact]
    public void HostRegisteredFactorySurvivesTheWebModule()
    {
        // A factory cannot be attributed to a type, so the framework does not guess that it is its own.
        using var provider = Build(static services =>
            services.AddSingleton<ICurrentUser>(static _ => new TestCurrentUser("host", "host")));
        using var scope = provider.CreateScope();

        Assert.Equal("host", scope.ServiceProvider.GetRequiredService<ICurrentUser>().Id);
    }

    [Fact]
    public void IdentityTakesOverTheEmptyGrantStore()
    {
        // Registration order is what is under test, and the real store needs a database, so the claim is
        // read off the collection rather than from a resolved instance.
        Assert.Equal(
            typeof(AtriumPermissionGrantStore),
            Descriptor(Compose(static services => { }), typeof(IPermissionGrantStore)).ImplementationType);
    }

    [Fact]
    public void HostRegisteredGrantStoreSurvivesIdentity()
    {
        Assert.Equal(
            typeof(RecordingGrantStore),
            Descriptor(Compose(static services => services.AddScoped<IPermissionGrantStore, RecordingGrantStore>()),
                typeof(IPermissionGrantStore)).ImplementationType);
    }

    [Fact]
    public void HostRegisteredMemberValidatorSurvivesIdentity()
    {
        using var provider = Build(static services =>
            services.AddScoped<ITenantMemberValidator, DenyNothingValidator>());
        using var scope = provider.CreateScope();

        Assert.IsType<DenyNothingValidator>(scope.ServiceProvider.GetRequiredService<ITenantMemberValidator>());
    }

    static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        return Compose(configure).BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    static IServiceCollection Compose(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddHttpContextAccessor();
        configure(services);
        services.AddAtriumApplication<PrecedenceHostModule>();
        return services;
    }

    static ServiceDescriptor Descriptor(IServiceCollection services, Type contract)
    {
        // The last registration is the one the container would serve.
        return services.LastOrDefault(descriptor => descriptor.ServiceType == contract)
            ?? throw new InvalidOperationException($"Nothing registered for {contract.Name}.");
    }
}

/// <summary>
/// The two modules whose registrations are under test, composed in the order a real web host composes them
/// so the precedence question is the only variable.
/// </summary>
[DependsOn(
    typeof(AtriumAspNetCoreModule),
    typeof(AtriumAuthorizationModule),
    typeof(AtriumIdentityModule),
    typeof(AtriumMultiTenancyModule))]
sealed class PrecedenceHostModule : AtriumModule;

sealed class RecordingGrantStore : IPermissionGrantStore
{
    public ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
        PermissionGrantQuery query,
        CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PermissionGrantRecord>>([]);
}

sealed class DenyNothingValidator : ITenantMemberValidator
{
    public ValueTask<bool> IsMemberAsync(
        string? userId,
        long tenantId,
        CancellationToken cancellationToken)
        => ValueTask.FromResult(true);
}
