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

/// <summary>Composes the web layer. It references no cache or database provider, so using this package cannot pull an ORM or a Redis client into a web host.</summary>
[DependsOn(typeof(AtriumValidationModule), typeof(AtriumSecurityModule), typeof(AtriumMultiTenancyModule))]
public sealed class AtriumAspNetCoreModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.AddExceptionHandler<AtriumExceptionHandler>();
        context.Services.AddHttpContextAccessor();
        context.Services.Replace(
            ServiceDescriptor.Scoped<ICurrentUser, HttpContextCurrentUser>());

        // Tenant resolve contributors are discovered by the convention scan; their precedence is declared on
        // the classes themselves, because registration order is resolution priority there.
    }
}
