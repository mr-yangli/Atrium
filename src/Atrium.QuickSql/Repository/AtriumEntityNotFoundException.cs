namespace Atrium.QuickSql;

/// <summary>
/// A read that required an entity found nothing.
/// </summary>
/// <remarks>
/// The message names the entity type and the key, and says nothing about tenants or soft deletion. That is
/// deliberate: the row may be absent because it was deleted, because it belongs to another tenant, or because
/// it never existed, and telling those apart is a fact about the caller's trust boundary rather than something
/// to hand to whoever caused the request.
/// </remarks>
/// <param name="entityName">The entity type name.</param>
/// <param name="key">The key that was asked for.</param>
public sealed class AtriumEntityNotFoundException(string entityName, object? key)
    : InvalidOperationException($"{entityName} with key '{key}' was not found.")
{
    /// <summary>The entity type name.</summary>
    public string EntityName { get; } = entityName;

    /// <summary>The key that was asked for.</summary>
    public object? Key { get; } = key;
}
