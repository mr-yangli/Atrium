using Microsoft.Extensions.Options;
using Atrium.Id;
using Atrium.MultiTenancy;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>Manages roles and the user-role memberships that carry permissions.</summary>
/// <remarks>
/// The role <see cref="AtriumRole.Name"/> is the key used by permission grants and endpoint policies, so a
/// static role cannot be renamed or deleted, and renaming a normal role is not offered: grants and policies
/// would keep pointing at the old name.
/// </remarks>
public interface IAtriumRoleManager
{
    /// <summary>Creates a role in the ambient tenant.</summary>
    ValueTask<AtriumResult<AtriumRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default);

    /// <summary>Finds a role by name.</summary>
    ValueTask<AtriumRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists roles ordered by name.</summary>
    ValueTask<IReadOnlyList<AtriumRole>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes a role and its memberships.</summary>
    ValueTask<AtriumResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default);

    /// <summary>Adds a user to a role.</summary>
    ValueTask<AtriumResult> AddToRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a user from a role.</summary>
    ValueTask<AtriumResult> RemoveFromRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the role names a user holds.</summary>
    ValueTask<IReadOnlyList<string>> GetRoleNamesAsync(long userId, CancellationToken cancellationToken = default);
}
