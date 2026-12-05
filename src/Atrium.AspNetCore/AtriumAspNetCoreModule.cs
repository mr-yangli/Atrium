using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore.HttpApi;
using Atrium.AspNetCore.Idempotency;
using Atrium.AspNetCore.Security;
using Atrium.Modularity;

using Atrium.MultiTenancy;
using Atrium.Security;
using Atrium.Validation;

namespace Atrium.AspNetCore;

/// <summary>Composes the web layer. It references no cache or database provider, so using this package cannot pull an ORM or a Redis client into a web host.</summary>
/// <remarks>
/// <para>
/// The module also registers the pipeline switches (read from <c>Atrium:AspNetCore</c>) and the idempotency
/// defaults, so <c>UseAtriumPipeline()</c> needs nothing but this module in the graph. Middleware for the
/// optional packages arrives through their own <see cref="IAtriumPipelineContributor"/> implementations,
/// which the convention scan picks up.
/// </para>
/// <para>
/// Pipeline contributors are discovered by that scan; their precedence is the
/// <see cref="IAtriumPipelineContributor.Order"/> each one declares, so registration order never decides
/// where a middleware runs.
/// </para>
/// </remarks>
[DependsOn(typeof(AtriumValidationModule), typeof(AtriumSecurityModule), typeof(AtriumMultiTenancyModule))]
public sealed class AtriumAspNetCoreModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        context.Services.AddExceptionHandler<AtriumExceptionHandler>();
        context.Services.AddHttpContextAccessor();
        // The security module's ambient subject is the placeholder this module exists to improve on, while a
        // subject the host registered is the deployment's own decision and stays in place.
        context.Services.ReplaceFrameworkDefault(
            ServiceDescriptor.Scoped<ICurrentUser, HttpContextCurrentUser>());

        context.Bind<AtriumAspNetCoreOptions>();
        context.Bind<AtriumHttpApiOptions>();

        // Registered here rather than left to the host: the options are plain limits with safe defaults,
        // and the subject-based partition resolver means an idempotent endpoint works as soon as a store is
        // in the graph. A host that wants another partition replaces the resolver.
        if (context.Configuration is { } configuration)
        {
            context.Services.AddAtriumIdempotency(configuration);
        }
        else
        {
            context.Services.AddAtriumIdempotency();
        }
    }
}
