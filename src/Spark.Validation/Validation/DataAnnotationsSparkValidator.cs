using System.ComponentModel.DataAnnotations;

namespace Spark.Validation;

/// <summary>
/// Validates an object's DataAnnotations attributes without recursively traversing nested objects.
/// </summary>
/// <typeparam name="T">The type of object to validate.</typeparam>
public sealed class DataAnnotationsSparkValidator<T> : ISparkValidator<T>
    where T : notnull
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SparkValidationError>> ValidateAsync(
        T instance,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        var results = new List<ValidationResult>();
        var isValid = Validator.TryValidateObject(
            instance,
            new ValidationContext(instance),
            results,
            validateAllProperties: true);

        if (isValid)
        {
            return ValueTask.FromResult<IReadOnlyList<SparkValidationError>>(
                Array.Empty<SparkValidationError>());
        }

        var errors = new List<SparkValidationError>(results.Count);
        foreach (var result in results)
        {
            var message = result.ErrorMessage ?? "The value is invalid.";
            var hasMember = false;

            foreach (var memberName in result.MemberNames)
            {
                errors.Add(new SparkValidationError(
                    memberName,
                    SparkValidationError.DefaultCode,
                    message));
                hasMember = true;
            }

            if (!hasMember)
            {
                errors.Add(new SparkValidationError(
                    string.Empty,
                    SparkValidationError.DefaultCode,
                    message));
            }
        }

        return ValueTask.FromResult<IReadOnlyList<SparkValidationError>>(errors.ToArray());
    }
}
