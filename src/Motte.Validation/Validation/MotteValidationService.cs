namespace Motte.Validation;

/// <summary>Runs registered validators sequentially and aggregates their errors.</summary>
/// <typeparam name="T">The type of input to validate.</typeparam>
public sealed class MotteValidationService<T> : IMotteValidationService<T>
    where T : notnull
{
    private readonly IMotteValidator<T>[] validators;

    /// <summary>
    /// Creates a validation service from the container, collecting the validators that apply to
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <param name="services">The request scope's provider.</param>
    public MotteValidationService(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        this.validators = Collect(services);
    }

    /// <summary>
    /// The validators that apply to this type: those registered for the type itself, then those registered
    /// for a base type or an interface it implements.
    /// </summary>
    /// <remarks>
    /// <see cref="IMotteValidator{T}"/> is contravariant, so a validator written for a base contract is
    /// meant to run for every derived model — but the container knows nothing of variance and returns only
    /// what was registered under this exact closed type. Without this walk a shared
    /// <c>IMotteValidator&lt;RequestBase&gt;</c> silently validates nothing for the requests that inherit it,
    /// which is the worse direction to fail in: the check exists, is registered, and never runs.
    /// </remarks>
    static IMotteValidator<T>[] Collect(IServiceProvider services)
    {
        List<IMotteValidator<T>> collected = [];
        foreach (var type in Ancestry(typeof(T)))
        {
            var contract = typeof(IMotteValidator<>).MakeGenericType(type);
            if (services.GetService(typeof(IEnumerable<>).MakeGenericType(contract))
                is not System.Collections.IEnumerable registered)
            {
                continue;
            }

            foreach (var service in registered)
            {
                if (service is IMotteValidator<T> validator)
                {
                    collected.Add(validator);
                }
            }
        }

        // The same instance can apply through two ancestors; running it twice would report the same error
        // twice, which reads as two problems to whoever receives the response.
        var seen = new HashSet<IMotteValidator<T>>(ReferenceEqualityComparer.Instance);
        var distinct = new List<IMotteValidator<T>>(collected.Count);
        foreach (var validator in collected)
        {
            if (seen.Add(validator))
            {
                distinct.Add(validator);
            }
        }

        return [.. distinct];
    }

    static IEnumerable<Type> Ancestry(Type type)
    {
        yield return type;
        for (var baseType = type.BaseType; baseType is not null && baseType != typeof(object); baseType = baseType.BaseType)
        {
            yield return baseType;
        }

        foreach (var contract in type.GetInterfaces())
        {
            yield return contract;
        }
    }

    /// <inheritdoc />
    public async ValueTask ValidateAsync(T instance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        cancellationToken.ThrowIfCancellationRequested();

        List<MotteValidationError>? errors = null;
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
            throw new MotteValidationException(errors);
        }
    }
}
