using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Motte.AspNetCore;
using Motte.Authorization;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.Security;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteAuthorizationTests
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
    public async Task ADenialSurvivesAGrantingProviderRegisteredLast()
    {
        var store = new TestGrantStore();
        store.Records.Add((null, UserPermissionValueProvider.ProviderName, "user-1", Refund, false));

        // Before the checker collected grants and denials separately, the outcome depended on which
        // provider ran last — and provider order is registration order, which the convention scan now
        // decides by type name. A restrictive record must beat a grant no matter who speaks second.
        using var provider = BuildProvider(store, services => services.AddSingleton<IPermissionValueProvider, GrantEverythingProvider>());
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        using (execution.Set(new MotteExecutionPrincipal("user-1", "Ada")))
        {
            var checker = scope.ServiceProvider.GetRequiredService<IMottePermissionChecker>();
            Assert.True(await checker.IsGrantedAsync(Manage));
            Assert.False(await checker.IsGrantedAsync(Refund));
        }
    }

    [Fact]
    public async Task ExecutionPrincipalDoesNotOutliveItsScopeAcrossAnAwait()
    {
        // The migrator, the DbMigrator and every background job sets a system principal and steps out of it.
        // If the ambient write survived the using block, the next thing running on that flow would be
        // authenticated as the system even though nothing set it — which for an anonymous web request means
        // a caller asking for their own data gets the system principal instead.
        var store = new TestGrantStore();
        using var provider = BuildProvider(store);
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();

        Assert.False(currentUser.IsAuthenticated);

        using (execution.Set(new MotteExecutionPrincipal("user-1", "Ada", ["manager"])))
        {
            Assert.True(currentUser.IsAuthenticated);

            // A real suspension, so the completion continues somewhere else and cannot inherit the write
            // by accident of the thread it happened to run on.
            await Task.Yield();
            Assert.True(currentUser.IsAuthenticated);
        }

        await Task.Yield();
        Assert.False(currentUser.IsAuthenticated);
    }

    sealed class GrantEverythingProvider : IPermissionValueProvider
    {
        public string Name => "grant-all";

        public ValueTask<IReadOnlyDictionary<string, PermissionGrantState>> CheckAsync(
            PermissionCheckContext context,
            CancellationToken cancellationToken)
        {
            var states = new Dictionary<string, PermissionGrantState>(StringComparer.Ordinal);
            foreach (var name in context.PermissionNames)
            {
                states[name] = PermissionGrantState.Granted;
            }

            return ValueTask.FromResult<IReadOnlyDictionary<string, PermissionGrantState>>(states);
        }
    }

    [Fact]
    public async Task UserInvalidationRetriesADecisionWrittenUnderAnotherTenant()
    {
        // The hole: a subject's cached decision was keyed on its tenant's epoch only, so revoking from a
        // scope that is not that tenant's — a host maintenance job, work inside a cross-tenant session —
        // swept the keys but moved no counter the readers of tenant 7 consult. A decision computed before
        // the call, arriving after it, was therefore written back under a token still in use and kept the
        // revoked permission for the whole cache lifetime. The subject's own generation is the counter that
        // every one of its keys reads, in whichever tenant it was written.
        var cache = new MotteTestCache();
        var permissions = new MottePermissionCache(
            cache,
            new Microsoft.Extensions.Options.OptionsWrapper<MotteAuthorizationOptions>(
                new MotteAuthorizationOptions()));
        var token = TestContext.Current.CancellationToken;

        var stateBefore = await permissions.GetStateAsync(7, "user-9", token);
        await permissions.SetAsync(
            7,
            "user-9",
            stateBefore,
            new HashSet<string>(StringComparer.Ordinal) { Manage },
            token);
        Assert.NotNull(await permissions.GetAsync(7, "user-9", stateBefore, token));

        await permissions.InvalidateUserAsync("user-9", token);

        var stateAfter = await permissions.GetStateAsync(7, "user-9", token);
        Assert.NotEqual(stateBefore, stateAfter);

        // The late write from the pre-revocation computation is unreachable: readers ask with the new token,
        // and nothing is stored under it.
        await permissions.SetAsync(
            7,
            "user-9",
            stateBefore,
            new HashSet<string>(StringComparer.Ordinal) { Manage },
            token);
        Assert.Null(await permissions.GetAsync(7, "user-9", stateAfter, token));

        // A tenant's own epoch still moves for its own sweep, and other subjects keep their cached answers:
        // invalidating one subject must not empty the tenant.
        var peer = await permissions.GetStateAsync(7, "user-10", token);
        await permissions.InvalidateUserAsync("user-9", token);
        Assert.Equal(peer, await permissions.GetStateAsync(7, "user-10", token));
        Assert.NotEqual(peer, await permissions.GetStateAsync(7, "user-9", token));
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
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        using (execution.Set(new MotteExecutionPrincipal("user-1", "Ada", ["manager"])))
        {
            var checker = scope.ServiceProvider.GetRequiredService<IMottePermissionChecker>();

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

            await scope.ServiceProvider.GetRequiredService<IMottePermissionCache>()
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
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (execution.Set(new MotteExecutionPrincipal("user-2", RoleNames: ["reader"])))
        {
            var checker = scope.ServiceProvider.GetRequiredService<IMottePermissionChecker>();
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
        services.AddMotteApplication<AuthorizationHostModule>();
        services.AddMottePermissionPolicies();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var policies = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();

        var permission = await policies.GetPolicyAsync(Manage);
        var unknown = await policies.GetPolicyAsync("Orders.Missing");
        var custom = await policies.GetPolicyAsync("Custom");

        Assert.NotNull(permission);
        Assert.Contains(permission.Requirements, static requirement => requirement is MottePermissionRequirement);
        Assert.NotNull(unknown);
        Assert.DoesNotContain(unknown.Requirements, static requirement => requirement is MottePermissionRequirement);
        Assert.NotNull(custom);
        Assert.DoesNotContain(custom.Requirements, static requirement => requirement is MottePermissionRequirement);
        Assert.Contains(
            scope.ServiceProvider.GetServices<IAuthorizationHandler>(),
            static handler => handler is MottePermissionHandler);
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
        services.AddMotteApplication<AuthorizationHostModule>();
        services.AddMottePermissionPolicies();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();

        using (execution.Set(new MotteExecutionPrincipal("user-1", RoleNames: ["manager"])))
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
        var authorization = scope.ServiceProvider.GetRequiredService<IMotteResourceAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        using (execution.Set(new MotteExecutionPrincipal("user-1")))
        {
            // Without evaluators the decision is the plain permission grant.
            var order = new TestOrder("someone-else");
            Assert.Equal(ResourceAccessDecisionKind.Allowed, (await authorization.AuthorizeAsync(order, Manage)).Kind);
            await authorization.RequireAccessAsync(order, Manage);
            await Assert.ThrowsAsync<MotteForbiddenException>(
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
        services.AddMotteApplication<AuthorizationHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<IMotteResourceAuthorizationService>();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        using (execution.Set(new MotteExecutionPrincipal("user-1")))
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
        deniedServices.AddMotteApplication<AuthorizationHostModule>();
        using var deniedProvider = deniedServices.BuildServiceProvider();
        using var deniedScope = deniedProvider.CreateScope();
        var deniedAuthorization = deniedScope.ServiceProvider.GetRequiredService<IMotteResourceAuthorizationService>();
        var deniedExecution = deniedScope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        using (deniedExecution.Set(new MotteExecutionPrincipal("user-1")))
        {
            Assert.Equal(
                ResourceAccessDecisionKind.Denied,
                (await deniedAuthorization.AuthorizeAsync(new TestOrder("user-1"), Manage)).Kind);
        }
    }

    [Fact]
    public async Task ExecutionScopeHandsOutAProviderBuiltInsideTheDeclaredTenant()
    {
        // A tenant on its own database is routed while that scope's ORM is built, so a provider inherited
        // from the caller may already be pointing at the database that was ambient beforehand, and the work
        // writes to the wrong one while the tenant filter stamps the intended one. The overload that hands a
        // provider over creates the scope inside the tenant, which is the only ordering right by construction.
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MotteMultiTenancyOptions>(options => options.Tenants.Add(
            new TenantDefinition { Id = TenantId, Key = "acme", Name = "Acme" }));
        services.AddMotteApplication<AuthorizationHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var runner = scope.ServiceProvider.GetRequiredService<IMotteExecutionScope>();

        await runner.RunAsync(
            new MotteExecutionPrincipal("job-user", "Job", ["manager"]),
            TenantId,
            (scopeServices, cancellationToken) =>
            {
                Assert.False(ReferenceEquals(scopeServices, scope.ServiceProvider), "the action gets its own scope");
                Assert.Equal("job-user", scopeServices.GetRequiredService<ICurrentUser>().Id);
                Assert.Equal(TenantId, scopeServices.GetRequiredService<ICurrentTenant>().Id);
                cancellationToken.ThrowIfCancellationRequested();
                return ValueTask.CompletedTask;
            },
            TestContext.Current.CancellationToken);

        // Neither the subject nor the tenant outlives the scope it was declared for.
        Assert.Null(scope.ServiceProvider.GetRequiredService<ICurrentUser>().Id);
        Assert.Null(scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Id);
    }

    [Fact]
    public async Task ExecutionScope_UsesDeclaredPrincipalAndTenantThenRestoresThePreviousFlow()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<MotteMultiTenancyOptions>(options => options.Tenants.Add(
            new TenantDefinition { Id = TenantId, Key = "acme", Name = "Acme" }));
        services.AddMotteApplication<AuthorizationHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        using (execution.Set(new MotteExecutionPrincipal("enqueue-user")))
        {
            var scopeRunner = scope.ServiceProvider.GetRequiredService<IMotteExecutionScope>();
            var principal = new MotteExecutionPrincipal("job-user", "Job", ["manager"]);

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
                scopeRunner.RunAsync(new MotteExecutionPrincipal(" "), null, _ => ValueTask.CompletedTask).AsTask());
        }
    }

    [Fact]
    public void HttpContextCurrentUser_FallsBackToExecutionPrincipalOnlyWithoutAnAuthenticatedRequest()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMotteApplication<WebHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        using (execution.Set(new MotteExecutionPrincipal("job-user", "Job", ["manager"])))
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

    [Fact]
    public void ExecutionPrincipalNeitherPinsNorLeaksWithinOneScope()
    {
        // The identity cache keyed on the request principal alone, so a scope that read the subject before
        // the host declared one kept answering with the earlier subject: the job principal never applied,
        // and — read the other way round — a job that read first kept answering for the rest of the scope
        // after its own scope had ended. Both directions are permission and audit attribution.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMotteApplication<WebHostModule>();
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var execution = scope.ServiceProvider.GetRequiredService<IMotteExecutionContext>();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        var currentUser = scope.ServiceProvider.GetRequiredService<ICurrentUser>();

        accessor.HttpContext = new DefaultHttpContext();
        Assert.False(currentUser.IsAuthenticated);
        Assert.Null(currentUser.Id);

        using (execution.Set(new MotteExecutionPrincipal("job-user", "Job", ["manager"])))
        {
            Assert.Equal("job-user", currentUser.Id);
            Assert.True(currentUser.IsInRole("manager"));
        }

        Assert.False(currentUser.IsAuthenticated);
        Assert.Null(currentUser.Id);
        Assert.False(currentUser.IsInRole("manager"));
    }

    static ServiceProvider BuildProvider(IPermissionGrantStore store, Action<ServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IPermissionDefinitionProvider, OrdersPermissionProvider>();
        services.AddSingleton(store);
        services.AddMotteApplication<AuthorizationHostModule>();
        // Invoked after the module graph so an extra provider lands last in resolution order, which is the
        // adversarial position for the denial test.
        configure?.Invoke(services);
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

    [DependsOn(typeof(MotteAuthorizationModule), typeof(MotteMultiTenancyModule))]
    sealed class AuthorizationHostModule : MotteModule;

    [DependsOn(typeof(MotteAspNetCoreModule))]
    sealed class WebHostModule : MotteModule;
}
