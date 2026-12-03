namespace Atrium.ObjectMapping;

/// <summary>Maps one source instance to a destination instance using explicit, strongly typed code.</summary>
/// <typeparam name="TSource">The source type.</typeparam>
/// <typeparam name="TDestination">The destination type.</typeparam>
public interface IAtriumObjectMapper<in TSource, out TDestination>
    where TSource : notnull
    where TDestination : notnull
{
    /// <summary>Creates a destination from the source without validation or persistence side effects.</summary>
    /// <param name="source">The source instance.</param>
    /// <returns>The mapped destination instance.</returns>
    TDestination Map(TSource source);
}
