namespace Motte.MultiTenancy;

internal sealed record TenantResolveContext(IServiceProvider Services, CancellationToken CancellationToken)
    : ITenantResolveContext;
