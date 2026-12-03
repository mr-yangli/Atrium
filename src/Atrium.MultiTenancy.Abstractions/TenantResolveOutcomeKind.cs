namespace Atrium.MultiTenancy;

/// <summary>What a contributor concluded about the tenant for the current request.</summary>
public enum TenantResolveOutcomeKind
{
    /// <summary>The contributor saw no tenant information; the next contributor decides.</summary>
    NotHandled = 0,

    /// <summary>The contributor deliberately selected the host scope.</summary>
    Host = 1,

    /// <summary>The contributor resolved a tenant that still has to pass trust validation.</summary>
    Tenant = 2,

    /// <summary>
    /// The request named a tenant that is unknown or disabled. This is a rejection rather than a miss:
    /// answering it with the host scope would hand the caller a wider visibility than it requested.
    /// </summary>
    Unknown = 3,
}
