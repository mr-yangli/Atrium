using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Atrium.QuickSql;

/// <summary>Registration entry for a module's embedded SQL history.</summary>
public static class AtriumSqlMigrationServiceCollectionExtensions
{
    /// <summary>
    /// Adds the <c>{Folder}//{{version}}__{{name}}.sql</c> embedded resources of an assembly as a versioned
    /// SQL history, applied once per database by <see cref="AtriumDbMigrator"/>.
    /// </summary>
    /// <typeparam name="TModule">A type from the module whose scripts should be read.</typeparam>
    /// <param name="services">The host's service collection.</param>
    /// <param name="folder">The project folder holding the scripts, which becomes part of the resource name.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAtriumSqlMigrations<TModule>(
        this IServiceCollection services,
        string folder = "Migrations")
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IAtriumSqlMigrationContributor>(
                new EmbeddedSqlMigrationContributor(typeof(TModule).Assembly, folder)));
        return services;
    }

    /// <summary>
    /// Adds a SQL history written in code, for a module that generates its scripts or reads them from a
    /// packaging step rather than embedding files.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="contributor">The history to add.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddAtriumSqlMigrations(
        this IServiceCollection services,
        IAtriumSqlMigrationContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(contributor);
        services.TryAddEnumerable(ServiceDescriptor.Singleton(contributor));
        return services;
    }
}
