namespace Spark.Validation;

/// <summary>Runs registered validators sequentially and aggregates their errors.</summary>
/// <typeparam name="T">The type of input to validate.</typeparam>
public sealed class SparkValidationService<T> : ISparkValidationService<T>
    where T : notnull
{
    private readonly ISparkValidator<T>[] validators;

    /// <summary>Creates a validation service using the validators registered for <typeparamref name="T"/>.</summary>
    /// <param name="validators">The validators to run in registration order.</param>
    public SparkValidationService(IEnumerable<ISparkValidator<T>> validators)
    {
        ArgumentNullException.ThrowIfNull(validators);
        this.validators = validators.ToArray();

        if (this.validators.Any(static validator => validator is null))
        {
            throw new ArgumentException("Validators cannot contain null values.", nameof(validators));
        }
    }

    /// <inheritdoc />
    public async ValueTask ValidateAsync(T instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        List<SparkValidationError>? errors = null;
        foreach (var validator in validators)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var validationErrors = await validator
                .ValidateAsync(instance, cancellationToken)
                .ConfigureAwait(false);

            if (validationErrors is null)
            {
                throw new InvalidOperationException(
                    $"Validator '{validator.GetType()}' returned a null error collection.");
            }

            foreach (var error in validationErrors)
            {
                if (error is null)
                {
                    throw new InvalidOperationException(
                        $"Validator '{validator.GetType()}' returned a null validation error.");
                }

                (errors ??= []).Add(error);
            }
        }

        if (errors is not null)
        {
            throw new SparkValidationException(errors);
        }
    }
}
