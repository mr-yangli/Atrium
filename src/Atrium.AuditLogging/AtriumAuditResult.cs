using Microsoft.Extensions.Options;
using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>Outcome vocabulary for audit entries.</summary>
public static class AtriumAuditResult
{
    /// <summary>The operation completed.</summary>
    public const string Success = "success";

    /// <summary>The operation failed.</summary>
    public const string Failure = "failure";

    /// <summary>Authorization refused the operation.</summary>
    public const string Denied = "denied";
}
