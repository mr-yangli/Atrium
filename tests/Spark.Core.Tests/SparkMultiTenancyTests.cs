using Microsoft.Extensions.DependencyInjection;
using Spark.Modularity;
using Spark.MultiTenancy;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkMultiTenancyTests
{
    [Fact]
    public void CurrentTenant_DefaultsToHostWithoutResolution()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        Assert.False(currentTenant.IsAvailable);
        Assert.Null(currentTenant.Id);
        Assert.Null(currentTenant.Key);
        Assert.Null(currentTenant.Name);
        Assert.Null(currentTenant.Tenant);
    }

    [Fact]
    public void CurrentTenant_ChangeAppliesToFlowAndRestoresOnDispose()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var tenant = new TenantInfo(42, "acme", "Acme");

        using (currentTenant.Change(tenant))
        {
            Assert.True(currentTenant.IsAvailable);
            Assert.Equal(42, currentTenant.Id);
            Assert.Equal("acme", currentTenant.Key);
            Assert.Equal("Acme", currentTenant.Name);
        }

        Assert.False(currentTenant.IsAvailable);
        Assert.Null(currentTenant.Id);
    }

    [Fact]
    public async Task CurrentTenant_NestedChangesRestoreEachPreviousTenant()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var first = new TenantInfo(1, "first", "First");
        var second = new TenantInfo(2, "second", "Second");

        using (currentTenant.Change(first))
        {
            using (currentTenant.Change(second))
            {
                Assert.Equal(2, currentTenant.Id);
                await Task.Yield();
                Assert.Equal(2, currentTenant.Id);
            }

            Assert.Equal(1, currentTenant.Id);
        }

        Assert.Null(currentTenant.Id);
    }

    [Fact]
    public void CurrentTenant_ChangeByIdCarriesOptionalIdentifiers()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (currentTenant.Change(tenantId: 7, key: "contoso", name: "Contoso"))
        {
            Assert.Equal(7, currentTenant.Id);
            Assert.Equal("contoso", currentTenant.Key);
        }

        using (currentTenant.Change(tenantId: 8))
        {
            Assert.Equal(8, currentTenant.Id);
            Assert.Equal(string.Empty, currentTenant.Key);
            Assert.True(currentTenant.Tenant!.IsSharedDatabase);
        }

        using (currentTenant.Change(tenantId: null))
        {
            Assert.False(currentTenant.IsAvailable);
        }
    }

    [Fact]
    public async Task CurrentTenant_ChangesAreIsolatedBetweenConcurrentFlows()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        var selected = await Task.WhenAll(
            Task.Run(() => RunAsync(currentTenant, 11)),
            Task.Run(() => RunAsync(currentTenant, 12)));

        Assert.Equal<long?>([11, 12], selected);
        Assert.Null(currentTenant.Id);

        static async Task<long?> RunAsync(ICurrentTenant tenant, long tenantId)
        {
            using (tenant.Change(tenantId))
            {
                await Task.Delay(20);
                return tenant.Id;
            }
        }
    }

    [Fact]
    public void CurrentTenant_DoubleDisposeRestoresOuterTenantOnce()
    {
        using var provider = BuildProvider<TenancyAbstractionsHostModule>();
        using var scope = provider.CreateScope();
        var currentTenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();

        using (currentTenant.Change(tenantId: 1))
        {
            var inner = currentTenant.Change(tenantId: 2);
            inner.Dispose();
            inner.Dispose();

            Assert.Equal(1, currentTenant.Id);
        }
    }

    [Fact]
    public void TenantResolveSources_OnlyClientSuppliedSourcesRequireMembershipCheck()
    {
        Assert.True(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.Header));
        Assert.True(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.QueryString));
        Assert.True(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.RouteValue));
        Assert.False(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.Domain));
        Assert.False(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.Claim));
        Assert.False(TenantResolveSources.RequiresMembershipCheck(TenantResolveSource.Explicit));
    }

    [Fact]
    public void TenantStore_WithoutResolverFailsDuringComposition()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantStore>(new StubTenantStore());

        var exception = Assert.Throws<SparkModuleException>(
            () => services.AddSparkApplication<StoreOnlyHostModule>());

        Assert.Contains("ITenantResolver", exception.InnerException!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TenantResolver_WithoutStoreFailsDuringComposition()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantResolver>(new StubTenantResolver());

        var exception = Assert.Throws<SparkModuleException>(
            () => services.AddSparkApplication<ResolverOnlyHostModule>());

        Assert.Contains("ITenantStore", exception.InnerException!.Message, StringComparison.Ordinal);
    }

    static ServiceProvider BuildProvider<TStartupModule>()
        where TStartupModule : SparkModule
    {
        var services = new ServiceCollection();
        services.AddSparkApplication<TStartupModule>();
        return services.BuildServiceProvider();
    }

    [DependsOn(typeof(SparkMultiTenancyAbstractionsModule))]
    sealed class StoreOnlyHostModule : SparkModule;

    [DependsOn(typeof(SparkMultiTenancyAbstractionsModule))]
    sealed class ResolverOnlyHostModule : SparkModule;

    [DependsOn(typeof(SparkMultiTenancyAbstractionsModule))]
    sealed class TenancyAbstractionsHostModule : SparkModule;

    sealed class StubTenantStore : ITenantStore
    {
        public ValueTask<TenantInfo?> FindByKeyAsync(string key, CancellationToken cancellationToken)
            => ValueTask.FromResult<TenantInfo?>(null);

        public ValueTask<TenantInfo?> FindByIdAsync(long id, CancellationToken cancellationToken)
            => ValueTask.FromResult<TenantInfo?>(null);

        public ValueTask<IReadOnlyList<TenantInfo>> GetListAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult<IReadOnlyList<TenantInfo>>([]);
    }

    sealed class StubTenantResolver : ITenantResolver
    {
        public ValueTask<TenantResolution> ResolveAsync(CancellationToken cancellationToken)
            => ValueTask.FromResult(new TenantResolution(null, TenantResolveSource.None, true));
    }
}
