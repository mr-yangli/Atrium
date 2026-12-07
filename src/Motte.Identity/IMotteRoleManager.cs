using Motte.Results;

namespace Motte.Identity;

/// <summary>Manages roles and the user-role memberships that carry permissions.</summary>
/// <remarks>
/// The role <see cref="MotteRole.Name"/> is the key used by permission grants and endpoint policies, so a
/// static role cannot be renamed or deleted, and renaming a normal role is not offered: grants and policies
/// would keep pointing at the old name.
/// </remarks>
public interface IMotteRoleManager
{
    /// <summary>Creates a role in the ambient tenant.</summary>
    ValueTask<MotteResult<MotteRole>> CreateAsync(
        string name,
        bool isStatic = false,
        CancellationToken cancellationToken = default);

    /// <summary>Finds a role by name.</summary>
    ValueTask<MotteRole?> FindByNameAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>Lists roles ordered by name.</summary>
    ValueTask<IReadOnlyList<MotteRole>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Deletes a role and its memberships.</summary>
    ValueTask<MotteResult> DeleteAsync(long roleId, CancellationToken cancellationToken = default);

    /// <summary>Adds a user to a role.</summary>
    ValueTask<MotteResult> AddToRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Removes a user from a role.</summary>
    ValueTask<MotteResult> RemoveFromRoleAsync(
        long userId,
        string roleName,
        CancellationToken cancellationToken = default);

    /// <summary>Lists the role names a user holds.</summary>
    ValueTask<IReadOnlyList<string>> GetRoleNamesAsync(long userId, CancellationToken cancellationToken = default);
}
