using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Security;
using Motte.Settings;
using Motte.Settings.QuickSql;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Covers the override chain, the scope ceiling, and the masking rule for sensitive settings against a live
/// database, because all three are data behaviour rather than property reads.
/// </summary>
public sealed class MotteSettingsTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"motte-settings-{Guid.NewGuid():N}.db");
    readonly TestTimeProvider _clock = new(new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero));
    readonly ServiceProvider _provider;
    readonly List<IDisposable> _scopes = [];

    public MotteSettingsTests()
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
                ["Motte:Settings:Trading.DailyLimit"] = "900",
                ["Motte:Settings:Mail.Relay"] = "smtp.host.example",
            }).Build());
        services.AddMotteApplication<SettingsHostModule>();
        services.Configure<MotteMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
        });
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={_database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        MotteQuickSqlSchema.SyncStructureAsync(_provider).GetAwaiter().GetResult();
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
    public void CacheParameterStaysOptionalInTheConstructorSense()
    {
        // The class documents a missing cache provider as "every read hits the store", and MS.DI only
        // honors that for a parameter with a default value — a nullable-without-default one is still
        // mandatory and the whole manager fails to activate (measured against 11.0.0: "Unable to resolve
        // service for type ... while attempting to activate"). This guard is what keeps the two in step.
        var parameter = typeof(MotteSettingManager)
            .GetConstructors().Single()
            .GetParameters().Single(static candidate =>
                candidate.ParameterType == typeof(Motte.Caching.IMotteCache));

        Assert.True(parameter.HasDefaultValue, "IMotteCache needs = null or the option is not optional.");
        Assert.Null(parameter.DefaultValue);
    }

    [Fact]
    public void NamesDifferingOnlyByCaseAreRejected()
    {
        // MySQL and OceanBase fold case in their default collation, so admitting the pair would merge two
        // settings into one row and the loser would silently never apply.
        var context = new MotteSettingDefinitionContext();
        context.Add(new MotteSettingDefinition { Name = "Ui.Theme" });

        Assert.Throws<InvalidOperationException>(() => context.Add(new MotteSettingDefinition { Name = "ui.theme" }));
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
        await Assert.ThrowsAsync<MotteSettingScopeException>(() =>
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

        await Assert.ThrowsAsync<MotteSettingNotFoundException>(() => settings.GetAsync("Trading.Nope").AsTask());

        var wrongType = await Assert.ThrowsAsync<MotteSettingValidationException>(() =>
            settings.SetAsync("Trading.MaxRetries", "not-a-number").AsTask());
        Assert.Contains("Int32", wrongType.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<MotteSettingValidationException>(() =>
            settings.SetAsync("Trading.FeeModel", "unknown-model").AsTask());

        var tooLong = await Assert.ThrowsAsync<MotteSettingValidationException>(() =>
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
            var row = await orm.Select<MotteSettingRecord>()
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
            var row = await orm.Select<MotteSettingRecord>()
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
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IMotteSettingStore>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IMotteSettingManager>());
        Assert.NotEmpty(scope.ServiceProvider.GetRequiredService<IMotteSettingDefinitionManager>().GetAll());
    }

    [Fact]
    public async Task UserOverridesWrittenForAnotherSubjectStayScopedToThem()
    {
        var admin = Scope(tenantId: 1, userId: "admin");
        await admin.SetForUserAsync("ada", "Ui.Theme", "high-contrast");

        Assert.Equal("high-contrast", await Scope(tenantId: 1, userId: "ada").GetAsync("Ui.Theme"));
        Assert.Equal("dark", await Scope(tenantId: 1, userId: "admin").GetAsync("Ui.Theme"));

        // A host-scope setting cannot be pushed onto a subject, whatever the caller's identity.
        await Assert.ThrowsAsync<MotteSettingScopeException>(() =>
            admin.SetForUserAsync("ada", "Trading.FeeModel", "flat").AsTask());
    }

    IMotteSettingManager Scope(long? tenantId = null, string? userId = null)
    {
        var scope = _provider.CreateScope();
        var tenant = scope.ServiceProvider.GetRequiredService<ICurrentTenant>();
        var current = (MutableCurrentUser)scope.ServiceProvider.GetRequiredService<ICurrentUser>();
        current.Id = userId;
        current.UserName = userId;

        _scopes.Add(new Composite([scope, tenant.Change(tenantId)]));
        return scope.ServiceProvider.GetRequiredService<IMotteSettingManager>();
    }

    [DependsOn(typeof(MotteSettingsModule), typeof(MotteSettingsQuickSqlModule))]
    sealed class SettingsHostModule : MotteModule;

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
public sealed class TestSettingProvider : IMotteSettingDefinitionProvider
{
    public void Configure(MotteSettingDefinitionContext context)
    {
        context.Add(new MotteSettingDefinition { Name = "Trading.MaxRetries", ValueType = typeof(int), DefaultValue = "10" });
        context.Add(new MotteSettingDefinition { Name = "Trading.DailyLimit", ValueType = typeof(int), DefaultValue = "5" });
        context.Add(new MotteSettingDefinition { Name = "Trading.Locale", DefaultValue = "en", Scope = MotteSettingScope.Tenant });
        context.Add(new MotteSettingDefinition { Name = "Trading.FeeModel", DefaultValue = "flat", AllowedValues = ["flat", "tiered"] });
        context.Add(new MotteSettingDefinition
        {
            Name = "Ui.Theme",
            DefaultValue = "dark",
            Scope = MotteSettingScope.User,
            MaxLength = 32,
        });
        context.Add(new MotteSettingDefinition
        {
            Name = "Operations.Window",
            ValueType = typeof(TimeSpan),
            DefaultValue = "00:05:00",
            Scope = MotteSettingScope.Tenant,
        });
        context.Add(new MotteSettingDefinition { Name = "Operations.Lag", ValueType = typeof(TimeSpan), Scope = MotteSettingScope.Tenant });
        context.Add(new MotteSettingDefinition { Name = "Mail.Relay", DefaultValue = "localhost" });
        context.Add(new MotteSettingDefinition { Name = "Mail.Password", IsSensitive = true, Scope = MotteSettingScope.Tenant });
    }
}

enum FeeModel
{
    Flat,
    Tiered,
}
