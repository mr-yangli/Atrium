using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.MultiTenancy;
using Atrium.AspNetCore.Security;
using Atrium.Modularity;
using Atrium.MultiTenancy;
using Atrium.Security;
using Atrium.Validation;

namespace Atrium.AspNetCore;

[DependsOn(typeof(AtriumValidationModule), typeof(AtriumSecurityModule), typeof(AtriumMultiTenancyModule))]
public sealed class AtriumAspNetCoreModule : AtriumModule
{
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.AddExceptionHandler<AtriumExceptionHandler>();
        context.Services.AddHttpContextAccessor();
        context.Services.Replace(
            ServiceDescriptor.Scoped<ICurrentUser, HttpContextCurrentUser>());

        // Registration order is resolution priority: a trusted host mapping outranks client input.
        context.Services.TryAddEnumerable(
            ServiceDescriptor.Scoped<ITenantResolveContributor, TenantDomainResolveContributor>());
        context.Services.TryAddEnumerable(
            ServiceDescriptor.Scoped<ITenantResolveContributor, TenantRequestValueResolveContributor>());
    }
}
