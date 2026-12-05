using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuickSql;
using Atrium.Conventions;
using Atrium.Data;

namespace Atrium.QuickSql;

/// <summary>
/// Publishes a default repository for every entity a scanned session declares.
/// </summary>
/// <remarks>
/// <para>
/// This is ABP's <c>AddDefaultRepositories</c> behavior with the reflection moved to composition time: an
/// application service injects <c>IRepository&lt;Order, long&gt;</c> and writes no registration line. The pair of
/// entity and session comes from the session's own <see cref="DbSet{TEntity}"/> properties, which is the same
/// evidence the schema pass uses, so an entity that is not declared by a session gets no repository rather than
/// one that resolves against the wrong database.
/// </para>
/// <para>
/// Only entities implementing <see cref="IEntity{TKey}"/> are published. An entity without a declared key type
/// cannot have a typed <c>FindAsync</c>, and inventing one from a property named <c>Id</c> would silently pick
/// the wrong member on a composite or alternate-keyed table.
/// </para>
/// </remarks>
public sealed class AtriumRepositoryConventionExtension : IAtriumConventionExtension
{
    /// <inheritdoc />
    public void AfterScan(IServiceCollection services, AtriumConventionReport report)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(report);

        foreach (var entry in report.Registrations.ToArray())
        {
            if (entry.Rule != "context")
            {
                continue;
            }

            foreach (var property in entry.ImplementationType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.PropertyType.IsGenericType
                    || property.PropertyType.GetGenericTypeDefinition() != typeof(DbSet<>))
                {
                    continue;
                }

                Register(property.PropertyType.GenericTypeArguments[0], entry.ImplementationType, services, report);
            }
        }
    }

    void Register(Type entity, Type context, IServiceCollection services, AtriumConventionReport report)
    {
        if (KeyInterface(entity) is not { } keyContract)
        {
            return;
        }

        // Closed over the session, the entity, and its declared key: the implementation needs all three, and
        // the repository must reach the session that declares the entity rather than whichever one resolves.
        var key = keyContract.GenericTypeArguments[0];
        var implementation = typeof(AtriumRepository<,,>).MakeGenericType(context, entity, key);

        // Both shapes point at this one implementation: the keyed contract for callers that name the key type,
        // and the key-free one for the common injection — without ever passing a key as object.
        foreach (var contract in new[]
                 {
                     typeof(IRepository<,>).MakeGenericType(entity, key),
                     typeof(IReadOnlyRepository<,>).MakeGenericType(entity, key),
                     typeof(IBasicRepository<,>).MakeGenericType(entity, key),
                     typeof(IRepository<>).MakeGenericType(entity),
                     typeof(IReadOnlyRepository<>).MakeGenericType(entity),
                     typeof(IBasicRepository<>).MakeGenericType(entity),
                 })
        {
            // TryAdd keeps an explicit registration in charge, which is the rule every other convention here
            // follows: the deployment that wrote a line meant it.
            if (services.Any(descriptor => descriptor.ServiceType == contract))
            {
                continue;
            }

            services.Add(ServiceDescriptor.Scoped(contract, implementation));
            report.Add(new AtriumConventionRegistration(contract, implementation, ServiceLifetime.Scoped, "repository"));
        }
    }

    static Type? KeyInterface(Type entity)
    {
        foreach (var contract in entity.GetInterfaces())
        {
            if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEntity<>))
            {
                return contract;
            }
        }

        return null;
    }
}
