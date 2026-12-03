using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuickSql;
using Atrium.Idempotency;
using Atrium.Uow;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Persistent idempotency key record. The stable key keeps the table bounded by (partition, operation, key).</summary>
[Table("AtriumIdempotency")]
public sealed class AtriumIdempotencyRecord
{
    internal const int InProgress = 1;
    internal const int Completed = 2;

    /// <summary>Stable hash of partition, operation and idempotency key.</summary>
    [Key]
    [MaxLength(64)]
    public string Id { get; set; } = string.Empty;

    /// <summary>Hex SHA-256 of the request fingerprint.</summary>
    [MaxLength(64)]
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Lease owned by the request currently executing the operation.</summary>
    [MaxLength(64)]
    public string LeaseId { get; set; } = string.Empty;

    /// <summary><see cref="InProgress"/> or <see cref="Completed"/>.</summary>
    public int Status { get; set; }

    /// <summary>UTC instant after which the key may be reused.</summary>
    public DateTime ExpiresAt { get; set; }

    public int ResponseStatus { get; set; }

    public string? ResponseContentType { get; set; }

    public byte[]? ResponseBody { get; set; }

    public string ResponseHeaders { get; set; } = "{}";

    public DateTime CreatedAt { get; set; }

    public DateTime? CompletedAt { get; set; }
}
