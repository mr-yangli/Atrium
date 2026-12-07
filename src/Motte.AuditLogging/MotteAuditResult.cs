namespace Motte.AuditLogging;

/// <summary>Outcome vocabulary for audit entries.</summary>
public static class MotteAuditResult
{
    /// <summary>The operation completed.</summary>
    public const string Success = "success";

    /// <summary>The operation failed.</summary>
    public const string Failure = "failure";

    /// <summary>Authorization refused the operation.</summary>
    public const string Denied = "denied";
}
