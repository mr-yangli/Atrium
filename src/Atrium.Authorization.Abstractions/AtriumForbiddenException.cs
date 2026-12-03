using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Raised when authorization is refused for an authenticated subject.</summary>
/// <remarks>
/// Kept free of the HTTP layer so application code can throw it; the ASP.NET Core integration maps it to
/// a <c>403</c> envelope. A failure to authenticate is a different condition and must stay <c>401</c>.
/// </remarks>
public sealed class AtriumForbiddenException : Exception
{
    /// <summary>Creates a denial.</summary>
    /// <param name="code">Stable machine-readable code, such as <c>Authz.PermissionDenied</c>.</param>
    /// <param name="message">Public message without secrets.</param>
    /// <param name="permissionName">Permission that was refused, when one applies.</param>
    public AtriumForbiddenException(string code, string message, string? permissionName = null)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        PermissionName = permissionName;
    }

    /// <summary>Gets the machine-readable error code.</summary>
    public string Code { get; }

    /// <summary>Gets the refused permission, when the denial names one.</summary>
    public string? PermissionName { get; }
}
