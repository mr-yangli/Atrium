using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Motte.Data;
using Motte.MultiTenancy;
using Motte.Security;
using Motte.Uow;

namespace Motte.QuickSql;

/// <summary>
/// The rerunnable migration entry: schema first, then seed contributors, one unit of work each.
/// </summary>
/// <remarks>
/// <para>
/// A migration is expected to be interrupted — a pod evicted, a laptop closed, a lock timeout on a busy
/// server. Per-contributor units of work make that survivable: a version row commits with the data it
/// describes, so an interrupted contributor leaves neither half behind, and the next run resumes at exactly
/// that contributor. Running the whole seed inside one transaction instead would replay every contributor
/// after one late failure, which is only tolerable while the seed set is small.
/// </para>
/// <para>
/// Baseline contributors (no version) run on every invocation and must stay idempotent by business key;
/// that is the documented rule in <c>docs/architecture.md</c> §11, and this entry does not paper over it.
/// </para>
/// </remarks>
public static class MotteDbMigrator
{
    /// <summary>Runs the migration against the databases reachable from <paramref name="services"/>.</summary>
    public static async ValueTask<MotteMigrationReport> RunAsync(
        IServiceProvider services,
        MotteMigrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var settings = options ?? new MotteMigrationOptions();

        var schemaSynced = false;
        if (settings.SyncSchema)
        {
            // One pass per target rather than one per run: the connection is chosen from the ambient tenant
            // while the scoped ORM is built, so a single host-side pass leaves every DatabasePerTenant tenant
            // without the tables that the next two steps expect, and their failure reads like a data bug.
            // Same ordering as seeding — apply the tenant, then resolve.
            foreach (var target in await ResolveTargetsAsync(services, settings, cancellationToken)
                .ConfigureAwait(false))
            {
                using var scope = services.CreateScope();
                using var tenant = scope.ServiceProvider.GetService<ICurrentTenant>()?.Change(target);
                await MotteQuickSqlSchema.SyncStructureAsync(services, cancellationToken).ConfigureAwait(false);
                schemaSynced = true;
            }
        }

        // Scripts first, seeds second: a seed that writes into a column some script still has to add fails
        // for a reason that reads like a data bug. Both steps iterate the same targets, because a tenant on
        // its own database has its own history — a run row lives in the database it describes.
        var sqlMigrations = settings.RunSqlMigrations
            ? await RunSqlMigrationsAsync(services, settings, cancellationToken).ConfigureAwait(false)
            : [];

        if (!settings.SeedData)
        {
            return new MotteMigrationReport(schemaSynced, sqlMigrations, [], 0);
        }

        var executed = new List<string>();
        var skipped = 0;
        foreach (var target in await ResolveTargetsAsync(services, settings, cancellationToken).ConfigureAwait(false))
        {
            var tenantId = target?.Id;
            var plan = Plan(services, cancellationToken);
            foreach (var (name, version) in plan)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = $"{name}:{version ?? "baseline"}";

                // One scope per contributor: the unit of work manager allows a single unit of work per
                // scope, and an isolated scope also keeps a long seed from holding one context open.
                using var scope = services.CreateScope();
                var provider = scope.ServiceProvider;

                // Context before services: resolving the store builds the scoped ORM, and with
                // DatabasePerTenant that is the moment a connection string is chosen. The other order seeds
                // a tenant's rows into whichever database the ambient context pointed at beforehand.
                using var principal = provider.GetService<IMotteExecutionContext>()
                    ?.Set(MotteExecutionPrincipal.System(settings.SystemPrincipalName));
                using var tenant = provider.GetService<ICurrentTenant>()?.Change(target);

                var runner = provider.GetRequiredService<DataSeedRunner>();
                var unitOfWorkManager = provider.GetRequiredService<IMotteUnitOfWorkManager>();
                var contributor = FindContributor(provider, name, version);
                var context = new DataSeedContext(provider, tenantId);

                await using var unitOfWork = await unitOfWorkManager
                    .BeginAsync(cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                try
                {
                    // The runner reports whether it actually ran, which distinguishes a skipped version from
                    // a fresh insert without re-reading the version store here.
                    if (await runner.RunAsync([contributor], context, cancellationToken).ConfigureAwait(false) > 0)
                    {
                        executed.Add(key);
                    }
                    else
                    {
                        skipped++;
                    }

                    await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    await unitOfWork.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw new InvalidOperationException(
                        $"Data seed '{key}' failed for tenant " +
                        $"{tenantId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "host"}. " +
                        "Re-running the migration resumes here.",
                        exception);
                }
            }
        }

        return new MotteMigrationReport(schemaSynced, sqlMigrations, executed, skipped);
    }

    static async ValueTask<IReadOnlyList<string>> RunSqlMigrationsAsync(
        IServiceProvider services,
        MotteMigrationOptions settings,
        CancellationToken cancellationToken)
    {
        using var probe = services.CreateScope();
        var contributors = probe.ServiceProvider.GetServices<IMotteSqlMigrationContributor>().ToArray();
        if (contributors.Length == 0)
        {
            // No module declared a script history, which is the common case and worth distinguishing from an
            // empty history: the log line below only appears when there is one to consider.
            return [];
        }

        List<string> applied = [];
        foreach (var target in await ResolveTargetsAsync(services, settings, cancellationToken).ConfigureAwait(false))
        {
            using var scope = services.CreateScope();
            var provider = scope.ServiceProvider;

            // Same rule as seeding: routing chooses the connection while the scope builds, so the tenant is
            // applied before anything resolves the ORM.
            using var principal = provider.GetService<IMotteExecutionContext>()
                ?.Set(MotteExecutionPrincipal.System(settings.SystemPrincipalName));
            using var tenant = provider.GetService<ICurrentTenant>()?.Change(target);

            try
            {
                applied.AddRange(await provider.GetRequiredService<MotteSqlMigrationRunner>()
                    .RunAsync(contributors, cancellationToken)
                    .ConfigureAwait(false));
            }
            catch (MotteSqlMigrationException)
            {
                // Already actionable: it names the contributor, the version, and both checksums. Wrapping it
                // would bury that in an inner exception, which is the part an operator needs.
                throw;
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    $"SQL migrations failed for tenant "
                    + $"{target?.Id.ToString(CultureInfo.InvariantCulture) ?? "host"}. "
                    + "Already-applied scripts are recorded and will not run again; re-running resumes at the first "
                    + "script that did not commit.",
                    exception);
            }
        }

        return applied;
    }

    /// <summary>
    /// Turns the requested tenant identifiers into tenant records, because connection routing reads the
    /// ambient <see cref="TenantInfo"/> and a record built from an identifier alone carries no storage mode.
    /// Seeding a DatabasePerTenant tenant by id alone would write its rows and its version records into the
    /// host database while reporting success.
    /// </summary>
    static async ValueTask<IReadOnlyList<TenantInfo?>> ResolveTargetsAsync(
        IServiceProvider services,
        MotteMigrationOptions settings,
        CancellationToken cancellationToken)
    {
        if (settings.TenantTargets.Count == 0)
        {
            return [];
        }

        ITenantStore? store = null;
        if (settings.TenantTargets.Any(static id => id is not null))
        {
            // The tenant registry lives in the host database, so it is read from its own scope before any
            // tenant-scoped scope is created.
            using var registry = services.CreateScope();
            store = registry.ServiceProvider.GetService<ITenantStore>();
        }

        var targets = new List<TenantInfo?>(settings.TenantTargets.Count);
        foreach (var tenantId in settings.TenantTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tenantId is null)
            {
                targets.Add(null);
                continue;
            }

            if (store is null)
            {
                // No registry means nothing to route by, so every tenant shares the host database. The
                // identifier stands in for key and name, which only ever appear in logs and audit rows.
                var label = tenantId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                targets.Add(new TenantInfo(tenantId.Value, label, label));
                continue;
            }

            targets.Add(await store.FindByIdAsync(tenantId.Value, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    $"Tenant {tenantId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)} is not "
                    + "registered, so the migration cannot decide which database it belongs in."));
        }

        return targets;
    }

    static IReadOnlyList<(string Name, string? Version)> Plan(IServiceProvider services, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        var plan = new List<(string, string?)>();
        foreach (var contributor in scope.ServiceProvider.GetRequiredService<IEnumerable<IDataSeedContributor>>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            plan.Add((contributor.Name, contributor.Version));
        }

        return plan;
    }

    static IDataSeedContributor FindContributor(
        IServiceProvider provider,
        string name,
        string? version)
    {
        foreach (var contributor in provider.GetServices<IDataSeedContributor>())
        {
            if (string.Equals(contributor.Name, name, StringComparison.Ordinal)
                && string.Equals(contributor.Version, version, StringComparison.Ordinal))
            {
                return contributor;
            }
        }

        throw new InvalidOperationException($"The data seed '{name}' disappeared between planning and running.");
    }
}
