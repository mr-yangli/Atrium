namespace Atrium.QuickSql;

/// <summary>
/// Proof that this instance may run one pass of a named periodic job.
/// </summary>
/// <param name="Name">What the pass guards, as it was acquired.</param>
/// <param name="Owner">The token chosen at acquisition; a release carrying a stale token frees nothing.</param>
public sealed record AtriumRetentionPermit(string Name, string Owner);
