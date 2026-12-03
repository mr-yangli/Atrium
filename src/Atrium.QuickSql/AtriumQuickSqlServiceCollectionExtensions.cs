using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using QuickSql;
using Atrium.MultiTenancy;

namespace Atrium.QuickSql;

/// <summary>Registers QuickSql with the Atrium data conventions applied per scope.</summary>
public static class AtriumQuickSqlServiceCollectionExtensions
{
    /// <summary>
    /// Registers one scoped <see cref="QuickSqlOrm"/> for the application, using the host connection
    /// string for shared-database tenants and the tenant resolver for dedicated databases.
    /// </summary>
    /// <remarks>
    /// Call this once per provider. Atrium appends its own AfterBuild step after the caller's
    /// configuration, so the conventions are applied on top of anything the host set on the builder.
    /// </remarks>
    [RequiresUnreferencedCode("QuickSql builds entity contracts and translates filter predicates reflectively on the default registration path.")]
    [RequiresDynamicCode("QuickSql compiles entity read and write delegates on the default registration path.")]
    public static IServiceCollection AddAtriumQuickSqlOrm(
        this IServiceCollection services,
        DbKind kind,
        string connectionString,
        Action<QuickSqlOrmBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        return services.AddQuickSqlOrm(
            kind,
            provider => ResolveConnectionString(provider, connectionString),
            builder => Configure(builder, configure));
    }

    /// <summary>Same registration with a host supplied connection string factory for the shared database.</summary>
    [RequiresUnreferencedCode("QuickSql builds entity contracts and translates filter predicates reflectively on the default registration path.")]
    [RequiresDynamicCode("QuickSql compiles entity read and write delegates on the default registration path.")]
    public static IServiceCollection AddAtriumQuickSqlOrm(
        this IServiceCollection services,
        DbKind kind,
        Func<IServiceProvider, string> hostConnectionStringFactory,
        Action<QuickSqlOrmBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(hostConnectionStringFactory);

        return services.AddQuickSqlOrm(
            kind,
            provider => ResolveConnectionString(provider, hostConnectionStringFactory),
            builder => Configure(builder, configure));
    }

    static void Configure(QuickSqlOrmBuilder builder, Action<QuickSqlOrmBuilder>? configure)
    {
        configure?.Invoke(builder);
        builder.AfterBuild.Add(AtriumQuickSqlConventions.Apply);
    }

    static string ResolveConnectionString(IServiceProvider services, Func<IServiceProvider, string> hostFactory)
    {
        var tenant = services.GetService<ICurrentTenant>()?.Tenant;
        return tenant is null || tenant.IsSharedDatabase
            ? hostFactory(services)
            : RequireResolver(services).Resolve(tenant);
    }

    static string ResolveConnectionString(IServiceProvider services, string hostConnectionString)
    {
        var tenant = services.GetService<ICurrentTenant>()?.Tenant;
        return tenant is null || tenant.IsSharedDatabase
            ? hostConnectionString
            : RequireResolver(services).Resolve(tenant);
    }

    static ITenantConnectionStringResolver RequireResolver(IServiceProvider services)
        => services.GetService<ITenantConnectionStringResolver>()
            ?? throw new InvalidOperationException(
                "A DatabasePerTenant tenant was resolved but no ITenantConnectionStringResolver is registered; " +
                "register AtriumQuickSqlModule or supply a resolver.");
}

/// <summary>
/// Snowflake identifiers for the persistence layer.
/// </summary>
/// <remarks>
/// One generator per process, keyed by the deployment's worker identifier: two generators sharing a worker
/// identifier can produce the same identifier, which is why this is registered once rather than per module.
/// </remarks>
public sealed class QuickIdGenerator : Atrium.Id.IAtriumIdGenerator
{
    readonly global::QuickId.SnowflakeIdGenerator _generator;

    /// <summary>Creates a generator for one worker identifier, unique across active processes.</summary>
    public QuickIdGenerator(int workerId) => _generator = new global::QuickId.SnowflakeIdGenerator(workerId);

    /// <inheritdoc />
    public long NextId() => _generator.NextId();
}
