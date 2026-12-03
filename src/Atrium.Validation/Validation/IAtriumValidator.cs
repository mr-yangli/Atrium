namespace Atrium.Validation;

/// <summary>Validates an input instance and returns its structured errors.</summary>
/// <typeparam name="T">The type of input to validate.</typeparam>
public interface IAtriumValidator<in T>
    where T : notnull
{
    /// <summary>Validates an instance without throwing for ordinary validation failures.</summary>
    /// <param name="instance">The input instance to validate.</param>
    /// <param name="cancellationToken">A token used to cancel validation.</param>
    /// <returns>The validation errors, or an empty list when the instance is valid.</returns>
    ValueTask<IReadOnlyList<AtriumValidationError>> ValidateAsync(
        T instance,
        CancellationToken cancellationToken = default);
}
