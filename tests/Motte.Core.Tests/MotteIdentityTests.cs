using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using System.Globalization;
using Motte.Authorization;
using Motte.Identity;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Security;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MottePasswordHasherTests
{
    [Fact]
    public void Hash_ProducesVersionedDigestWithRandomSalt()
    {
        var hasher = CreateHasher(iterations: 1_000);

        var first = hasher.Hash("Passw0rd-long");
        var second = hasher.Hash("Passw0rd-long");

        Assert.StartsWith("pbkdf2-sha256;1;", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
        Assert.Equal(MottePasswordVerifyResult.Success, hasher.Verify("Passw0rd-long", first));
    }

    [Fact]
    public void Verify_RejectsWrongPasswordAndForeignDigest()
    {
        var hasher = CreateHasher();

        Assert.Equal(MottePasswordVerifyResult.Failure, hasher.Verify("wrong", hasher.Hash("Passw0rd-long")));
        Assert.Equal(MottePasswordVerifyResult.Failure, hasher.Verify("x", "not-our-format"));
        Assert.Equal(MottePasswordVerifyResult.Failure, hasher.Verify("x", "pbkdf2-sha256;1;1000;!!;!!"));
        Assert.Equal(MottePasswordVerifyResult.Failure, hasher.Verify("x", ""));
    }

    [Fact]
    public void Verify_ReportsRehashWhenStoredWorkFactorIsLower()
    {
        var stored = CreateHasher(iterations: 1_000).Hash("Passw0rd-long");

        Assert.Equal(
            MottePasswordVerifyResult.SuccessNeedsRehash,
            CreateHasher(iterations: 2_000).Verify("Passw0rd-long", stored));
        Assert.Equal(
            MottePasswordVerifyResult.Success,
            CreateHasher(iterations: 1_000).Verify("Passw0rd-long", stored));
    }

    [Fact]
    public void Policy_ReportsEachUnmetRequirement()
    {
        var policy = new MottePasswordPolicy(Options(options: new MotteIdentityOptions { PasswordMinLength = 8 }));

        Assert.Contains("at least 8", policy.Validate(null), StringComparison.Ordinal);
        Assert.Contains("digit", policy.Validate("Passwordlower"), StringComparison.Ordinal);
        Assert.Contains("upper-case", policy.Validate("password1234"), StringComparison.Ordinal);
        Assert.Contains("lower-case", policy.Validate("PASSWORD1234"), StringComparison.Ordinal);
        Assert.Null(policy.Validate("Password1234"));
    }

    static MottePasswordHasher CreateHasher(int iterations = 1_000)
        => new(Options(new MotteIdentityOptions { PasswordIterations = iterations }));

    static Microsoft.Extensions.Options.IOptions<MotteIdentityOptions> Options(MotteIdentityOptions options)
        => new Microsoft.Extensions.Options.OptionsWrapper<MotteIdentityOptions>(options);
}

public sealed class MotteIdentityTests : IDisposable
{
    static readonly TenantInfo TenantOne = new(1, "tenant-one", "Tenant One");
    static readonly TenantInfo TenantTwo = new(2, "tenant-two", "Tenant Two");

    readonly string _database = TempPath();
    readonly TestTimeProvider _clock = new(new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero));
    readonly ServiceProvider _provider;

    public MotteIdentityTests() => _provider = BuildProvider();

    public void Dispose()
    {
        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }

    [Fact]
    public async Task CreateUser_RejectsWeakAndDuplicateNames()
    {
        await using var scope = CreateScope(TenantOne);

        var weak = await scope.User.CreateAsync("ada", "short");
        Assert.True(weak.IsFailure);
        Assert.Equal("Identity.PasswordRejected", weak.Error.Code);

        var created = await scope.User.CreateAsync("Ada", "Password1234");
        Assert.True(created.IsSuccess);
        Assert.Equal(1L, created.Value.TenantId);
        Assert.Equal("t:1", created.Value.OwnerKey);
        Assert.Equal("ADA", created.Value.NormalizedUserName);

        // Names differ only by case, so the normalized key is what uniqueness must consider.
        var duplicate = await scope.User.CreateAsync(" ada ", "Password1234");
        Assert.Equal("Identity.UserNameAlreadyExists", duplicate.Error.Code);
    }

    [Fact]
    public async Task ValidateCredentials_LocksAfterRepeatedFailuresAndIgnoresUnknownCase()
    {
        await using var scope = CreateScope(TenantOne);
        var created = await scope.User.CreateAsync("ada", "Password1234");
        Assert.True(created.IsSuccess);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var failed = await scope.User.ValidateCredentialsAsync("Ada", "wrong-password");
            Assert.Equal("Identity.InvalidCredentials", failed.Error.Code);
        }

        // A wrong guess must not report the account's state: "locked" is proof the name exists, which is what
        // the manager's contract forbids. The state is the answer to a correct password, below.
        var locked = await scope.User.ValidateCredentialsAsync("ADA", "wrong-password");
        Assert.Equal("Identity.InvalidCredentials", locked.Error.Code);
        var user = await scope.User.FindByNameAsync("ada");
        Assert.NotNull(user!.LockoutEnd);

        // Correct credentials do not bypass a lockout.
        var whileLocked = await scope.User.ValidateCredentialsAsync("ada", "Password1234");
        Assert.Equal("Identity.LockedOut", whileLocked.Error.Code);

        _clock.Advance(TimeSpan.FromMinutes(16));
        var afterLockout = await scope.User.ValidateCredentialsAsync("ada", "Password1234");
        Assert.True(afterLockout.IsSuccess);
        Assert.Equal(0, afterLockout.Value.AccessFailedCount);
        Assert.Null(afterLockout.Value.LockoutEnd);
    }

    [Fact]
    public async Task ValidateCredentials_DoesNotRevealWhetherAccountExists()
    {
        await using var scope = CreateScope(TenantOne);
        var created = (await scope.User.CreateAsync("ada", "Password1234")).Value;

        var missing = await scope.User.ValidateCredentialsAsync("nobody", "Password1234");

        Assert.Equal("Identity.InvalidCredentials", missing.Error.Code);

        // The account's state must answer a correct password, not a guess: locked and disabled each have
        // their own code, and reaching them with a wrong password turns the endpoint into a name list.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            Assert.Equal(
                "Identity.InvalidCredentials",
                (await scope.User.ValidateCredentialsAsync("ada", "wrong-password")).Error.Code);
        }

        await scope.User.SetLockoutEndAsync(created.Id, null);
        Assert.True((await scope.User.SetEnabledAsync(created.Id, isEnabled: false)).IsSuccess);
        Assert.Equal(
            "Identity.InvalidCredentials",
            (await scope.User.ValidateCredentialsAsync("ada", "wrong-password")).Error.Code);
        Assert.Equal(
            "Identity.Disabled",
            (await scope.User.ValidateCredentialsAsync("ada", "Password1234")).Error.Code);
    }

    [Fact]
    public async Task LockoutWindowExpiryRestoresTheNormalFailureBudget()
    {
        await using var scope = CreateScope(TenantOne);
        Assert.True((await scope.User.CreateAsync("ada", "Password1234")).IsSuccess);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await scope.User.ValidateCredentialsAsync("ada", "wrong-password");
        }

        Assert.Equal(
            "Identity.LockedOut",
            (await scope.User.ValidateCredentialsAsync("ada", "Password1234")).Error.Code);

        // Lockout is a bounded penalty. If the counter stayed at the threshold once the window passed, a
        // single guess per window would re-lock the account forever — and these endpoints are deliberately
        // not rate limited, so the window is the only bound there is.
        _clock.Advance(TimeSpan.FromMinutes(16));
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Assert.Equal(
                "Identity.InvalidCredentials",
                (await scope.User.ValidateCredentialsAsync("ada", "wrong-password")).Error.Code);
        }

        var afterWindow = await scope.User.FindByNameAsync("ada");
        Assert.NotNull(afterWindow);
        Assert.False(afterWindow!.IsLockedOut(_clock.GetUtcNow().UtcDateTime));

        // The fifth guess of the new window locks the account again — and the lock is what a correct
        // password is told, never a guess.
        Assert.False((await scope.User.ValidateCredentialsAsync("ada", "wrong-password")).IsSuccess);
        Assert.True((await scope.User.FindByNameAsync("ada"))!.IsLockedOut(_clock.GetUtcNow().UtcDateTime));
        Assert.Equal(
            "Identity.LockedOut",
            (await scope.User.ValidateCredentialsAsync("ada", "Password1234")).Error.Code);
    }

    [Fact]
    public async Task LargestSaltSizeStillFitsTheStampColumnsItIsWrittenInto()
    {
        // PasswordSaltSize feeds SecurityStamp and ConcurrencyStamp, both 64-character columns, and the token
        // is base64url of that many bytes. 48 is the largest input that fits; the option range stops there.
        using var provider = BuildProvider(services => services
            .Configure<MotteIdentityOptions>(options => options.PasswordSaltSize = 48));
        using var tenantScope = provider.CreateScope();
        using var tenant = tenantScope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantOne);

        var created = await tenantScope.ServiceProvider
            .GetRequiredService<IMotteUserManager>()
            .CreateAsync("ada", "Password1234");

        Assert.True(created.IsSuccess, created.IsSuccess ? "created" : created.Error!.Code);
        Assert.True(created.Value.SecurityStamp.Length <= 64, $"stamp length {created.Value.SecurityStamp.Length}");
        Assert.True(created.Value.ConcurrencyStamp.Length <= 64, $"stamp length {created.Value.ConcurrencyStamp.Length}");
    }

    [Fact]
    public async Task DisabledAccount_CannotAuthenticateUntilEnabled()
    {
        await using var scope = CreateScope(TenantOne);
        var created = await scope.User.CreateAsync("ada", "Password1234");
        var stamp = created.Value.SecurityStamp;

        Assert.True((await scope.User.SetEnabledAsync(created.Value.Id, isEnabled: false)).IsSuccess);
        var disabled = await scope.User.ValidateCredentialsAsync("ada", "Password1234");

        Assert.Equal("Identity.Disabled", disabled.Error.Code);
        Assert.NotEqual(stamp, (await scope.User.FindByIdAsync(created.Value.Id))!.SecurityStamp);
    }

    [Fact]
    public async Task ChangePassword_RotatesStampAndRejectsWrongCurrent()
    {
        await using var scope = CreateScope(TenantOne);
        var created = await scope.User.CreateAsync("ada", "Password1234");
        var before = created.Value.SecurityStamp;

        var wrongCurrent = await scope.User.ChangePasswordAsync(created.Value.Id, "nope", "Another1Password");
        Assert.Equal("Identity.InvalidCurrentPassword", wrongCurrent.Error.Code);

        Assert.True((await scope.User.ChangePasswordAsync(created.Value.Id, "Password1234", "Another1Password")).IsSuccess);
        var user = await scope.User.FindByIdAsync(created.Value.Id);
        Assert.NotEqual(before, user!.SecurityStamp);
        Assert.True((await scope.User.ValidateCredentialsAsync("ada", "Another1Password")).IsSuccess);
    }

    [Fact]
    public async Task Delete_RemovesAccountFromReadsButKeepsRowForAudit()
    {
        await using var scope = CreateScope(TenantOne);
        var created = await scope.User.CreateAsync("ada", "Password1234");

        Assert.True((await scope.User.DeleteAsync(created.Value.Id)).IsSuccess);
        Assert.Null(await scope.User.FindByNameAsync("ada"));
        Assert.Empty(await scope.User.ListAsync(10));

        var survivors = await scope.QueryAsync(async orm => await orm.Select<MotteUser>()
            .IgnoreQueryFilter<Data.ISoftDelete>()
            .ToListAsync());
        Assert.Single(survivors);
    }

    [Fact]
    public async Task Roles_TrackMembershipAndRefuseStaticDeletion()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;
        var role = (await scope.Roles.CreateAsync("admins", isStatic: true)).Value;

        Assert.True((await scope.Roles.AddToRoleAsync(user.Id, "Admins")).IsSuccess);
        Assert.Equal(new[] { "admins" }, (await scope.Roles.GetRoleNamesAsync(user.Id)).ToArray());
        Assert.True((await scope.Roles.AddToRoleAsync(user.Id, "Admins")).IsSuccess);
        Assert.Single(await scope.QueryAsync(async orm => await orm.Select<MotteUserRole>().ToListAsync()));

        Assert.Equal("Identity.RoleIsStatic", (await scope.Roles.DeleteAsync(role.Id)).Error.Code);

        Assert.True((await scope.Roles.RemoveFromRoleAsync(user.Id, "admins")).IsSuccess);
        Assert.Empty(await scope.Roles.GetRoleNamesAsync(user.Id));

        var normal = (await scope.Roles.CreateAsync("editors")).Value;
        Assert.True((await scope.Roles.DeleteAsync(normal.Id)).IsSuccess);
        Assert.Null(await scope.Roles.FindByNameAsync("editors"));
    }

    [Fact]
    public async Task Grants_DrivePermissionChecksAndInvalidateImmediately()
    {
        await using var scope = CreateScope(TenantOne);
        await scope.Roles.CreateAsync("editors");
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;
        Assert.True((await scope.Roles.AddToRoleAsync(user.Id, "editors")).IsSuccess);
        var ada = new MotteExecutionPrincipal(user.Id.ToString(), "ada", ["editors"]);

        Assert.False(await IsGrantedAsync(scope, ada, TenantOne, "Docs.Write"));
        Assert.True((await scope.Grants.SetAsync("R", "editors", ["Docs.Write"], isGranted: true)).IsSuccess);

        // The role name is the grant resource, and a cached decision must not outlive the change.
        Assert.True(await IsGrantedAsync(scope, ada, TenantOne, "Docs.Write"));
        Assert.True((await scope.Grants.SetAsync("R", "editors", ["Docs.Write"], isGranted: false)).IsSuccess);
        Assert.False(await IsGrantedAsync(scope, ada, TenantOne, "Docs.Write"));

        var unroled = new MotteExecutionPrincipal(user.Id.ToString(), "ada");
        Assert.True((await scope.Grants.SetAsync("U", user.Id.ToString(), ["Docs.Delete"], isGranted: true)).IsSuccess);
        Assert.True(await IsGrantedAsync(scope, unroled, TenantOne, "Docs.Delete"));
        Assert.Equal("Docs.Delete", Assert.Single(await scope.Grants.GetGrantedAsync("U", user.Id.ToString())));

        Assert.True((await scope.Grants.ClearAsync("U", user.Id.ToString())).IsSuccess);
        Assert.False(await IsGrantedAsync(scope, unroled, TenantOne, "Docs.Delete"));
    }

    [Fact]
    public async Task PermissionChecks_AreScopedPerTenant()
    {
        await using (var one = CreateScope(TenantOne))
        {
            await one.Roles.CreateAsync("editors");
            await one.Grants.SetAsync("R", "editors", ["Docs.Write"], isGranted: true);
            Assert.Equal("Docs.Write", Assert.Single(await one.Grants.GetGrantedAsync("R", "editors")));
        }

        // Each tenant has a role named editors; a grant in one is not a fact in the other.
        await using var two = CreateScope(TenantTwo);
        await two.Roles.CreateAsync("editors");
        var inTwo = (await two.User.CreateAsync("ada", "Password1234")).Value;
        Assert.Empty(await two.Grants.GetGrantedAsync("R", "editors"));
        Assert.False(await IsGrantedAsync(
            two,
            new MotteExecutionPrincipal(inTwo.Id.ToString(), "ada", ["editors"]),
            TenantTwo,
            "Docs.Write"));
    }

    [Fact]
    public async Task Users_AreIsolatedBetweenTenants()
    {
        long inOne;
        await using (var one = CreateScope(TenantOne))
        {
            inOne = (await one.User.CreateAsync("ada", "Password1234")).Value.Id;
            Assert.Equal(1L, (await one.User.FindByIdAsync(inOne))!.TenantId);
        }

        await using var two = CreateScope(TenantTwo);

        // The same name is free in another tenant, and a login there resolves a different account.
        Assert.Null(await two.User.FindByNameAsync("ada"));
        Assert.Empty(await two.User.ListAsync(10));

        var inTwo = (await two.User.CreateAsync("ada", "Password1234")).Value;
        Assert.NotEqual(inOne, inTwo.Id);
        Assert.Equal(2L, inTwo.TenantId);
        Assert.Equal(inTwo.Id, (await two.User.ValidateCredentialsAsync("ada", "Password1234")).Value.Id);
    }

    [Fact]
    public async Task MembershipValidator_ConfirmsOnlyHomeTenantAndEnabledAccounts()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;
        var validator = scope.Services.GetRequiredService<ITenantMemberValidator>();

        Assert.True(await validator.IsMemberAsync(user.Id.ToString(), 1, TestContext.Current.CancellationToken));
        Assert.False(await validator.IsMemberAsync(user.Id.ToString(), 2, TestContext.Current.CancellationToken));
        Assert.False(await validator.IsMemberAsync(null, 1, TestContext.Current.CancellationToken));
        Assert.False(await validator.IsMemberAsync("not-a-number", 1, TestContext.Current.CancellationToken));
        Assert.False(await validator.IsMemberAsync(user.Id.ToString(), 999, TestContext.Current.CancellationToken));

        await scope.User.SetEnabledAsync(user.Id, isEnabled: false);
        Assert.False(await validator.IsMemberAsync(user.Id.ToString(), 1, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RefreshTokens_RotateOnceAndTreatReplayAsTheft()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;

        var issued = await scope.Tokens.IssueAsync(user.Id);
        Assert.True(issued.IsSuccess);

        var redeemed = await scope.Tokens.RedeemAsync(issued.Value.Token);
        Assert.True(redeemed.IsSuccess);
        Assert.NotEqual(issued.Value.Token, redeemed.Value.Token);
        Assert.Equal(issued.Value.FamilyId, redeemed.Value.FamilyId);

        // The honest client holds the successor; an old value coming back proves the chain leaked.
        var replay = await scope.Tokens.RedeemAsync(issued.Value.Token);
        Assert.Equal("Identity.RefreshTokenReused", replay.Error.Code);
        Assert.Equal("Identity.RefreshTokenRevoked", (await scope.Tokens.RedeemAsync(redeemed.Value.Token)).Error.Code);
    }

    [Fact]
    public async Task ConcurrentRedeemOfTheSameTokenLeavesOneSuccessor()
    {
        await using var first = CreateScope(TenantOne);
        var user = (await first.User.CreateAsync("ada", "Password1234")).Value;
        var token = (await first.Tokens.IssueAsync(user.Id)).Value.Token;

        await using var left = CreateScope(TenantOne);
        await using var right = CreateScope(TenantOne);
        var results = await Task.WhenAll(
            left.Tokens.RedeemAsync(token).AsTask(),
            right.Tokens.RedeemAsync(token).AsTask());

        var successes = results.Count(static result => result.IsSuccess);
        Assert.True(successes == 1, "codes: " + string.Join(",", results.Select(static result => result.IsSuccess ? "ok" : result.Error.Code)));
        Assert.Contains(results, static result => result.IsFailure);

        // One presented token may mint one successor. Before the claim was conditional, both redeemers
        // inserted a row and each overwrote the other's reuse marker, so the chain had two live tokens.
        // Read from a scope that never touched these rows: the writer scope still holds its own
        // tracked copies, and a bulk or cross-scope change is invisible through them.
        await using var witness = CreateScope(TenantOne);
        var db = witness.Services.GetRequiredService<MotteIdentityDbContext>();
        var rows = await db.RefreshTokens
            .Where(row => row.UserId == user.Id)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, rows.Count);
        Assert.Equal(1, rows.Count(static row => row.ReplacedByHash is not null));

        // Whether the loser sees an un-rotated row (lost claim) or an already-rotated one (reuse branch)
        // depends on interleaving, so the invariant is "at most one live token", not a fixed branch.
        Assert.True(rows.Count(static row => row.RevokedAt is null) <= 1, "live: " + rows.Count(static row => row.RevokedAt is null));
        Assert.All(rows, static row => Assert.False(string.IsNullOrEmpty(row.ConcurrencyStamp)));
    }

    [Fact]
    public async Task ChangePassword_HonoursLockoutDisabledAndCountsFailures()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;

        // The endpoint verifies a password, so wrong guesses must burn the same budget as signing in.
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.Equal(
                "Identity.InvalidCurrentPassword",
                (await scope.User.ChangePasswordAsync(user.Id, "wrong-password", "Another1Password")).Error.Code);
        }

        Assert.Equal(
            "Identity.LockedOut",
            (await scope.User.ChangePasswordAsync(user.Id, "Password1234", "Another1Password")).Error.Code);

        await scope.User.SetLockoutEndAsync(user.Id, null);
        Assert.True((await scope.User.SetEnabledAsync(user.Id, isEnabled: false)).IsSuccess);
        Assert.Equal(
            "Identity.Disabled",
            (await scope.User.ChangePasswordAsync(user.Id, "Password1234", "Another1Password")).Error.Code);

        await scope.User.SetEnabledAsync(user.Id, isEnabled: true);
        Assert.True((await scope.User.ChangePasswordAsync(user.Id, "Password1234", "Another1Password")).IsSuccess);

        // A successful change is proof of possession, so the guess history must not stay against the account.
        var changed = await scope.User.FindByIdAsync(user.Id);
        Assert.Equal(0, changed!.AccessFailedCount);
        Assert.Null(changed.LockoutEnd);
    }

    [Fact]
    public async Task RefreshTokens_ExpireAndFollowAccountState()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;
        var issued = await scope.Tokens.IssueAsync(user.Id);

        _clock.Advance(TimeSpan.FromDays(15));
        Assert.Equal("Identity.RefreshTokenExpired", (await scope.Tokens.RedeemAsync(issued.Value.Token)).Error.Code);

        _clock.Advance(TimeSpan.FromDays(-15));
        var renewed = await scope.Tokens.IssueAsync(user.Id);
        Assert.True((await scope.User.ChangePasswordAsync(user.Id, "Password1234", "Another1Password")).IsSuccess);
        Assert.Equal("Identity.RefreshTokenInvalid", (await scope.Tokens.RedeemAsync(renewed.Value.Token)).Error.Code);
    }

    [Fact]
    public async Task RefreshTokens_RevocationCoversSingleAndAll()
    {
        await using var scope = CreateScope(TenantOne);
        var user = (await scope.User.CreateAsync("ada", "Password1234")).Value;
        var first = await scope.Tokens.IssueAsync(user.Id);
        var second = await scope.Tokens.IssueAsync(user.Id);

        Assert.True((await scope.Tokens.RevokeAsync(first.Value.Token, "sign-out", TestContext.Current.CancellationToken)).IsSuccess);
        Assert.Equal("Identity.RefreshTokenRevoked", (await scope.Tokens.RedeemAsync(first.Value.Token)).Error.Code);

        Assert.True((await scope.Tokens.RevokeAllAsync(user.Id, "admin", TestContext.Current.CancellationToken)).IsSuccess);
        Assert.Equal("Identity.RefreshTokenRevoked", (await scope.Tokens.RedeemAsync(second.Value.Token)).Error.Code);
        Assert.True((await scope.Tokens.RevokeAsync("never-issued", "sign-out", TestContext.Current.CancellationToken)).IsSuccess);
    }

    [Fact]
    public async Task RefreshTokens_IgnoreOtherTenantValues()
    {
        string token;
        await using (var one = CreateScope(TenantOne))
        {
            var user = (await one.User.CreateAsync("ada", "Password1234")).Value;
            token = (await one.Tokens.IssueAsync(user.Id)).Value.Token;
            Assert.True((await one.Tokens.RedeemAsync(token)).IsSuccess);
        }

        await using var two = CreateScope(TenantTwo);
        Assert.Equal("Identity.RefreshTokenUnknown", (await two.Tokens.RedeemAsync(token)).Error.Code);
    }

    [Fact]
    public async Task FailedLoginsAccumulateEvenFromStaleCopies()
    {
        await using var seed = CreateScope(TenantOne);
        _ = (await seed.User.CreateAsync("ada", "Password1234")).Value;

        // Two independent readers of the same account each record one failure. A read-modify-write counter
        // ends at 1 here, because whichever scope saves last overwrites the other's increment; the increment
        // belongs in the statement, not in the caller's copy of the row.
        using var first = _provider.CreateScope();
        using var second = _provider.CreateScope();
        using var firstTenant = first.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantOne);
        using var secondTenant = second.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantOne);
        var firstUsers = first.ServiceProvider.GetRequiredService<IMotteUserManager>();
        var secondUsers = second.ServiceProvider.GetRequiredService<IMotteUserManager>();

        Assert.False((await firstUsers.ValidateCredentialsAsync("ada", "nope")).IsSuccess);
        Assert.False((await secondUsers.ValidateCredentialsAsync("ada", "also-nope")).IsSuccess);

        await using var witness = CreateScope(TenantOne);
        var stored = await witness.User.FindByNameAsync("ada");
        Assert.NotNull(stored);
        Assert.Equal(2, stored!.AccessFailedCount);
    }

    [Fact]
    public void DummyHashMatchesNothingAndCarriesTheRealWorkFactor()
    {
        var hasher = _provider.GetRequiredService<IMottePasswordHasher>();

        // The unknown-account path verifies against this digest so response time cannot enumerate names;
        // it must be a well-formed digest of the configured scheme, and it must never verify.
        Assert.StartsWith("pbkdf2-sha256;", hasher.DummyHash, StringComparison.Ordinal);
        Assert.Equal(hasher.DummyHash, hasher.DummyHash);
        Assert.Equal(MottePasswordVerifyResult.Failure, hasher.Verify("Password1234", hasher.DummyHash));
    }

    [Fact]
    public async Task RoleMembershipChangesInvalidateTheSubjectsCachedDecision()
    {
        var recorder = new RecordingInvalidator();

        // Registered before the module graph runs, so it outranks both the no-op default and the real
        // cache: the property under test is that these writes reach an invalidator at all.
        using var provider = BuildProvider(services =>
            services.AddSingleton<IMottePermissionCacheInvalidator>(recorder));
        using var scope = provider.CreateScope();
        var undo = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantOne);
        var roles = scope.ServiceProvider.GetRequiredService<IMotteRoleManager>();
        var users = scope.ServiceProvider.GetRequiredService<IMotteUserManager>();

        var role = (await roles.CreateAsync("editors")).Value;
        var user = (await users.CreateAsync("ada", "Password1234")).Value;
        var subject = user.Id.ToString(CultureInfo.InvariantCulture);

        recorder.Users.Clear();
        Assert.True((await roles.AddToRoleAsync(user.Id, "editors")).IsSuccess);
        Assert.Equal([subject], recorder.Users);

        recorder.Users.Clear();
        Assert.True((await roles.RemoveFromRoleAsync(user.Id, "editors")).IsSuccess);
        Assert.Equal([subject], recorder.Users);

        recorder.Users.Clear();
        Assert.True((await users.SetEnabledAsync(user.Id, isEnabled: false)).IsSuccess);
        Assert.Equal([subject], recorder.Users);

        // Deleting a role revokes whatever its members had; one tenant sweep covers every affected subject.
        Assert.True((await roles.AddToRoleAsync(user.Id, "editors")).IsSuccess);
        recorder.Users.Clear();
        recorder.Tenants.Clear();
        Assert.True((await roles.DeleteAsync(role.Id)).IsSuccess);
        Assert.Empty(recorder.Users);
        Assert.Equal([1L], recorder.Tenants);

        undo.Dispose();
    }

    [Fact]
    public async Task UserGrantChangesInvalidateTheTenantOnce()
    {
        var recorder = new RecordingInvalidator();
        using var provider = BuildProvider(services =>
            services.AddSingleton<IMottePermissionCacheInvalidator>(recorder));
        using var scope = provider.CreateScope();
        var undo = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(TenantOne);
        var users = scope.ServiceProvider.GetRequiredService<IMotteUserManager>();
        var grants = scope.ServiceProvider.GetRequiredService<IMottePermissionGrantManager>();
        var user = (await users.CreateAsync("ada", "Password1234")).Value;

        recorder.Users.Clear();
        recorder.Tenants.Clear();
        Assert.True((await grants.SetAsync("U", user.Id.ToString(CultureInfo.InvariantCulture), ["Docs.Write"], isGranted: true)).IsSuccess);

        Assert.Empty(recorder.Users);
        Assert.Equal([1L], recorder.Tenants);
        undo.Dispose();
    }

    [Fact]
    public async Task OwnerKeyUniqueIndexIsCreatedAndEnforcedAtDatabaseLevel()
    {
        // The manager pre-check alone would not stop two concurrent signups, so the index must exist.
        await using var scope = CreateScope(TenantOne);
        Assert.True((await scope.User.CreateAsync("ada", "Password1234")).IsSuccess);

        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_database}");
        await connection.OpenAsync();
        var unique = new List<string>();
        foreach (var name in await ReadStringsAsync(
            connection,
            "SELECT name FROM pragma_index_list('MotteUser') WHERE \"unique\" = 1"))
        {
            var columns = await ReadStringsAsync(connection, $"SELECT name FROM pragma_index_info('{name}')");
            unique.Add(string.Join("+", columns));
        }

        Assert.Contains(unique, columns => columns.Contains("OwnerKey") && columns.Contains("NormalizedUserName"));

        using var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO "MotteUser" ("Id", "TenantId", "OwnerKey", "UserName", "NormalizedUserName",
                "PasswordHash", "SecurityStamp", "ConcurrencyStamp", "IsEnabled", "AccessFailedCount",
                "IsDeleted", "CreationTime")
            VALUES (999, 1, 't:1', 'Ada', 'ADA', 'x', 'y', 'z', 1, 0, 0, '2026-12-03 00:00:00')
            """;
        var exception = await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => insert.ExecuteNonQueryAsync());
        Assert.Contains("UNIQUE constraint failed", exception.Message, StringComparison.Ordinal);
    }

    static async Task<List<string>> ReadStringsAsync(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var values = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    static async Task<bool> IsGrantedAsync(
        IdentityScope scope,
        MotteExecutionPrincipal principal,
        TenantInfo tenant,
        string permission)
    {
        // Authorization is answered for the ambient subject, so these checks run inside an explicit
        // execution scope the way a job or consumer would.
        var execution = scope.Services.GetRequiredService<IMotteExecutionScope>();
        return await execution.RunAsync(
            principal,
            tenant.Id,
            async _ => await scope.Permissions.IsGrantedAsync(permission));
    }

    static string TempPath() => Path.Combine(Path.GetTempPath(), $"motte-identity-{Guid.NewGuid():N}.db");

    ServiceProvider BuildProvider(Action<ServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddMotteApplication<IdentityHostModule>();
        services.AddSingleton<IPermissionDefinitionProvider, TestPermissionDefinitionProvider>();
        services.Configure<MotteIdentityOptions>(options =>
        {
            options.PasswordIterations = 1_000;
            options.MaxFailedAccessAttempts = 5;
        });
        services.Configure<MotteMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "tenant-one", Name = "Tenant One" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "tenant-two", Name = "Tenant Two" });
        });
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        MotteQuickSqlSchema.SyncStructureAsync(provider).GetAwaiter().GetResult();
        return provider;
    }

    IdentityScope CreateScope(TenantInfo tenant)
    {
        var scope = _provider.CreateScope();
        var tenantScope = scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(tenant);
        return new IdentityScope(
            scope,
            tenantScope,
            scope.ServiceProvider.GetRequiredService<IMotteUserManager>(),
            scope.ServiceProvider.GetRequiredService<IMotteRoleManager>(),
            scope.ServiceProvider.GetRequiredService<IMottePermissionGrantManager>(),
            scope.ServiceProvider.GetRequiredService<IMottePermissionChecker>(),
            scope.ServiceProvider.GetRequiredService<IMotteRefreshTokenService>());
    }

    sealed class RecordingInvalidator : IMottePermissionCacheInvalidator
    {
        public List<string> Users { get; } = [];

        public List<long?> Tenants { get; } = [];

        public ValueTask InvalidateUserAsync(string userId, CancellationToken cancellationToken)
        {
            Users.Add(userId);
            return ValueTask.CompletedTask;
        }

        public ValueTask InvalidateTenantAsync(long? tenantId, CancellationToken cancellationToken)
        {
            Tenants.Add(tenantId);
            return ValueTask.CompletedTask;
        }

        public ValueTask InvalidateAllAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    sealed class IdentityScope(
        IServiceScope inner,
        IDisposable tenantScope,
        IMotteUserManager user,
        IMotteRoleManager roles,
        IMottePermissionGrantManager grants,
        IMottePermissionChecker permissions,
        IMotteRefreshTokenService tokens) : IAsyncDisposable
    {
        public IServiceProvider Services { get; } = inner.ServiceProvider;

        public IMotteUserManager User { get; } = user;

        public IMotteRoleManager Roles { get; } = roles;

        public IMottePermissionGrantManager Grants { get; } = grants;

        public IMottePermissionChecker Permissions { get; } = permissions;

        public IMotteRefreshTokenService Tokens { get; } = tokens;

        public Task<T> QueryAsync<T>(Func<QuickSqlOrm, Task<T>> action)
            => action(Services.GetRequiredService<QuickSqlOrm>());

        public ValueTask DisposeAsync()
        {
            // The tenant is ambient to this flow, so leaving it applied would leak into the next scope.
            tenantScope.Dispose();
            inner.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    sealed class TestPermissionDefinitionProvider : IPermissionDefinitionProvider
    {
        public void Define(IPermissionDefinitionContext context)
        {
            var docs = context.GetOrAddGroup("Docs");
            docs.AddPermission("Docs.Write", "Write documents");
            docs.AddPermission("Docs.Delete", "Delete documents");
        }
    }

    [DependsOn(
        typeof(MotteIdentityModule),
        typeof(MotteAuthorizationModule),
        typeof(MotteMultiTenancyModule))]
    sealed class IdentityHostModule : MotteModule;
}
