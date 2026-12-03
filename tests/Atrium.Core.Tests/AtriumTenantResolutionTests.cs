using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Atrium.MultiTenancy;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumTenantResolutionTests
{
    static readonly TenantInfo Acme = new(1, "acme", "Acme");
    static readonly TenantInfo Globex = new(2, "globex", "Globex");

    [Fact]
    public async Task ResolveAsync_WithoutCandidatesSelectsHost()
    {
        var resolution = await ResolveAsync(new TestCurrentUser());

        Assert.False(resolution.IsAvailable);
        Assert.False(resolution.IsRejected);
        Assert.True(resolution.IsValidated);
        Assert.Equal(TenantResolveSource.None, resolution.Source);
    }

    [Fact]
    public async Task ResolveAsync_DomainCandidateIsTrustedWithoutMembership()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(),
            validator: new ThrowingMemberValidator(),
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Domain))]);

        Assert.Equal(Acme, resolution.Tenant);
        Assert.True(resolution.IsValidated);
        Assert.Equal(TenantResolveSource.Domain, resolution.Source);
    }

    [Fact]
    public async Task ResolveAsync_RejectsClientCandidateForAnonymousRequest()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(),
            configure: options => options.AllowClientTenantSelection = true,
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Header))]);

        Assert.True(resolution.IsRejected);
        Assert.Null(resolution.Tenant);
        Assert.Contains("authenticated", resolution.FailureReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResolveAsync_GrantsClientCandidateWhenSubjectIsMember()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(id: "user-7"),
            validator: new StaticMemberValidator("user-7"),
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Header))]);

        Assert.Equal(Acme, resolution.Tenant);
        Assert.True(resolution.IsValidated);
    }

    [Fact]
    public async Task ResolveAsync_RejectsClientCandidateWhenSubjectIsNotMember()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(id: "user-8"),
            validator: new StaticMemberValidator("user-7"),
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.QueryString))]);

        Assert.True(resolution.IsRejected);
        Assert.Contains("member", resolution.FailureReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResolveAsync_AdoptsTenantClaimWhenRequestSelectsNone()
    {
        var resolution = await ResolveAsync(new TestCurrentUser(
            id: "user-7",
            claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "2" }));

        Assert.Equal(Globex, resolution.Tenant);
        Assert.Equal(TenantResolveSource.Claim, resolution.Source);
        Assert.True(resolution.IsValidated);
    }

    [Fact]
    public async Task ResolveAsync_RejectsTenantClaimForUnknownTenant()
    {
        var resolution = await ResolveAsync(new TestCurrentUser(
            id: "user-7",
            claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "99" }));

        Assert.True(resolution.IsRejected);
        Assert.Null(resolution.Tenant);
    }

    [Fact]
    public async Task ResolveAsync_RejectsMalformedTenantClaim()
    {
        var resolution = await ResolveAsync(new TestCurrentUser(
            id: "user-7",
            claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "not-a-tenant" }));

        Assert.True(resolution.IsRejected);
        Assert.Contains("claim", resolution.FailureReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ResolveAsync_RejectsCandidateThatContradictsTenantClaim()
    {
        // The token is bound to Globex, so a header naming Acme is a substitution attempt, not a switch.
        var resolution = await ResolveAsync(
            new TestCurrentUser(
                id: "user-7",
                claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "2" }),
            configure: options => options.AllowClientTenantSelection = true,
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Header))]);

        Assert.True(resolution.IsRejected);
        Assert.Null(resolution.Tenant);
    }

    [Fact]
    public async Task ResolveAsync_TrustsCandidateThatMatchesTokenTenantWithoutMembershipLookup()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(
                id: "user-7",
                claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "1" }),
            validator: new ThrowingMemberValidator(),
            configure: options => options.AllowClientTenantSelection = true,
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Header))]);

        Assert.Equal(Acme, resolution.Tenant);
        Assert.True(resolution.IsValidated);
    }

    [Fact]
    public async Task ResolveAsync_IgnoresTenantClaimWhenDisabled()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(
                id: "user-7",
                claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "2" }),
            configure: options => options.ResolveFromUserClaim = false);

        Assert.False(resolution.IsAvailable);
        Assert.False(resolution.IsRejected);
    }

    [Fact]
    public async Task ResolveAsync_HostOutcomeContradictingTokenTenantIsRejected()
    {
        // A token bound to a tenant must not be served host-wide data because the URL looked like a host route.
        var resolution = await ResolveAsync(
            new TestCurrentUser(
                id: "user-7",
                claims: new Dictionary<string, string> { [AtriumTenantClaimTypes.TenantId] = "1" }),
            contributors: [new StubContributor(TenantResolveOutcome.Host(TenantResolveSource.Domain))]);

        Assert.True(resolution.IsRejected);
        Assert.Null(resolution.Tenant);
    }

    [Fact]
    public async Task ResolveAsync_UnknownCandidateIsRejectedNotHosted()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(),
            contributors: [new StubContributor(TenantResolveOutcome.Unknown(TenantResolveSource.Header))]);

        Assert.True(resolution.IsRejected);
        Assert.False(resolution.IsValidated);
    }

    [Fact]
    public async Task ResolveAsync_ExplicitHostOutcomeSelectsHost()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(),
            contributors: [new StubContributor(TenantResolveOutcome.Host(TenantResolveSource.Domain))]);

        Assert.False(resolution.IsAvailable);
        Assert.False(resolution.IsRejected);
        Assert.Equal(TenantResolveSource.Domain, resolution.Source);
    }

    [Fact]
    public async Task ResolveAsync_FirstDecidingContributorWins()
    {
        var resolution = await ResolveAsync(
            new TestCurrentUser(),
            contributors:
            [
                new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Domain)),
                new StubContributor(TenantResolveOutcome.Resolved(Globex, TenantResolveSource.Header)),
            ]);

        Assert.Equal(Acme, resolution.Tenant);
    }

    [Fact]
    public async Task ResolveAsync_RecordsResolutionForTheScope()
    {
        var resolutionContext = new TenantResolutionContext();
        var resolver = CreateResolver(
            new TestCurrentUser(),
            resolutionContext: resolutionContext,
            contributors: [new StubContributor(TenantResolveOutcome.Resolved(Acme, TenantResolveSource.Domain))]);

        var resolution = await resolver.ResolveAsync(TestContext.Current.CancellationToken);

        Assert.Equal(resolution, resolutionContext.Resolution);
    }

    [Fact]
    public async Task ResolveAsync_HonoursCancellation()
    {
        var resolver = CreateResolver(new TestCurrentUser());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync(cancellation.Token).AsTask());
    }

    [Fact]
    public async Task ConfigurationStore_ReadsEnabledTenantsAndRejectsBrokenRegistrations()
    {
        var options = new AtriumMultiTenancyOptions();
        options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
        options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex", IsEnabled = false });
        var store = new ConfigurationTenantStore(new OptionsWrapper<AtriumMultiTenancyOptions>(options));

        Assert.Equal(1, (await store.FindByIdAsync(1, TestContext.Current.CancellationToken))!.Id);
        Assert.Null(await store.FindByIdAsync(2, TestContext.Current.CancellationToken));
        Assert.Equal("acme", (await store.FindByKeyAsync("ACME", TestContext.Current.CancellationToken))!.Key);
        Assert.Single(await store.GetListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ConfigurationStore_RejectsDuplicateKeys()
    {
        var options = new AtriumMultiTenancyOptions();
        options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
        options.Tenants.Add(new TenantDefinition { Id = 2, Key = "Acme", Name = "Other" });

        Assert.Throws<InvalidOperationException>(() => new ConfigurationTenantStore(new OptionsWrapper<AtriumMultiTenancyOptions>(options)));
    }

    [Fact]
    public void ConfigurationStore_RejectsDatabasePerTenantWithoutConnectionString()
    {
        var options = new AtriumMultiTenancyOptions();
        options.Tenants.Add(new TenantDefinition
        {
            Id = 1,
            Key = "acme",
            Name = "Acme",
            StorageMode = TenantStorageMode.DatabasePerTenant,
        });

        var exception = Assert.Throws<InvalidOperationException>(
            () => new ConfigurationTenantStore(new OptionsWrapper<AtriumMultiTenancyOptions>(options)));
        Assert.Contains("ConnectionStringName", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigurationStore_RejectsDomainMappingToUnknownTenant()
    {
        var options = new AtriumMultiTenancyOptions();
        options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
        options.DomainMappings.Add(new TenantDomainMapping("acme.test", "ghost"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => new ConfigurationTenantStore(new OptionsWrapper<AtriumMultiTenancyOptions>(options)));
        Assert.Contains("ghost", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TenantCandidateResolver_ReadsKeyThenIdentifier()
    {
        var store = CreateStore();

        Assert.Equal(Acme, await TenantCandidateResolver.ResolveAsync(store, " acme ", TestContext.Current.CancellationToken));
        Assert.Equal(Globex, await TenantCandidateResolver.ResolveAsync(store, "2", TestContext.Current.CancellationToken));
        Assert.Null(await TenantCandidateResolver.ResolveAsync(store, " ", TestContext.Current.CancellationToken));
        Assert.Null(await TenantCandidateResolver.ResolveAsync(store, "ghost", TestContext.Current.CancellationToken));
    }

    static AtriumTenantResolver CreateResolver(
        ICurrentUser currentUser,
        ITenantMemberValidator? validator = null,
        Action<AtriumMultiTenancyOptions>? configure = null,
        TenantResolutionContext? resolutionContext = null,
        ITenantResolveContributor[]? contributors = null)
    {
        var options = new AtriumMultiTenancyOptions();
        configure?.Invoke(options);
        return new AtriumTenantResolver(
            contributors ?? [],
            CreateStore(),
            currentUser,
            validator ?? new StaticMemberValidator(),
            resolutionContext ?? new TenantResolutionContext(),
            new OptionsWrapper<AtriumMultiTenancyOptions>(options),
            new ServiceCollection().BuildServiceProvider());
    }

    static ITenantStore CreateStore()
    {
        var options = new AtriumMultiTenancyOptions();
        options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
        options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
        return new ConfigurationTenantStore(new OptionsWrapper<AtriumMultiTenancyOptions>(options));
    }

    static Task<TenantResolution> ResolveAsync(
        ICurrentUser currentUser,
        ITenantMemberValidator? validator = null,
        Action<AtriumMultiTenancyOptions>? configure = null,
        ITenantResolveContributor[]? contributors = null)
        => CreateResolver(currentUser, validator, configure, contributors: contributors)
            .ResolveAsync(TestContext.Current.CancellationToken)
            .AsTask();

    sealed class StubContributor(TenantResolveOutcome outcome) : ITenantResolveContributor
    {
        public ValueTask<TenantResolveOutcome> ResolveAsync(
            ITenantResolveContext context,
            CancellationToken cancellationToken) => ValueTask.FromResult(outcome);
    }

    sealed class StaticMemberValidator(params string[] memberUserIds) : ITenantMemberValidator
    {
        public ValueTask<bool> IsMemberAsync(
            string? userId,
            long tenantId,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(userId is not null && memberUserIds.Contains(userId, StringComparer.Ordinal));
    }

    sealed class ThrowingMemberValidator : ITenantMemberValidator
    {
        public ValueTask<bool> IsMemberAsync(
            string? userId,
            long tenantId,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The validator must not run for a trusted candidate.");
    }
}
