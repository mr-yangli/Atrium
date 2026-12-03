using Microsoft.Extensions.DependencyInjection;
using Atrium.Conventions;

namespace Atrium.Settings;

/// <summary>
/// Declares the settings a module owns. Implementations are discovered by the convention scan, so adding a
/// settings module to a host needs no registration line.
/// </summary>
[AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IAtriumSettingDefinitionProvider
{
    /// <summary>Adds definitions to the shared context.</summary>
    void Configure(AtriumSettingDefinitionContext context);
}
