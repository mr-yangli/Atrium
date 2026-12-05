using Microsoft.Extensions.DependencyInjection;

namespace Atrium.Conventions;

/// <summary>
/// A contribution that runs once the convention scan has finished describing what it registered.
/// </summary>
/// <remarks>
/// <para>
/// Some registrations can only be derived from the scan's own result: a persistence package knows which
/// contracts to publish for an entity only after it knows which sessions declared that entity. Without this
/// hook the alternative is a name-based guess inside the scanner, which would put storage knowledge into the
/// neutral layer that every module depends on.
/// </para>
/// <para>
/// An extension runs while the collection is still being built, so it may add descriptors — but it must not
/// need any service itself, which is why the scanner constructs it directly and a constructor dependency is a
/// composition error rather than a surprise at first resolution.
/// </para>
/// </remarks>
[AtriumCollectionContract(ServiceLifetime.Singleton)]
public interface IAtriumConventionExtension
{
    /// <summary>
    /// Called after the scan has registered everything it found.
    /// </summary>
    /// <param name="services">
    /// The same collection the scan wrote into. Additions here are reported alongside the scan's own entries,
    /// because the point of the report is that a deployment can read what it actually got.
    /// </param>
    /// <param name="report">What the scan registered; an extension reads it and adds its own entries, so a deployment can still see the whole picture in one place.</param>
    void AfterScan(
        IServiceCollection services,
        AtriumConventionReport report);
}
