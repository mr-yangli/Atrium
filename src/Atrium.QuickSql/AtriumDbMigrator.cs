using Microsoft.Extensions.DependencyInjection;
using Atrium.Data;
using Atrium.MultiTenancy;
using Atrium.Security;
using Atrium.Uow;

namespace Atrium.QuickSql;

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
public static class AtriumDbMigrator
{
    /// <summary>Runs the migration against the databases reachable from <paramref name="services"/>.</summary>
    public static async ValueTask<AtriumMigrationReport> RunAsync(
        IServiceProvider services,
        AtriumMigrationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var settings = options ?? new AtriumMigrationOptions();

        var schemaSynced = false;
        if (settings.SyncSchema)
        {
            await AtriumQuickSqlSchema.SyncStructureAsync(services, cancellationToken).ConfigureAwait(false);
            schemaSynced = true;
        }

        if (!settings.SeedData)
        {
            return new AtriumMigrationReport(schemaSynced, [], 0);
        }

        var executed = new List<string>();
        var skipped = 0;
        foreach (var tenantId in settings.TenantTargets)
        {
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
                using var principal = provider.GetService<IAtriumExecutionContext>()
                    ?.Set(AtriumExecutionPrincipal.System(settings.SystemPrincipalName));
                using var tenant = provider.GetService<ICurrentTenant>()?.Change(tenantId);

                var runner = provider.GetRequiredService<DataSeedRunner>();
                var unitOfWorkManager = provider.GetRequiredService<IAtriumUnitOfWorkManager>();
                var contributor = FindContributor(provider, name, version);
                var context = new DataSeedContext(provider, tenantId);

                await using var unitOfWork = unitOfWorkManager.Begin();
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

        return new AtriumMigrationReport(schemaSynced, executed, skipped);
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
