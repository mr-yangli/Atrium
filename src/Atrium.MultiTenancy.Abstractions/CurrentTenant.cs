namespace Atrium.MultiTenancy;

/// <summary>Ambient tenant holder backed by an execution-flow local.</summary>
internal sealed class CurrentTenant : ICurrentTenant
{
    static readonly AsyncLocal<TenantInfo?> FlowTenant = new();

    public TenantInfo? Tenant => FlowTenant.Value;

    public bool IsAvailable => FlowTenant.Value is not null;

    public long? Id => FlowTenant.Value?.Id;

    public string? Key => FlowTenant.Value?.Key;

    public string? Name => FlowTenant.Value?.Name;

    public IDisposable Change(TenantInfo? tenant) => Set(tenant);

    public IDisposable Change(long? tenantId, string? key = null, string? name = null)
        => Set(tenantId is null
            ? null
            : new TenantInfo(tenantId.Value, key ?? string.Empty, name ?? string.Empty));

    static IDisposable Set(TenantInfo? tenant)
    {
        var previous = FlowTenant.Value;
        if (ReferenceEquals(previous, tenant))
        {
            return NullScope.Instance;
        }

        FlowTenant.Value = tenant;
        return new ChangeScope(previous);
    }

    sealed class ChangeScope : IDisposable
    {
        readonly TenantInfo? _previous;
        int _restored;

        public ChangeScope(TenantInfo? previous) => _previous = previous;

        public void Dispose()
        {
            // A second dispose must not clear the tenant again; only the first restore is authoritative.
            if (Interlocked.Exchange(ref _restored, 1) != 0)
            {
                return;
            }

            FlowTenant.Value = _previous;
        }
    }

    sealed class NullScope : IDisposable
    {
        public static readonly NullScope Instance = new();

        public void Dispose()
        {
        }
    }
}
