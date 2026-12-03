namespace Atrium.MultiTenancy;

/// <summary>Exposes the tenant resolution facts recorded for the current scope.</summary>
public interface ITenantResolutionContext
{
    /// <summary>Gets the recorded resolution, or <see langword="null"/> before resolution runs.</summary>
    TenantResolution? Resolution { get; }
}
