using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Atrium.AspNetCore;

/// <summary>
/// Adds one piece of the request pipeline, in its documented position.
/// </summary>
/// <remarks>
/// <para>
/// This is how a package that carries middleware says so without making the host remember it: the package
/// ships a contributor, the convention scan finds it, and <c>UseAtriumPipeline()</c> runs every
/// contributor in <see cref="Order"/>. The knowledge of "when does this middleware apply" therefore stays
/// with the package that owns the middleware, which is the only place that knows the answer.
/// </para>
/// <para>
/// A contributor decides whether it applies by asking the context what the host registered. Returning
/// without touching <see cref="AtriumPipelineContext.Application"/> is how it declines.
/// </para>
/// </remarks>
[Atrium.Conventions.AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IAtriumPipelineContributor
{
    /// <summary>
    /// Position in the pipeline relative to the values in <see cref="AtriumPipelineOrder"/>. Lower runs
    /// first, which means it wraps everything that follows.
    /// </summary>
    int Order { get; }

    /// <summary>Adds this contributor's middleware to the pipeline.</summary>
    /// <param name="context">The pipeline being built.</param>
    void Configure(AtriumPipelineContext context);
}
