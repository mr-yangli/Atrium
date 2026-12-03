using System.Reflection;

namespace Atrium.Conventions;

/// <summary>Controls which assemblies the conventions may look at.</summary>
/// <remarks>
/// The scan set, not the rule set, is the host's lever. A plugin host that composes modules from assemblies
/// outside the root module's reference closure adds them here; a host that wants none of this turns the scan
/// off and registers explicitly, which stays supported because an explicit registration always wins.
/// </remarks>
public sealed class AtriumConventionDiscovery
{
    /// <summary>Set to false to register nothing by convention.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Replaces the computed assembly set instead of extending it.</summary>
    public IList<Assembly>? Assemblies { get; set; }

    /// <summary>Extra assemblies to scan, appended to the computed set.</summary>
    public List<Assembly> AdditionalAssemblies { get; } = [];
}
