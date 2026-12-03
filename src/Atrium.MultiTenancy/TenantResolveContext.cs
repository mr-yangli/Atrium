using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Security;

namespace Atrium.MultiTenancy;

internal sealed record TenantResolveContext(IServiceProvider Services, CancellationToken CancellationToken)
    : ITenantResolveContext;
