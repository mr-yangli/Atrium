using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.QuickSql;
using Atrium.Security;
using Atrium.Settings;
using Atrium.Settings.QuickSql;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Covers the override chain, the scope ceiling, and the masking rule for sensitive settings against a live
/// database, because all three are data behaviour rather than property reads.
/// </summary>
public sealed class AtriumSettingsTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"atrium-settings-{Guid.NewGuid():N}.db");
    readonly TestTimeProvider _clock = new(new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero));
    readonly ServiceProvider _provider;
    readonly List<IDisposable> _scopes = [];

    public AtriumSettingsTests()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(_clock);
        services.AddLogging();
        // Registered before the module graph so the security module leaves it alone: these tests change who
        // the subject is between assertions, which a read-only stand-in cannot express.
        services.AddScoped<ICurrentUser, MutableCurrentUser>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Atrium:Settings:Trading.DailyLimit"] = "900",
                ["Atrium:Settings:Mail.Relay"] = "smtp.host.example",
            }).Build());
        services.AddAtriumApplication<SettingsHostModule>();
        services.Configure<AtriumMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
        });
        services.AddAtriumQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        AtriumQuickSqlSchema.SyncStructureAsync(_provider).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        foreach (var scope in _scopes)
        {
            scope.Dispose();
        }

        _provider.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (File.Exists(_database))
        {
            File.Delete(_database);
        }
    }


    [Fact]
    public void NamesDifferingOnlyByCaseAreRejected()
    {
        // MySQL and OceanBase fold case in their default collation, so admitting the pair would merge two
        // settings into one row and the loser would silently never apply.
        var context = new AtriumSettingDefinitionContext();
        context.Add(new AtriumSettingDefinition { Name = "Ui.Theme" });

        Assert.Throws<InvalidOperationException>(() => context.Add(new AtriumSettingDefinition { Name = "ui.theme" }));
    }
    [Fact]
    public async Task DeclaredDefaultIsUsedWhenNothingOverrides()
    {
        var settings = Scope();

        Assert.Equal("10", await settings.GetAsync("Trading.MaxRetries"));
        Assert.Equal(10, await settings.GetAsync("Trading.MaxRetries", fallback: 0));
        Assert.True(settings.IsDeclared("Trading.MaxRetries"));
        Assert.False(settings.IsDeclared("Trading.Nope"));
    }

    [Fact]
    public async Task ConfigurationOutranksDefaultButLosesToData()
    {
        // The deployment value wins over the declared default of 5 while no row exists.
        Assert.Equal("900", await Scope().GetAsync("Trading.DailyLimit"));

        await Scope().SetAsync("Trading.DailyLimit", "1500");
        Assert.Equal("1500", await Scope().GetAsync("Trading.DailyLimit"));
    }

    [Fact]
    public async Task TenantRowOutranksHostRowAndIsInvisibleToAnotherTenant()
    {
        await Scope().SetAsync("Trading.Locale", "en");
        await Scope(tenantId: 1).SetAsync("Trading.Locale", "de-AT");

        Assert.Equal("de-AT", await Scope(tenantId: 1).GetAsync("Trading.Locale"));
        // Another tenant, and the host, keep their own effective value.
        Assert.Equal("en", await Scope(tenantId: 2).GetAsync("Trading.Locale"));
        Assert.Equal("en", await Scope().GetAsync("Trading.Locale"));
    }

    [Fact]
    public async Task UserRowOutranksTenantRow()
    {
        await Scope(tenantId: 1).SetAsync("Ui.Theme", "light");
        Assert.Equal("light", await Scope(tenantId: 1, userId: "ada").GetAsync("Ui.Theme"));

        await Scope(tenantId: 1, userId: "ada").SetForUserAsync("ada", "Ui.Theme", "high-contrast");
        Assert.Equal("high-contrast", await Scope(tenantId: 1, userId: "ada").GetAsync("Ui.Theme"));
        Assert.Equal("light", await Scope(tenantId: 1, userId: "grace").GetAsync("Ui.Theme"));
    }

    [Fact]
    public async Task ScopeCeilingRejectsANarrowerWriter()
    {
        // Trading.FeeModel is host only, so a tenant context cannot change it.
        await Assert.ThrowsAsync<AtriumSettingScopeException>(() =>
            Scope(tenantId: 1).SetAsync("Trading.FeeModel", "flat").AsTask());

        // Ui.Theme is a subject preference, and a tenant may still give it a tenant-wide starting value.
        await Scope(tenantId: 1).SetAsync("Ui.Theme", "light");
        Assert.Equal("light", await Scope(tenantId: 1, userId: "someone").GetAsync("Ui.Theme"));
    }

    [Fact]
    public async Task HostAndTenantLevelsStaySeparateRows()
    {
        await Scope().SetAsync("Trading.Locale", "en");
        await Scope(tenantId: 1).SetAsync("Trading.Locale", "fr-FR");

        Assert.Equal("fr-FR", await Scope(tenantId: 1).GetAsync("Trading.Locale"));
        Assert.Equal("en", await Scope().GetAsync("Trading.Locale"));
    }

    [Fact]
    public async Task ValuesAreValidatedByTheirDeclaration()
    {
        var settings = Scope();

        await Assert.ThrowsAsync<AtriumSettingNotFoundException>(() => settings.GetAsync("Trading.Nope").AsTask());

        var wrongType = await Assert.ThrowsAsync<AtriumSettingValidationException>(() =>
            settings.SetAsync("Trading.MaxRetries", "not-a-number").AsTask());
        Assert.Contains("Int32", wrongType.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<AtriumSettingValidationException>(() =>
            settings.SetAsync("Trading.FeeModel", "unknown-model").AsTask());

        var tooLong = await Assert.ThrowsAsync<AtriumSettingValidationException>(() =>
            settings.SetAsync("Ui.Theme", new string('x', 64)).AsTask());
        Assert.Contains("character limit", tooLong.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TypedValuesRoundTripThroughTheirDeclaration()
    {
        var settings = Scope();
        await settings.SetAsync("Operations.Window", "00:00:30");
        await settings.SetAsync("Trading.FeeModel", "tiered");

        Assert.Equal(TimeSpan.FromSeconds(30), await settings.GetAsync<TimeSpan>("Operations.Window"));
        Assert.Equal("tiered", await settings.GetAsync("Trading.FeeModel"));
        Assert.Equal(FeeModel.Tiered, await settings.GetAsync<FeeModel>("Trading.FeeModel"));
        // No row and no declared default, so the caller's fallback is what arrives.
        Assert.Equal(TimeSpan.FromSeconds(45), await settings.GetAsync("Operations.Lag", fallback: TimeSpan.FromSeconds(45)));
    }

    [Fact]
    public async Task SensitiveValuesAreReadableButNeverListed()
    {
        var settings = Scope();
        await settings.SetAsync("Mail.Password", "s3cret");

        Assert.Equal("s3cret", await settings.GetAsync("Mail.Password"));

        var listed = await settings.GetAllAsync();
        Assert.DoesNotContain(listed, static value => value.Name == "Mail.Password");
        Assert.Contains(listed, static value => value.Name == "Mail.Relay");
        Assert.Contains(listed, static value => value.Value == "smtp.host.example");

        var withSecrets = await settings.GetAllAsync(includeSensitive: true);
        Assert.Contains(withSecrets, static value => value.Value == "s3cret");
    }

    [Fact]
    public async Task WritesAreVisibleToTheNextReadAndDeletesRestoreTheLevelAbove()
    {
        var tenant = Scope(tenantId: 1);
        await tenant.SetAsync("Trading.Locale", "es-ES");
        Assert.Equal("es-ES", await Scope(tenantId: 1).GetAsync("Trading.Locale"));

        await tenant.DeleteAsync("Trading.Locale");
        Assert.Equal("en", await Scope(tenantId: 1).GetAsync("Trading.Locale"));
    }

    [Fact]
    public async Task UserPreferencesWorkWithoutAnyTenant()
    {
        // A single-tenant deployment has no tenant to key a subject row by, and refusing that read would
        // make user settings unusable outside a multi-tenant host.
        await Scope(userId: "ada").SetForUserAsync("ada", "Ui.Theme", "light");

        Assert.Equal("light", await Scope(userId: "ada").GetAsync("Ui.Theme"));
        Assert.Equal("dark", await Scope(userId: "grace").GetAsync("Ui.Theme"));
        Assert.Equal("dark", await Scope().GetAsync("Ui.Theme"));
    }

    [Fact]
    public async Task AnAuthenticatedSubjectCanStillSetTheTenantDefaultOfAPreference()
    {
        // The scope ceiling says who may change a setting; it must not decide that a logged-in
        // caller can only ever write their own row, or nobody could give a preference a starting value.
        await Scope(tenantId: 1, userId: "admin").SetAsync("Ui.Theme", "dark");
        Assert.Equal("dark", await Scope(tenantId: 1, userId: "someone-else").GetAsync("Ui.Theme"));
    }

    [Fact]
    public async Task StoreTimestampsUseTheRegisteredClock()
    {
        var created = _clock.GetUtcNow().UtcDateTime;
        await Scope().SetAsync("Trading.Locale", "en");

        using (var scope = _provider.CreateScope())
        {
            var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
            var row = await orm.Select<AtriumSettingRecord>()
                .Where(record => record.Name == "Trading.Locale" && record.OwnerKey == "host")
                .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(row);
            Assert.Equal(created, row.CreatedAt);
            Assert.Null(row.ModifiedAt);
        }

        _clock.Advance(TimeSpan.FromMinutes(5));
        await Scope().SetAsync("Trading.Locale", "fr");

        using (var scope = _provider.CreateScope())
        {
            var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
            var row = await orm.Select<AtriumSettingRecord>()
                .Where(record => record.Name == "Trading.Locale" && record.OwnerKey == "host")
                .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(row);
            Assert.Equal(created, row.CreatedAt);
            Assert.Equal(created.AddMinutes(5), row.ModifiedAt);
        }
    }

    [Fact]
    public void StoreAndDefinitionsArriveWithoutManualRegistration()
    {
        using var scope = _provider.CreateScope();

        // No module calls AddScoped for these; the convention scan did.
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAtriumSettingStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAtriumSettingManager>());
        Assert.NotEmpty(scope.ServiceProvider.GetRequiredService<IAtriumSettingDefinitionManager>().GetAll());
    }

    [Fact]
    public async Task UserOverridesWrittenForAnotherSubjectStayScopedToThem()
    {
        var admin = Scope(tenantId: 1, userId: "admin");
        await admin.SetForUserAsync("ada", "Ui.Theme", "high-contrast");

        Assert.Equal("high-contrast", await Scope(tenantId: 1, userId: "ada").GetAsync("Ui.Theme"));
        Assert.Equal("dark", await Scope(tenantId: 1, userId: "admin").GetAsync("Ui.Theme"));

        // A host-scope setting cannot be pushed onto a subject, whatever the caller's identity.
        await Assert.ThrowsAsync<AtriumSettingScopeException>(() =>
            admin.SetForUserAsync("ada", "Trading.FeeModel", "flat").AsTask());
    }

    IAtriumSettingManager Scope(long? tenantId = null, string? userId = null)
    {
        var scope = _provider.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var current = (MutableCurrentUser)scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        current.Id = userId;
        current.UserName = userId;

        _scopes.Add(new Composite([scope, tenant.Change(tenantId)]));
        return scope.ServiceProvider.GetRequiredService<IAtriumSettingManager>();
    }

    [DependsOn(typeof(AtriumSettingsModule), typeof(AtriumSettingsQuickSqlModule))]
    sealed class SettingsHostModule : AtriumModule;

    sealed class Composite(IEnumerable<IDisposable> parts) : IDisposable
    {
        public void Dispose()
        {
            foreach (var part in parts)
            {
                part.Dispose();
            }
        }
    }

    sealed class MutableCurrentUser : ICurrentUser
    {
        public string? Id { get; set; }

        public string? UserName { get; set; }

        public bool IsAuthenticated => Id is not null;

        public IEnumerable<Claim> Claims => [];

        public bool IsInRole(string role) => false;

        public string? FindClaim(string claimType) => null;

        public bool HasClaim(string claimType, string? value = null) => false;
    }
}

/// <summary>Declared settings for the tests, contributed without any registration line.</summary>
public sealed class TestSettingProvider : IAtriumSettingDefinitionProvider
{
    public void Configure(AtriumSettingDefinitionContext context)
    {
        context.Add(new AtriumSettingDefinition { Name = "Trading.MaxRetries", ValueType = typeof(int), DefaultValue = "10" });
        context.Add(new AtriumSettingDefinition { Name = "Trading.DailyLimit", ValueType = typeof(int), DefaultValue = "5" });
        context.Add(new AtriumSettingDefinition { Name = "Trading.Locale", DefaultValue = "en", Scope = AtriumSettingScope.Tenant });
        context.Add(new AtriumSettingDefinition { Name = "Trading.FeeModel", DefaultValue = "flat", AllowedValues = ["flat", "tiered"] });
        context.Add(new AtriumSettingDefinition
        {
            Name = "Ui.Theme",
            DefaultValue = "dark",
            Scope = AtriumSettingScope.User,
            MaxLength = 32,
        });
        context.Add(new AtriumSettingDefinition
        {
            Name = "Operations.Window",
            ValueType = typeof(TimeSpan),
            DefaultValue = "00:05:00",
            Scope = AtriumSettingScope.Tenant,
        });
        context.Add(new AtriumSettingDefinition { Name = "Operations.Lag", ValueType = typeof(TimeSpan), Scope = AtriumSettingScope.Tenant });
        context.Add(new AtriumSettingDefinition { Name = "Mail.Relay", DefaultValue = "localhost" });
        context.Add(new AtriumSettingDefinition { Name = "Mail.Password", IsSensitive = true, Scope = AtriumSettingScope.Tenant });
    }
}

enum FeeModel
{
    Flat,
    Tiered,
}
