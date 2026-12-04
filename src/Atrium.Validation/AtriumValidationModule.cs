using Atrium.Modularity;
using Atrium.Validation.DependencyInjection;

namespace Atrium.Validation;

/// <summary>Registers Atrium's validation contracts and default DataAnnotations validator.</summary>
public sealed class AtriumValidationModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
        => context.Services.AddAtriumValidation();
}
