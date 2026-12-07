using Motte.Modularity;
using Motte.Validation.DependencyInjection;

namespace Motte.Validation;

/// <summary>Registers Motte's validation contracts and default DataAnnotations validator.</summary>
public sealed class MotteValidationModule : MotteModule
{
    /// <inheritdoc />
    public override void ConfigureServices(MotteModuleContext context)
        => context.Services.AddMotteValidation();
}
