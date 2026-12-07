using Microsoft.Extensions.DependencyInjection;
using Motte.Conventions;

namespace Motte.Settings;

/// <summary>
/// Declares the settings a module owns. Implementations are discovered by the convention scan, so adding a
/// settings module to a host needs no registration line.
/// </summary>
[MotteCollectionContract(ServiceLifetime.Singleton)]
public interface IMotteSettingDefinitionProvider
{
    /// <summary>Adds definitions to the shared context.</summary>
    void Configure(MotteSettingDefinitionContext context);
}
