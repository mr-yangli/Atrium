using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.AspNetCore.Http;
using Spark.AspNetCore.MultiTenancy;
using Spark.AspNetCore.Security;
using Spark.Modularity;
using Spark.MultiTenancy;
using Spark.Security;
using Spark.Validation;

namespace Spark.AspNetCore;

[DependsOn(typeof(SparkValidationModule), typeof(SparkSecurityModule), typeof(SparkMultiTenancyModule))]
public sealed class SparkAspNetCoreModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.AddExceptionHandler<SparkExceptionHandler>();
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
