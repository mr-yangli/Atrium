using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.AspNetCore.Http;
using Spark.AspNetCore.Security;
using Spark.Modularity;
using Spark.Security;
using Spark.Validation;

namespace Spark.AspNetCore;

[DependsOn(typeof(SparkValidationModule), typeof(SparkSecurityModule))]
public sealed class SparkAspNetCoreModule : SparkModule
{
    public override void ConfigureServices(SparkModuleContext context)
    {
        context.Services.AddExceptionHandler<SparkExceptionHandler>();
        context.Services.AddHttpContextAccessor();
        context.Services.Replace(
            ServiceDescriptor.Scoped<ICurrentUser, HttpContextCurrentUser>());
    }
}
