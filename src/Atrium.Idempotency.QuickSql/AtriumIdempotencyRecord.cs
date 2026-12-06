using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using QuickSql.Metadata;
using Atrium.Data;

namespace Atrium.Idempotency.QuickSql;

/// <summary>Persistent idempotency key record. The stable key keeps the table bounded by (partition, operation, key).</summary>
[Table("AtriumIdempotency")]
[Index(nameof(ExpiresAt))]
public sealed class AtriumIdempotencyRecord : IEntity<string>
{
    internal const int InProgress = 1;
    internal const int Completed = 2;

    /// <summary>
    /// Stable hash of partition, operation and idempotency key.
    /// </summary>
    /// <remarks>
    /// The width is repeated on <c>QuickColumn</c> because that is what the primary-key DDL path reads:
    /// <c>[MaxLength]</c> alone produced a TEXT key, which MySQL refuses outright — the table could not be
    /// created there at all. Live-tested on MySQL on 2026-12-07.
    /// </remarks>
    [Key]
    [MaxLength(64)]
    [QuickColumn(Length = 64)]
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

    /// <summary>HTTP status of the stored response, replayed verbatim.</summary>
    public int ResponseStatus { get; set; }

    /// <summary>Content type of the stored response.</summary>
    public string? ResponseContentType { get; set; }

    /// <summary>Stored response body, bounded by the configured limit.</summary>
    public byte[]? ResponseBody { get; set; }

    /// <summary>Safe response headers as JSON. Cookies are excluded, so a replay cannot re-issue a session.</summary>
    public string ResponseHeaders { get; set; } = "{}";

    /// <summary>UTC instant the key was claimed.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>UTC instant the response was stored, or null while the operation is still in progress.</summary>
    public DateTime? CompletedAt { get; set; }
}
