namespace Atrium.Validation;

/// <summary>Runs all registered validators for a specific input type.</summary>
/// <typeparam name="T">The type of input to validate.</typeparam>
public interface IAtriumValidationService<T>
    where T : notnull
{
    /// <summary>Validates an instance and throws one exception containing all validation errors.</summary>
    /// <param name="instance">The input instance to validate.</param>
    /// <param name="cancellationToken">A token used to cancel asynchronous validators.</param>
    /// <returns>A task that completes when validation succeeds.</returns>
    /// <exception cref="AtriumValidationException">Validation errors were found.</exception>
    ValueTask ValidateAsync(T instance, CancellationToken cancellationToken = default);
}
