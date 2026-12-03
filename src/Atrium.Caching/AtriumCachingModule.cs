using Atrium.Modularity;

namespace Atrium.Caching;

/// <summary>
/// Declares the cache contract. The module deliberately registers no implementation.
/// </summary>
/// <remarks>
/// <para>
/// A cache choice is a deployment decision: one host shares state across nodes through Redis, another runs
/// single-process and wants no such dependency. Picking a default inside the framework would make the
/// multi-node case silently wrong (per-process caching looks identical until a role grant stops propagating),
/// so the host wires a provider and this module provides nothing.
/// </para>
/// <para>
/// When something in the graph needs <see cref="IAtriumCache"/> and the host registered no provider,
/// resolution fails at startup with the missing service named. That is the intended outcome: a loud
/// composition error beats a node-local cache that quietly disagrees with the other nodes.
/// </para>
/// </remarks>
public sealed class AtriumCachingModule : AtriumModule
{
    /// <inheritdoc />
    public override void ConfigureServices(AtriumModuleContext context)
    {
        // Contracts only: nothing to register, and no provider chosen on the host's behalf.
    }
}
