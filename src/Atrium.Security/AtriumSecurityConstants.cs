using System.Security.Claims;

namespace Atrium.Security;

/// <summary>Names shared by the security abstractions.</summary>
public static class AtriumSecurityConstants
{
    /// <summary>Authentication type recorded for a framework supplied execution principal.</summary>
    public const string AuthenticationType = "Atrium.Execution";
}
