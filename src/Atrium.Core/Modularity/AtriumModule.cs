namespace Atrium.Modularity;

/// <summary>
/// Base class for an Atrium module: a unit of composition with its own registration and lifecycle hooks.
/// </summary>
/// <remarks>
/// <para>
/// A module is not a plugin boundary and not a project reference — it is the thing that decides what order
/// services are wired in. The graph is built from <see cref="DependsOnAttribute"/>, and each phase below runs
/// for <em>every</em> module in dependency order before the next phase begins, so a module can rely on the
/// services of its dependencies existing by the time its own hook runs.
/// </para>
/// <para>
/// Modules should register nothing by hand that the convention scan can infer (§3.4 of
/// <c>docs/architecture.md</c>): repositories, contributors, handlers, typed contexts and <c>I</c>-prefixed
/// service pairs are discovered. What belongs here is options binding and validation, cross-cutting wiring,
/// and the deliberate exceptions the conventions cannot express.
/// </para>
/// </remarks>
public abstract class AtriumModule
{
    /// <summary>
    /// Runs before any module's <see cref="ConfigureServices"/>, across the whole graph.
    /// </summary>
    /// <remarks>
    /// The only place a module may pre-set options another module will later bind, or flag that a feature is
    /// unwanted before that feature registers itself. Keep it empty otherwise: the phase exists to make
    /// ordering explicit, not to be a second configuration pass.
    /// </remarks>
    /// <param name="context">Composition context carrying the service collection.</param>
    public virtual void PreConfigureServices(AtriumModuleContext context)
    {
    }

    /// <summary>
    /// Registers this module's services and options. The phase a module is normally defined by.
    /// </summary>
    /// <remarks>
    /// Dependencies are already configured when this runs, so resolving another module's registration order
    /// by hand is a smell: rely on <see cref="DependsOnAttribute"/> instead. Validation added here with
    /// <c>ValidateOnStart</c> surfaces at startup rather than on first use.
    /// </remarks>
    /// <param name="context">Composition context carrying the service collection.</param>
    public virtual void ConfigureServices(AtriumModuleContext context)
    {
    }

    /// <summary>
    /// Runs after every module's <see cref="ConfigureServices"/> has completed.
    /// </summary>
    /// <remarks>
    /// Use for defaults that must lose a <c>TryAdd</c> race to a real implementation: a fallback registered
    /// here cannot displace anything a module wired during configuration.
    /// </remarks>
    /// <param name="context">Composition context carrying the service collection.</param>
    public virtual void PostConfigureServices(AtriumModuleContext context)
    {
    }

    /// <summary>
    /// Runs after the provider is built and before <see cref="OnApplicationInitializationAsync"/>.
    /// </summary>
    /// <remarks>
    /// For work that other modules' initialization must already see, such as warming a definition catalog.
    /// </remarks>
    /// <param name="context">Runtime context exposing the built service provider.</param>
    /// <param name="cancellationToken">Cancelled when the host is stopping.</param>
    public virtual ValueTask OnPreApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// The module's own startup work: composition roots, readiness checks, and anything that must fail the
    /// host rather than the first request.
    /// </summary>
    /// <param name="context">Runtime context exposing the built service provider.</param>
    /// <param name="cancellationToken">Cancelled when the host is stopping.</param>
    public virtual ValueTask OnApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Runs after every module's initialization, for work that needs the whole application to be up.
    /// </summary>
    /// <param name="context">Runtime context exposing the built service provider.</param>
    /// <param name="cancellationToken">Cancelled when the host is stopping.</param>
    public virtual ValueTask OnPostApplicationInitializationAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// Releases module resources on shutdown. Modules are shut down in reverse dependency order, so a
    /// dependency outlives the modules that depended on it.
    /// </summary>
    /// <param name="context">Runtime context exposing the built service provider.</param>
    /// <param name="cancellationToken">Cancelled when the shutdown window is exceeded.</param>
    public virtual ValueTask OnApplicationShutdownAsync(
        AtriumApplicationContext context,
        CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
