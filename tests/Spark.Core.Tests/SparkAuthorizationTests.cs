using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Spark.AspNetCore;
using Spark.Authorization;
using Spark.Modularity;
using Spark.MultiTenancy;
using Spark.Security;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkAuthorizationTests
{
    const long TenantId = 7;
    const string Manage = "Orders.Manage";
    const string Refund = "Orders.Refund";

    [Fact]
    public void PermissionDefinitionManager_FlattensCatalogAndRejectsDuplicateNames()
    {
        var manager = new PermissionDefinitionManager([new OrdersPermissionProvider()]);

        Assert.Equal([Manage, Refund], manager.GetPermissions().Select(static permission => permission.Name));
        Assert.Equal(Manage, manager.Require(Manage));
        Assert.Null(manager.Find("Orders.Missing"));
        Assert.Throws<InvalidOperationException>(() => manager.Require("Orders.Missing"));

        // Two modules claiming the same name would make grant rows ambiguous.
        Assert.Throws<InvalidOperationException>(() =>
            new PermissionDefinitionManager([new OrdersPermissionProvider(), new OrdersPermissionProvider()]));
    }

    [Fact]
    public async Task PermissionChecker_BatchesProvidersCachesAndHonorsDenials()
    {
        var store = new TestGrantStore();
        store.Records.Add((null, RolePermissionValueProvider.ProviderName, "manager", Manage, true));
        store.Records.Add((null, RolePermissionValueProvider.ProviderName, "manager", Refund, true));
        store.Records.Add((null, UserPermissionValueProvider.ProviderName, "user-1", Refund, false));

        using var provider = BuildProvider(store);
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        using (execution.Set(new SparkExecutionPrincipal("user-1", "Ada", ["manager"])))
        {
            var checker = scope.ServiceProvider.GetRequiredService<ISparkPermissionChecker>();

            Assert.True(await checker.IsGrantedAsync(Manage));
            Assert.False(await checker.IsGrantedAsync(Refund));
            Assert.False(await checker.IsGrantedAsync("Orders.Missing"));

            var batch = await checker.IsGrantedAsync([Manage, Refund, "Orders.Missing"]);
            Assert.True(batch[Manage]);
            Assert.False(batch[Refund]);
            Assert.False(batch["Orders.Missing"]);
            Assert.True(await checker.IsGrantedAnyAsync([Manage, "Orders.Missing"]));
            Assert.False(await checker.IsGrantedAnyAsync([Refund, "Orders.Missing"]));

            var calls = store.Calls;
            Assert.True(await checker.IsGrantedAsync(Manage));
            Assert.Equal(calls, store.Calls);

            await scope.ServiceProvider.GetRequiredService<ISparkPermissionCache>()
                .InvalidateUserAsync("user-1", TestContext.Current.CancellationToken);
            Assert.True(await checker.IsGrantedAsync(Manage));
            Assert.True(store.Calls > calls);
        }
    }

    [Fact]
    public async Task PermissionChecker_ScopesGrantsToTheAmbientTenant()
    {
        var store = new TestGrantStore();
        store.Records.Add((TenantId, RolePermissionValueProvider.ProviderName, "reader", Manage, true));

        using var provider = BuildProvider(store);
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (execution.Set(new SparkExecutionPrincipal("user-2", RoleNames: ["reader"])))
        {
            var checker = scope.ServiceProvider.GetRequiredService<ISparkPermissionChecker>();
            Assert.False(await checker.IsGrantedAsync(Manage));

            using (tenant.Change(TenantId))
            {
                Assert.True(await checker.IsGrantedAsync(Manage));
            }

            Assert.False(await checker.IsGrantedAsync(Manage));
        }
    }

    [Fact]
    public async Task PermissionPolicies_TreatBareNamesAsPermissionsWithoutOverridingExplicitPolicies()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        services.AddSingleton<IPermissionGrantStore>(new TestGrantStore());
        services.AddAuthorization(options => options.AddPolicy("Custom", policy => policy.RequireAuthenticatedUser()));
        services.AddSparkApplication<AuthorizationHostModule>();
        services.AddSparkPermissionPolicies();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var policies = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();

        var permission = await policies.GetPolicyAsync(Manage);
        var unknown = await policies.GetPolicyAsync("Orders.Missing");
        var custom = await policies.GetPolicyAsync("Custom");

        Assert.NotNull(permission);
        Assert.Contains(permission.Requirements, static requirement => requirement is SparkPermissionRequirement);
        Assert.NotNull(unknown);
        Assert.DoesNotContain(unknown.Requirements, static requirement => requirement is SparkPermissionRequirement);
        Assert.NotNull(custom);
        Assert.DoesNotContain(custom.Requirements, static requirement => requirement is SparkPermissionRequirement);
        Assert.Contains(
            scope.ServiceProvider.GetServices<IAuthorizationHandler>(),
            static handler => handler is SparkPermissionHandler);
    }

    [Fact]
    public async Task PermissionPolicies_AuthorizeAgainstTheAmbientExecutionPrincipal()
    {
        var store = new TestGrantStore();
        store.Records.Add((null, RolePermissionValueProvider.ProviderName, "manager", Manage, true));

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        services.AddSingleton<IPermissionGrantStore>(store);
        services.AddAuthorization();
        services.AddSparkApplication<AuthorizationHostModule>();
        services.AddSparkPermissionPolicies();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();

        using (execution.Set(new SparkExecutionPrincipal("user-1", RoleNames: ["manager"])))
        {
            Assert.True((await authorization.AuthorizeAsync(new ClaimsPrincipal(), Manage)).Succeeded);
            Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(), "Orders.Missing")).Succeeded);
        }

        // A flow without a declared principal fails closed instead of inheriting the job that queued it.
        Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(), Manage)).Succeeded);
    }

    [Fact]
    public async Task ResourceAuthorization_UsesEvaluatorsAndLetsDenialsWin()
    {
        var store = new TestGrantStore();
        store.Records.Add((null, UserPermissionValueProvider.ProviderName, "user-1", Manage, true));

        using var provider = BuildProvider(store);
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ISparkResourceAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        using (execution.Set(new SparkExecutionPrincipal("user-1")))
        {
            // Without evaluators the decision is the plain permission grant.
            var order = new TestOrder("someone-else");
            Assert.Equal(ResourceAccessDecisionKind.Allowed, (await authorization.AuthorizeAsync(order, Manage)).Kind);
            await authorization.RequireAccessAsync(order, Manage);
            await Assert.ThrowsAsync<SparkForbiddenException>(
                () => authorization.RequireAccessAsync(order, Refund).AsTask());
        }
    }

    [Fact]
    public async Task ResourceAuthorization_OwnershipEvaluatorCanAllowWithoutAGrantButNotOverrideDenial()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IResourceAccessEvaluator<TestOrder>, OwnerEvaluator>();
        services.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        services.AddSingleton<IPermissionGrantStore>(new TestGrantStore());
        services.AddSparkApplication<AuthorizationHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ISparkResourceAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        using (execution.Set(new SparkExecutionPrincipal("user-1")))
        {
            Assert.Equal(
                ResourceAccessDecisionKind.Allowed,
                (await authorization.AuthorizeAsync(new TestOrder("user-1"), Manage)).Kind);
            Assert.Equal(
                ResourceAccessDecisionKind.Denied,
                (await authorization.AuthorizeAsync(new TestOrder("someone-else"), Manage)).Kind);
        }

        var deniedServices = new ServiceCollection();
        deniedServices.AddLogging();
        deniedServices.AddScoped<IResourceAccessEvaluator<TestOrder>, OwnerEvaluator>();
        deniedServices.AddScoped<IResourceAccessEvaluator<TestOrder>, BlockedEvaluator>();
        deniedServices.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        deniedServices.AddSingleton<IPermissionGrantStore>(new TestGrantStore());
        deniedServices.AddSparkApplication<AuthorizationHostModule>();
        using var deniedProvider = deniedServices.BuildServiceProvider();
        using var deniedScope = deniedProvider.CreateScope();
        var deniedAuthorization = deniedScope.ServiceProvider.GetRequiredService<ISparkResourceAuthorizationService>();
        var deniedExecution = deniedScope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        using (deniedExecution.Set(new SparkExecutionPrincipal("user-1")))
        {
            Assert.Equal(
                ResourceAccessDecisionKind.Denied,
                (await deniedAuthorization.AuthorizeAsync(new TestOrder("user-1"), Manage)).Kind);
        }
    }

    [Fact]
    public async Task ExecutionScope_UsesDeclaredPrincipalAndTenantThenRestoresThePreviousFlow()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<SparkMultiTenancyOptions>(options => options.Tenants.Add(
            new TenantDefinition { Id = TenantId, Key = "acme", Name = "Acme" }));
        services.AddSparkApplication<AuthorizationHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (execution.Set(new SparkExecutionPrincipal("enqueue-user")))
        {
            var scopeRunner = scope.ServiceProvider.GetRequiredService<ISparkExecutionScope>();
            var principal = new SparkExecutionPrincipal("job-user", "Job", ["manager"]);

            var result = await scopeRunner.RunAsync(principal, TenantId, async cancellationToken =>
            {
                Assert.Equal("job-user", currentUser.Id);
                Assert.True(currentUser.IsInRole("manager"));
                Assert.Equal(TenantId, tenant.Id);
                cancellationToken.ThrowIfCancellationRequested();
                return 42;
            });

            Assert.Equal(42, result);
            Assert.Equal("enqueue-user", currentUser.Id);
            Assert.Null(tenant.Id);

            await scopeRunner.RunAsync(principal, null, _ =>
            {
                Assert.Equal("job-user", currentUser.Id);
                Assert.Null(tenant.Id);
                return ValueTask.CompletedTask;
            });
            Assert.Equal("enqueue-user", currentUser.Id);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                scopeRunner.RunAsync(principal, 999, _ => ValueTask.CompletedTask).AsTask());
            await Assert.ThrowsAsync<ArgumentException>(() =>
                scopeRunner.RunAsync(new SparkExecutionPrincipal(" "), null, _ => ValueTask.CompletedTask).AsTask());
        }
    }

    [Fact]
    public void HttpContextCurrentUser_FallsBackToExecutionPrincipalOnlyWithoutAnAuthenticatedRequest()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSparkApplication<WebHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<ISparkExecutionContext>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using (execution.Set(new SparkExecutionPrincipal("job-user", "Job", ["manager"])))
        {
            accessor.HttpContext = null;
            Assert.True(currentUser.IsAuthenticated);
            Assert.Equal("job-user", currentUser.Id);
            Assert.True(currentUser.IsInRole("manager"));

            accessor.HttpContext = new DefaultHttpContext();
            Assert.Equal("job-user", currentUser.Id);

            accessor.HttpContext.User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, "http-user"), new Claim(ClaimTypes.Role, "reader")],
                    "test-authentication",
                    ClaimTypes.NameIdentifier,
                    ClaimTypes.Role));
            Assert.Equal("http-user", currentUser.Id);
            Assert.True(currentUser.IsInRole("reader"));
            Assert.False(currentUser.IsInRole("manager"));
        }
    }

    static ServiceProvider BuildProvider(IPermissionGrantStore store)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        services.AddSingleton(store);
        services.AddSparkApplication<AuthorizationHostModule>();
        return services.BuildServiceProvider();
    }

    sealed record TestOrder(string OwnerId);

    sealed class OrdersPermissionProvider : IPermissionDefinitionProvider
    {
        public void Define(IPermissionDefinitionContext context)
        {
            var group = context.GetOrAddGroup("Orders");
            group.AddPermission(Manage, "Manage orders").AddChild(Refund, "Refund an order");
        }
    }

    sealed class OwnerEvaluator : IResourceAccessEvaluator<TestOrder>
    {
        public ValueTask<ResourceAccessDecision> EvaluateAsync(
            TestOrder resource,
            ResourceAccessContext context,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(string.Equals(resource.OwnerId, context.User?.Id, StringComparison.Ordinal)
                ? ResourceAccessDecision.Allow("owner")
                : ResourceAccessDecision.Undecided);
    }

    sealed class BlockedEvaluator : IResourceAccessEvaluator<TestOrder>
    {
        public ValueTask<ResourceAccessDecision> EvaluateAsync(
            TestOrder resource,
            ResourceAccessContext context,
            CancellationToken cancellationToken)
            => ValueTask.FromResult(ResourceAccessDecision.Deny("blocked"));
    }

    sealed class TestGrantStore : IPermissionGrantStore
    {
        public List<(long? TenantId, string Provider, string ResourceId, string Permission, bool Granted)> Records { get; } = [];

        public int Calls { get; private set; }

        public ValueTask<IReadOnlyList<PermissionGrantRecord>> FindAsync(
            PermissionGrantQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls++;
            var matches = Records
                .Where(record => record.TenantId == query.TenantId
                    && record.Provider == query.ProviderName
                    && query.ResourceIds.Contains(record.ResourceId)
                    && query.PermissionNames.Contains(record.Permission))
                .Select(record => new PermissionGrantRecord(record.Permission, record.Granted))
                .ToArray();
            return ValueTask.FromResult<IReadOnlyList<PermissionGrantRecord>>(matches);
        }
    }

    [DependsOn(typeof(SparkAuthorizationModule), typeof(SparkMultiTenancyModule))]
    sealed class AuthorizationHostModule : SparkModule;

    [DependsOn(typeof(SparkAspNetCoreModule))]
    sealed class WebHostModule : SparkModule;
}
