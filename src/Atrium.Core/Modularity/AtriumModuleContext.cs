using Atrium.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atrium.Modularity;

/// <summary>Context handed to a module's configuration hooks.</summary>
public sealed class AtriumModuleContext
{
    /// <summary>Creates a context over the host's service collection and configuration.</summary>
    /// <param name="services">Service collection modules register into.</param>
    /// <param name="startupModuleType">Root module of the graph being configured.</param>
    /// <param name="configuration">
    /// Host configuration, or <see langword="null"/> when the application was composed without one. A module
    /// that receives null still registers its options; only the configuration binding is skipped.
    /// </param>
    public AtriumModuleContext(
        IServiceCollection services,
        Type startupModuleType,
        IConfiguration? configuration = null)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        StartupModuleType = startupModuleType ?? throw new ArgumentNullException(nameof(startupModuleType));
        Configuration = configuration;
    }

    /// <summary>Service collection the module registers into.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Root module of the graph being configured.</summary>
    public Type StartupModuleType { get; }

    /// <summary>
    /// Host configuration, so a module can bind its own options instead of asking the host to do it.
    /// </summary>
    /// <remarks>
    /// Null only when <c>AddAtriumApplication</c> was called without a configuration, which keeps a bare
    /// service collection (tools, tests) composable: nothing here reads a missing configuration.
    /// </remarks>
    public IConfiguration? Configuration { get; }

    /// <summary>
    /// Registers <typeparamref name="TOptions"/> and binds it from the module's configuration section.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The section is derived from the type name: <c>AtriumJwtOptions</c> reads <c>Atrium:Jwt</c>, and a name
    /// without the <c>Atrium</c> prefix drops only the <c>Options</c> suffix. An explicit
    /// <paramref name="sectionName"/> replaces both rules, for a module whose options sit beside other data
    /// under one section.
    /// </para>
    /// <para>
    /// Binding here rather than in the host is what keeps a module configurable without the host knowing the
    /// option type. Code configuration registered afterwards still wins, because <c>Configure</c> callbacks
    /// run after the binder.
    /// </para>
    /// </remarks>
    /// <typeparam name="TOptions">Options type the module owns.</typeparam>
    /// <param name="sectionName">Configuration section override.</param>
    /// <returns>The builder, so validation can be chained onto the same registration.</returns>
    public OptionsBuilder<TOptions> Bind<TOptions>(string? sectionName = null)
        where TOptions : class
    {
        var builder = Services.AddOptions<TOptions>();
        if (Configuration is not null)
        {
            builder.Bind(Configuration.GetSection(
                sectionName ?? AtriumOptionsServiceCollectionExtensions.InferSectionName(typeof(TOptions))));
        }

        return builder;
    }
}
