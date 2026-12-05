using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Conventions;

/// <summary>
/// What the convention scan registered, kept so the host can log it at startup.
/// </summary>
/// <remarks>
/// Registration happens once during composition and never at run time, so the only cost of keeping the list
/// is that an unexpected hit is visible instead of being inferred from a failure much later.
/// </remarks>
public sealed class AtriumConventionReport
{
    readonly List<AtriumConventionRegistration> _registrations = [];

    /// <summary>Every service the scan added, in registration order.</summary>
    public IReadOnlyList<AtriumConventionRegistration> Registrations => _registrations;

    /// <summary>Assemblies the scan actually read.</summary>
    public IReadOnlyList<string> ScannedAssemblies { get; internal set; } = [];

    /// <summary>
    /// Records one registration. Public because an <see cref="IAtriumConventionExtension"/> derives further
    /// registrations from the scan result and those belong in the same list: the report is meant to be the whole
    /// picture of what composition produced, not only what the three rules matched.
    /// </summary>
    public void Add(AtriumConventionRegistration registration) => _registrations.Add(registration);
}

/// <summary>One convention-derived registration.</summary>
/// <param name="ServiceType">Contract or concrete type registered.</param>
/// <param name="ImplementationType">Discovered implementation.</param>
/// <param name="Lifetime">Lifetime the rule produced.</param>
/// <param name="Rule">Which rule matched: collection, name, or context.</param>
public readonly record struct AtriumConventionRegistration(
    Type ServiceType,
    Type ImplementationType,
    ServiceLifetime Lifetime,
    string Rule);
