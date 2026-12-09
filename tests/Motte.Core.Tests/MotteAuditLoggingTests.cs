using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using QuickSql.Schema;
using Motte.AuditLogging;
using Motte.Data;
using Motte.Identity;
using Motte.Modularity;
using Motte.MultiTenancy;
using Motte.QuickSql;
using Motte.Security;
using Motte.Uow;
using Xunit;
using static Microsoft.Extensions.Options.Options;

namespace Motte.Core.Tests;

/// <summary>
/// Verifies audit capture against a live database, including the two properties that matter to a security
/// review: credential-shaped values never reach the audit table, and an audit row cannot outlive the
/// change it describes.
/// </summary>
public sealed class MotteAuditLoggingTests : IDisposable
{
    readonly string _database = Path.Combine(Path.GetTempPath(), $"motte-audit-{Guid.NewGuid():N}.db");
    readonly List<(ServiceProvider Provider, string Database)> _variants = [];
    readonly Task<ServiceProvider> _providerTask;

    public MotteAuditLoggingTests() => _providerTask = BuildProviderAsync();

    public void Dispose()
    {
        // The provider is created asynchronously; blocking the constructor deadlocks the in-process
        // runner, so the fixture holds a task and each test awaits it.
        _providerTask.GetAwaiter().GetResult().Dispose();
        foreach (var (provider, _) in _variants)
        {
            provider.Dispose();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var database in _variants.Select(static variant => variant.Database).Append(_database))
        {
            if (File.Exists(database))
            {
                File.Delete(database);
            }
        }
    }

    [Fact]
    public async Task ChangeColumnsAreRecordedWithSensitiveValuesMasked()
    {
        using var scope = (await _providerTask).CreateScope();
        var services = scope.ServiceProvider;
        var audit = services.GetRequiredService<IMotteAuditLogWriter>();
        var users = services.GetRequiredService<IMotteUserManager>();
        var query = services.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        var created = await users.CreateAsync("ada", "Password1234");
        Assert.True(created.IsSuccess);

        // A failed sign-in first, so the change below has a counter to reset and a real original value.
        audit.SetAction("identity.validate");
        Assert.False((await users.ValidateCredentialsAsync("ada", "WrongPass1", token)).IsSuccess);

        audit.SetAction("identity.change-password");
        Assert.True((await users.ChangePasswordAsync(created.Value.Id, "Password1234", "Another1Password")).IsSuccess);

        var entries = await query.FindAsync(new MotteAuditLogQuery(Take: 20), token);
        var entry = Assert.Single(entries, record => record.Action == "identity.change-password");
        Assert.Equal(MotteAuditResult.Success, entry.Result);
        Assert.NotNull(entry.CorrelationId);

        var changes = await query.GetChangesAsync(entry.Id, token);
        Assert.All(changes, static change => Assert.Equal("updated", change.ChangeType));
        Assert.All(changes, static change => Assert.Equal(nameof(MotteUser), change.EntityType));

        var password = Assert.Single(changes, static change => change.PropertyName == nameof(MotteUser.PasswordHash));
        Assert.Equal("***", password.NewValue);
        Assert.Equal("***", password.OriginalValue);

        // Both stamps behave like credentials, so they must never be stored in readable form.
        Assert.All(
            changes.Where(static change => change.PropertyName is nameof(MotteUser.SecurityStamp)
                or nameof(MotteUser.ConcurrencyStamp)),
            change => Assert.Equal("***", change.NewValue));

        // A plain counter shows the original value rule without a credential in the way.
        var attempted = Assert.Single(entries, record => record.Action == "identity.validate");
        var counters = await query.GetChangesAsync(attempted.Id, token);
        var failure = Assert.Single(
            counters, static change => change.PropertyName == nameof(MotteUser.AccessFailedCount));
        Assert.Equal("0", failure.OriginalValue);
        Assert.Equal("1", failure.NewValue);

        // The earlier entry covers the insert, which is described by its key instead of a column dump.
        var insert = Assert.Single(entries, record => record.Action == "entity:MotteUser");
        var insertedChanges = await query.GetChangesAsync(insert.Id, token);
        var createdRow = Assert.Single(insertedChanges);
        Assert.Equal("inserted", createdRow.ChangeType);
        Assert.Contains("Id=", createdRow.EntityKey, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuditRowsDisappearWhenTheTransactionRollsBack()
    {
        var before = await CountEntriesAsync();

        using var scope = (await _providerTask).CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<IMotteUnitOfWorkManager>();
        var users = scope.ServiceProvider.GetRequiredService<IMotteUserManager>();

        await using (var unitOfWork = manager.Begin())
        {
            Assert.True((await users.CreateAsync("doomed", "Password1234")).IsSuccess);
            await unitOfWork.RollbackAsync();
        }

        Assert.Equal(before, await CountEntriesAsync());
        using var check = (await _providerTask).CreateScope();
        Assert.Null(await check.ServiceProvider.GetRequiredService<IMotteUserManager>()
            .FindByNameAsync("doomed", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeniedOperationIsRecordedWithoutACommit()
    {
        using var scope = (await _providerTask).CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();

        audit.SetAction("orders.refund");
        await audit.SubmitAsync(
            MotteAuditResult.Denied,
            "The subject is not a member of the tenant.",
            TestContext.Current.CancellationToken);

        var entry = Assert.Single(await query.FindAsync(
            new MotteAuditLogQuery(Action: "orders.refund"),
            TestContext.Current.CancellationToken));
        Assert.Equal(MotteAuditResult.Denied, entry.Result);
        Assert.Contains("not a member", entry.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ContributorFailureDoesNotLoseTheAuditRow()
    {
        using var scope = (await _providerTask).CreateScope();
        var services = scope.ServiceProvider;
        var query = services.GetRequiredService<IMotteAuditLogQueryService>();

        // One contributor that writes, one that throws. The trail matters more than either contribution, so a
        // broken enrichment must not cost the row — and the contributor that ran first keeps its effect.
        var audit = new MotteAuditLogWriter(
            services.GetRequiredService<global::QuickSql.QuickSqlOrm>(),
            services.GetRequiredService<Motte.Id.IMotteIdGenerator>(),
            services.GetRequiredService<IMotteAuditValueRedactor>(),
            services.GetRequiredService<Microsoft.Extensions.Options.IOptions<MotteAuditLoggingOptions>>(),
            services.GetService<IMotteUnitOfWorkManager>(),
            services.GetRequiredService<Motte.Security.ICurrentUser>(),
            services.GetRequiredService<Motte.MultiTenancy.ICurrentTenant>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<Motte.Security.IMotteCorrelationIdProvider>(),
            [new EnrichingContributor(), new ThrowingContributor()],
            services,
            null);

        // A non-HTTP operation: nobody named the action, so the contributors are the ones who can.
        audit.BeginRequest(new MotteAuditRequestInfo("POST", "/jobs/nightly-sync"));
        await audit.SubmitAsync(
            MotteAuditResult.Success,
            null,
            TestContext.Current.CancellationToken);

        var entry = Assert.Single(await query.FindAsync(
            new MotteAuditLogQuery(Action: EnrichingContributor.Label),
            TestContext.Current.CancellationToken));
        Assert.Contains("business-order", entry.ExtraProperties, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnApplicationLabelIsNotOverwrittenByAContributor()
    {
        using var scope = (await _providerTask).CreateScope();
        var services = scope.ServiceProvider;
        var query = services.GetRequiredService<IMotteAuditLogQueryService>();

        var audit = new MotteAuditLogWriter(
            services.GetRequiredService<global::QuickSql.QuickSqlOrm>(),
            services.GetRequiredService<Motte.Id.IMotteIdGenerator>(),
            services.GetRequiredService<IMotteAuditValueRedactor>(),
            services.GetRequiredService<Microsoft.Extensions.Options.IOptions<MotteAuditLoggingOptions>>(),
            services.GetService<IMotteUnitOfWorkManager>(),
            services.GetRequiredService<Motte.Security.ICurrentUser>(),
            services.GetRequiredService<Motte.MultiTenancy.ICurrentTenant>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<Motte.Security.IMotteCorrelationIdProvider>(),
            [new RenamingContributor()],
            services,
            null);

        audit.SetAction("orders.keep-me");
        await audit.SubmitAsync(MotteAuditResult.Success, null, TestContext.Current.CancellationToken);

        Assert.Single(await query.FindAsync(
            new MotteAuditLogQuery(Action: "orders.keep-me"),
            TestContext.Current.CancellationToken));
    }

    sealed class EnrichingContributor : IMotteAuditLogContributor
    {
        internal const string Label = "contributed.action";

        public void Contribute(MotteAuditLogContributionContext context)
        {
            context.Record.Action = Label;
            context.Record.ExtraProperties = """{"business-order":"SO-1042"}""";
        }
    }

    sealed class ThrowingContributor : IMotteAuditLogContributor
    {
        public void Contribute(MotteAuditLogContributionContext context)
            => throw new InvalidOperationException("the enrichment itself failed");
    }

    sealed class RenamingContributor : IMotteAuditLogContributor
    {
        public void Contribute(MotteAuditLogContributionContext context)
            => context.Record.Action = "contributor.overwrote.the.label";
    }

    [Fact]
    public async Task EntriesAreScopedToTheAmbientTenant()
    {
        var acme = new TenantInfo(1, "acme", "Acme");
        var globex = new TenantInfo(2, "globex", "Globex");

        using (var scope = (await _providerTask).CreateScope())
        using (scope.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(acme))
        {
            var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
            audit.SetAction("tenant.action");
            await audit.SubmitAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        // Neither another tenant nor the host may read a tenant's audit trail.
        using var asGlobex = (await _providerTask).CreateScope();
        using (asGlobex.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(globex))
        {
            Assert.Empty(await QueryIn(asGlobex.ServiceProvider, "tenant.action"));
        }

        using var asHost = (await _providerTask).CreateScope();
        Assert.Empty(await QueryIn(asHost.ServiceProvider, "tenant.action"));

        using var asAcme = (await _providerTask).CreateScope();
        using (asAcme.ServiceProvider.GetRequiredService<ICurrentTenant>().Change(acme))
        {
            Assert.Single(await QueryIn(asAcme.ServiceProvider, "tenant.action"));
        }
    }

    [Fact]
    public async Task QueryFiltersByActionAndPages()
    {
        for (var index = 0; index < 3; index++)
        {
            using var scope = (await _providerTask).CreateScope();
            var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
            audit.SetAction($"bulk.action.{index}");
            await audit.SubmitAsync(cancellationToken: TestContext.Current.CancellationToken);
        }

        using var queryScope = (await _providerTask).CreateScope();
        var query = queryScope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        var filtered = await query.FindAsync(new MotteAuditLogQuery(Action: "bulk.action.1"), token);
        var entry = Assert.Single(filtered);
        Assert.Equal("bulk.action.1", entry.Action);

        var firstPage = await query.FindAsync(new MotteAuditLogQuery(Take: 2), token);
        Assert.Equal(2, firstPage.Count);

        var secondPage = await query.FindAsync(new MotteAuditLogQuery(Take: 2, Skip: 2), token);
        Assert.Single(secondPage);
        Assert.All(secondPage, record => Assert.DoesNotContain(record.Id, firstPage.Select(entry => entry.Id)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            query.FindAsync(new MotteAuditLogQuery(Take: 0), token).AsTask());
    }

    [Fact]
    public void Redactor_MasksSensitiveNamesAndSummarizesLargeValues()
    {
        var redactor = new MotteAuditValueRedactor(Create(new MotteAuditLoggingOptions { MaxValueLength = 32 }));

        Assert.Equal("***", redactor.Describe("hunter2", "PasswordHash"));
        Assert.Equal("***", redactor.Describe("value", "RefreshToken"));
        Assert.Equal("***", redactor.Describe("value", "MyApiKey"));
        Assert.Equal("***", redactor.Describe("value", "SecurityStamp"));
        Assert.Null(redactor.Describe(null, "Email"));
        Assert.Equal("Ada", redactor.Describe("Ada", "DisplayName"));
        Assert.StartsWith("binary(8 bytes, sha256:", redactor.Describe(new byte[8], "Payload"), StringComparison.Ordinal);

        var longValue = new string('x', 200);
        var summary = redactor.Describe(longValue, "Note");
        Assert.StartsWith(new string('x', 32), summary, StringComparison.Ordinal);
        Assert.Contains("(sha256:", summary, StringComparison.Ordinal);

        // Two different long values must remain distinguishable without storing either one.
        Assert.NotEqual(summary, redactor.Describe(new string('y', 200), "Note"));
    }

    [Fact]
    public async Task MalformedJsonResponsesFallBackToTextInsteadOfFailingTheAudit()
    {
        var provider = await BuildProviderAsync(static options => options.CaptureResponses = true);
        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo("POST", "/api/orders"));
        // A client that hung up mid-write leaves a truncated body behind; the audit row must still be written.
        audit.SetResponse("""{"total":12,"access""", "application/json");
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 200, null, token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token),
            record => record.HttpMethod == "POST");
        Assert.True(entry.ResponseCaptured);
        Assert.Contains("total", entry.ResponseBody, StringComparison.Ordinal);
    }

    [Fact]
    public void Redactor_DropsValuesListedAsIgnored()
    {
        var options = new MotteAuditLoggingOptions();
        options.IgnoredPropertyNames.Add("internalnote");
        var redactor = new MotteAuditValueRedactor(Create(options));

        Assert.Null(redactor.Describe("anything", "CustomerInternalNote"));
        Assert.Equal("kept", redactor.Describe("kept", "Comment"));
    }

    [Fact]
    public void Redactor_HonoursAdditionalSensitiveNames()
    {
        var options = new MotteAuditLoggingOptions();
        options.SensitivePropertyNames.Add("internalid");
        var redactor = new MotteAuditValueRedactor(Create(options));

        Assert.Equal("***", redactor.Describe("value", "CustomerInternalId"));
    }

    [Fact]
    public void Options_RejectAbsurdValueCaps()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new MotteAuditValueRedactor(Create(new MotteAuditLoggingOptions { MaxValueLength = 4 }))
                .Describe("value", "Note"));
    }

    [Fact]
    public async Task DisabledAuditCapturesNothing()
    {
        var options = Create(new MotteAuditLoggingOptions { IsEnabled = false });
        var writer = new MotteAuditLogWriter(
            null!,
            new FixedIds(),
            new MotteAuditValueRedactor(options),
            options,
            null,
            new TestCurrentUser(),
            new HostTenant(),
            TimeProvider.System,
            new MotteCorrelationIdProvider(),
            [],
            null!,
            null);

        // Capture is off, so no ORM is ever touched and no identifier is consumed.
        writer.SetAction("nothing");
        writer.Record(new MotteEntityChangeSet(typeof(MotteUser), nameof(MotteUser), "Id=1", "updated",
            [new MotteEntityChange("Email", "a", "b")]));
        await writer.FlushAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ResponseBodyIsNotStoredByDefault()
    {
        using var scope = (await _providerTask).CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo("GET", "/api/orders"));
        audit.SetResponse("""{"refreshToken":"abc123"}""", "application/json");
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 200, null, token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token), record => record.Url == "/api/orders" && record.HttpMethod == "GET");
        Assert.False(entry.ResponseCaptured);
        Assert.Null(entry.ResponseBody);
        Assert.Equal("GET", entry.HttpMethod);
        Assert.Equal("/api/orders", entry.Url);
        Assert.Equal(200, entry.HttpStatusCode);
        Assert.NotNull(entry.Application);
    }

    [Fact]
    public async Task StoredResponsesStillMaskCredentials()
    {
        var provider = await BuildProviderAsync(static options => options.CaptureResponses = true);
        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo("POST", "/api/orders"));
        audit.SetResponse("""{"total":12,"accessToken":"secret-value","note":"ok"}""", "application/json; charset=utf-8");
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 201, null, token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token), record => record.Url == "/api/orders" && record.HttpMethod == "POST");
        Assert.True(entry.ResponseCaptured);
        Assert.Contains("***", entry.ResponseBody, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", entry.ResponseBody, StringComparison.Ordinal);
        Assert.Contains("\"total\":12", entry.ResponseBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AuthResponsesStayOutOfTheAuditTableEvenWhenCaptureIsOn()
    {
        var provider = await BuildProviderAsync(static options => options.CaptureResponses = true);
        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo("POST", "/api/auth/login"));
        audit.SetResponse("""{"refreshToken":"almost-stored"}""", "application/json");
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 200, null, token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token), record => record.Url == "/api/auth/login" && record.HttpMethod == "POST");
        Assert.False(entry.ResponseCaptured);
        Assert.Null(entry.ResponseBody);
    }

    [Fact]
    public async Task NonJsonResponsesAreNotStored()
    {
        var provider = await BuildProviderAsync(static options => options.CaptureResponses = true);
        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo("GET", "/reports/csv"));
        audit.SetResponse("a,b,c", "text/csv");
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 200, null, token);

        Assert.False(Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token), record => record.Url == "/reports/csv" && record.HttpMethod == "GET").ResponseCaptured);
    }

    [Fact]
    public async Task ActionAndErrorRowsDescribeTheOperation()
    {
        using var scope = (await _providerTask).CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;
        var outer = new InvalidOperationException("refund rejected for the tenant",
            new InvalidOperationException("ledger unavailable"));
        outer.Data["apiKey"] = "not-stored-by-default";

        audit.BeginRequest(new MotteAuditRequestInfo("POST", "/api/orders/refund"));
        audit.AddAction(new MotteAuditActionInfo(
            "RefundAsync",
            "Orders.RefundService",
            new Dictionary<string, object?>
            {
                ["orderId"] = 42L,
                ["password"] = "hunter2",
                ["reason"] = new string('z', 400),
            },
            DurationMilliseconds: 12));
        audit.AddError(outer);
        await audit.CompleteRequestAsync(MotteAuditResult.Failure, 500, "refund rejected", token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token), record => record.Url == "/api/orders/refund" && record.HttpMethod == "POST");
        Assert.Equal(MotteAuditResult.Failure, entry.Result);
        Assert.Contains("refund rejected", entry.FailureMessage, StringComparison.Ordinal);

        var action = Assert.Single(await query.GetActionsAsync(entry.Id, token));
        Assert.Equal("Orders.RefundService", action.ServiceName);
        Assert.Equal("RefundAsync", action.MethodName);
        Assert.Contains("\"orderId\":42", action.ParametersJson, StringComparison.Ordinal);
        Assert.Contains("***", action.ParametersJson, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", action.ParametersJson, StringComparison.Ordinal);
        Assert.Contains("(sha256:", action.ParametersJson, StringComparison.Ordinal);

        var errors = await query.GetErrorsAsync(entry.Id, token);
        Assert.Equal(2, errors.Count);
        Assert.Equal("System.InvalidOperationException", errors[0].ExceptionType);
        Assert.Contains("refund rejected", errors[0].Message, StringComparison.Ordinal);
        Assert.Null(errors[0].StackTrace);
        Assert.Null(errors[0].Data);
        Assert.Contains("ledger unavailable", errors[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task IgnoredEntityTypesProduceNoChangeRows()
    {
        var provider = await BuildProviderAsync(static options => options.IgnoredEntityTypeNames.Add(nameof(MotteUser)));
        using var scope = provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.SetAction("identity.create");
        Assert.True((await scope.ServiceProvider.GetRequiredService<IMotteUserManager>()
            .CreateAsync("kim", "Password1234", cancellationToken: token)).IsSuccess);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Action: "identity.create"), token));
        Assert.Empty(await query.GetChangesAsync(entry.Id, token));
    }

    [Fact]
    public void Redactor_JsonMasksSensitiveNamesAndDropsIgnoredOnes()
    {
        var options = new MotteAuditLoggingOptions { MaxValueLength = 32 };
        options.IgnoredPropertyNames.Add("reason");
        options.SensitiveParameterNames.Add("customerref");
        var redactor = new MotteAuditValueRedactor(Create(options));

        var json = redactor.ToJson(new Payload("Ada", "bearer-xyz", "because it fits", "c-1", 7, []));
        Assert.Contains("\"Name\":\"Ada\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Token\":\"***\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Reason\":null", json, StringComparison.Ordinal);
        Assert.Contains("\"CustomerRef\":\"***\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Count\":7", json, StringComparison.Ordinal);
        Assert.Contains("\"Secret\":null", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Redactor_StopsAtSelfReferencingGraphs()
    {
        var redactor = new MotteAuditValueRedactor(Create(new MotteAuditLoggingOptions()));
        var node = new Node();
        node.Next = node;

        var json = redactor.ToJson(node);
        Assert.Contains("Next", json, StringComparison.Ordinal);
    }

    [Fact]
    public void EntityHistoryOptions_NarrowWhichEntitiesAreCaptured()
    {
        var options = new MotteAuditLoggingOptions();
        Assert.True(options.IsEntityHistoryEnabled(typeof(MotteUser)));

        options.IgnoredEntityTypeNames.Add(nameof(MotteUser));
        Assert.False(options.IsEntityHistoryEnabled(typeof(MotteUser)));

        // A selector decides alone, so an entity outside every selector is not captured.
        var selected = new MotteAuditLoggingOptions();
        selected.EntityHistorySelectors.Add(static type => type.Name == nameof(MotteRole));
        Assert.True(selected.IsEntityHistoryEnabled(typeof(MotteRole)));
        Assert.False(selected.IsEntityHistoryEnabled(typeof(MotteUser)));
    }

    [Fact]
    public void ResponseContentTypeGateIsTheExactList()
    {
        var options = new MotteAuditLoggingOptions();
        Assert.True(options.CapturesResponseFor("application/json; charset=utf-8"));
        Assert.False(options.CapturesResponseFor("application/vnd.acme+json"));
        Assert.False(options.CapturesResponseFor("application/pdf"));
        Assert.False(options.CapturesResponseFor(null));

        // A vendor type is stored only when someone decides that explicitly.
        options.ResponseContentTypes.Add("application/vnd.acme+json");
        Assert.True(options.CapturesResponseFor("application/vnd.acme+json"));
    }

    [Fact]
    public async Task QueryStringCredentialsAreMaskedOnTheStoredUrl()
    {
        using var scope = (await _providerTask).CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IMotteAuditLogWriter>();
        var query = scope.ServiceProvider.GetRequiredService<IMotteAuditLogQueryService>();
        var token = TestContext.Current.CancellationToken;

        audit.BeginRequest(new MotteAuditRequestInfo(
            "GET",
            "/api/orders?refreshToken=eyJhbGciOi.secret&currency=EUR&page=2"));
        await audit.CompleteRequestAsync(MotteAuditResult.Success, 200, null, token);

        var entry = Assert.Single(await query.FindAsync(new MotteAuditLogQuery(Take: 20), token),
            record => record.HttpMethod == "GET");
        Assert.Contains("refreshToken=%2A%2A%2A", entry.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("eyJhbGciOi", entry.Url, StringComparison.Ordinal);
        Assert.Contains("currency=EUR", entry.Url, StringComparison.Ordinal);
        Assert.Contains("page=2", entry.Url, StringComparison.Ordinal);
    }

    sealed record Payload(
        string Name,
        string Token,
        string Reason,
        string CustomerRef,
        int Count,
        string[] Tags)
    {
        [DisableMotteAuditing]
        public string Secret { get; init; } = "hidden";
    }

    sealed class Node
    {
        public Node? Next { get; set; }
    }

    async Task<IReadOnlyList<MotteAuditLogRecord>> QueryIn(IServiceProvider services, string action)
        => await services.GetRequiredService<IMotteAuditLogQueryService>().FindAsync(
            new MotteAuditLogQuery(Action: action),
            TestContext.Current.CancellationToken);

    async Task<int> CountEntriesAsync()
    {
        using var scope = (await _providerTask).CreateScope();
        var orm = scope.ServiceProvider.GetRequiredService<QuickSqlOrm>();
        return (await orm.Select<MotteAuditLogRecord>().ToListAsync()).Count;
    }

    async Task<ServiceProvider> BuildProviderAsync() => await BuildProviderAsync(null);

    /// <summary>
    /// Builds a provider on its own database. Options that change what is captured need a clean store, and
    /// a second provider per test keeps the assertions about "off by default" honest.
    /// </summary>
    async Task<ServiceProvider> BuildProviderAsync(Action<MotteAuditLoggingOptions>? configure)
    {
        var database = configure is null
            ? _database
            : Path.Combine(Path.GetTempPath(), $"motte-audit-{Guid.NewGuid():N}.db");
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddLogging();
        services.AddMotteApplication<AuditHostModule>();
        services.Configure<MotteIdentityOptions>(options => options.PasswordIterations = 1_000);
        if (configure is not null)
        {
            services.Configure(configure);
        }

        services.Configure<MotteMultiTenancyOptions>(options =>
        {
            options.Tenants.Add(new TenantDefinition { Id = 1, Key = "acme", Name = "Acme" });
            options.Tenants.Add(new TenantDefinition { Id = 2, Key = "globex", Name = "Globex" });
        });
        services.AddMotteQuickSqlOrm(DbKind.Sqlite, $"Data Source={database}", builder =>
        {
            builder.SchemaSync = SchemaSyncPolicy.Execute;
            builder.ForceSchemaSync = true;
        });

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await MotteQuickSqlSchema.SyncStructureAsync(provider);
        if (configure is not null)
        {
            _variants.Add((provider, database));
        }

        return provider;
    }

    sealed class FixedIds : Motte.Id.IMotteIdGenerator
    {
        long _next = 1000;

        public long NextId() => ++_next;
    }

    sealed class HostTenant : ICurrentTenant
    {
        public bool IsAvailable => false;

        public long? Id => null;

        public string? Key => null;

        public string? Name => null;

        public TenantInfo? Tenant => null;

        public IDisposable Change(TenantInfo? tenant) => new Noop();

        public IDisposable Change(long? tenantId, string? key = null, string? name = null) => new Noop();

        sealed class Noop : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    [Fact]
    public void DisableAuditingCoversEveryPlaceAnOperationIsDeclared()
    {
        // The endpoint generator reads the contract interface and the method on it; the implementation
        // class is not visible to it at all. An attribute that cannot be applied to an interface leaves the
        // documented "mark the service type" advice uncompilable, and a generator test that stubs the
        // attribute cannot catch that — so the usage is checked against the real type here.
        var usage = typeof(DisableMotteAuditingAttribute)
            .GetCustomAttributesData()
            .Single(static attribute => attribute.AttributeType == typeof(AttributeUsageAttribute));
        var targets = (AttributeTargets)usage.ConstructorArguments[0].Value!;

        Assert.True(targets.HasFlag(AttributeTargets.Interface), nameof(AttributeTargets.Interface));
        Assert.True(targets.HasFlag(AttributeTargets.Method), nameof(AttributeTargets.Method));
        Assert.True(targets.HasFlag(AttributeTargets.Parameter), nameof(AttributeTargets.Parameter));
        Assert.True(targets.HasFlag(AttributeTargets.Property), nameof(AttributeTargets.Property));
    }

    [DependsOn(typeof(MotteIdentityModule), typeof(MotteAuditLoggingModule), typeof(MotteMultiTenancyModule))]
    sealed class AuditHostModule : MotteModule;
}
