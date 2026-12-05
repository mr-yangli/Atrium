namespace Atrium.QuickSql;

/// <summary>How Atrium deletes stored data that has passed its retention.</summary>
/// <remarks>
/// <para>
/// Read from the <c>Atrium:Retention</c> section. Three kinds of data grow without one: idempotency
/// records, refresh tokens, and audit logs. Each has its own duration here, next to the schedule, so the
/// operator answers "how long do we keep it" in one place.
/// </para>
/// <para>
/// Idempotency records and refresh tokens are deleted once they have been dead for their grace period,
/// and both are on by default: neither is worth keeping, and a table that only grows is an outage with a
/// late date. Audit logs are the exception. They are kept until <see cref="AuditLogRetention"/> is set,
/// because deleting an audit trail is a decision someone has to make.
/// </para>
/// </remarks>
public sealed class AtriumRetentionOptions
{
    /// <summary>Configuration section this type is bound from.</summary>
    public const string SectionName = "Atrium:Retention";

    /// <summary>
    /// Gets or sets whether the built-in schedule runs. Leave it on and set an <see cref="Interval"/>, or
    /// turn it off and call <see cref="AtriumRetentionRunner.RunAsync"/> from a scheduler the host already
    /// has. Replicas coordinate through <see cref="IAtriumRetentionGate"/>, so leaving it on with several
    /// instances does not multiply the work.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets how often a cleanup pass runs. At least one minute.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets or sets how long after startup the first pass runs. A pass reads the tenant registry and then
    /// deletes, which is work a starting host does not need on its critical path.
    /// </summary>
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets or sets how many rows one delete removes. At most 1000: a batch is selected by key and deleted
    /// by key in one statement, and the point of batching is that no single statement holds its lock for
    /// long.
    /// </summary>
    public int BatchSize { get; set; } = 1000;

    /// <summary>
    /// Gets or sets how many batches one participant may delete in one pass. Together with
    /// <see cref="BatchSize"/> this bounds the work per pass; what is left over is taken by the next.
    /// </summary>
    public int MaxBatchesPerRun { get; set; } = 100;

    /// <summary>
    /// Gets or sets how long an idempotency record is kept after its key expired. Zero is enough: the key is
    /// free to reuse from the moment it expires, so a client retrying after that is a new request. Null keeps
    /// every record, which is how an operator turns this one cleanup off without stopping the others.
    /// </summary>
    public TimeSpan? IdempotencyGracePeriod { get; set; } = TimeSpan.Zero;

    /// <summary>
    /// Gets or sets how long an expired or revoked refresh token is kept after it stopped being usable, or
    /// <see langword="null"/> to keep every token forever.
    /// </summary>
    /// <remarks>
    /// A replaced token presented again is what proves a chain was stolen, and that proof is the row. The
    /// grace period is how long the proof lasts: a token replayed after it is reported as unknown instead,
    /// and the family it belonged to is not revoked. Fourteen days covers a client that comes back from a
    /// long offline period, which is the honest case that looks like theft.
    /// </remarks>
    public TimeSpan? RefreshTokenGracePeriod { get; set; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Gets or sets how long audit logs are kept, counted from the start of the operation. Null keeps them
    /// forever, which is the default.
    /// </summary>
    public TimeSpan? AuditLogRetention { get; set; }

    /// <summary>Throws when a value cannot be applied.</summary>
    internal void Validate()
    {
        if (Interval < TimeSpan.FromMinutes(1))
        {
            throw new ArgumentOutOfRangeException(nameof(Interval), Interval, "A retention pass cannot run more often than once a minute.");
        }

        if (StartupDelay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(StartupDelay), StartupDelay, "The retention startup delay cannot be negative.");
        }

        if (BatchSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "A retention batch holds 1 to 1000 rows.");
        }

        if (MaxBatchesPerRun < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxBatchesPerRun), MaxBatchesPerRun, "A retention pass runs at least one batch per participant.");
        }

        if (IdempotencyGracePeriod < TimeSpan.Zero || RefreshTokenGracePeriod < TimeSpan.Zero)
        {
            throw new ArgumentException("A retention grace period cannot be negative. Use null to keep rows forever.");
        }

        if (AuditLogRetention is { } retention && retention < TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(AuditLogRetention),
                retention,
                "Audit logs are kept for at least one day when a retention is set.");
        }
    }
}
