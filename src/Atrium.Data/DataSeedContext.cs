namespace Atrium.Data;

/// <summary>Context handed to a data seed contributor.</summary>
/// <param name="Services">Scope services, with the system principal and target tenant already set.</param>
/// <param name="TenantId">Target tenant identifier, or <see langword="null"/> for the host scope.</param>
public readonly record struct DataSeedContext(IServiceProvider Services, long? TenantId);
