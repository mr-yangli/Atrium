using Microsoft.Extensions.Options;
using QuickSql.Metadata;
using Atrium.Data;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Atrium.AuditLogging;

/// <summary>
/// Turns a column value into text that is safe to keep long term.
/// </summary>
/// <remarks>
/// Audit rows outlive the request that produced them, so a credential captured here is a leaked
/// credential. Anything the policy cannot describe within the configured length is replaced by a hash
/// plus its length, which still lets an investigator confirm two entries matched without revealing value.
/// </remarks>
public interface IAtriumAuditValueRedactor
{
    /// <summary>Describes one value for storage.</summary>
    string? Describe(object? value, string propertyName);
}
