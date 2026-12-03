namespace Atrium.Authorization;

/// <summary>Contributes the permissions a module exposes.</summary>
/// <remarks>
/// Definitions are compile-time facts contributed by modules. Granting a permission is data, and naming a
/// permission here without any grant path still leaves it denied, so the two must stay separate.
/// </remarks>
public interface IPermissionDefinitionProvider
{
    /// <summary>Defines this module's permission groups and permissions.</summary>
    void Define(IPermissionDefinitionContext context);
}
