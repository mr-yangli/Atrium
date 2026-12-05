using System.ComponentModel.DataAnnotations;

namespace Atrium.Validation;

/// <summary>
/// Validates one bound value against the DataAnnotations declared on the parameter that carried it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Validator.TryValidateObject(object, ValidationContext, ICollection{ValidationResult}?, bool)"/>
/// reflects the properties of the value's own type, which for an <c>int</c>, a <c>string</c>, or an
/// <c>enum</c> means: nothing. So <c>[Range(1, 100)] [FromQuery] int skip</c> on an application service
/// method was accepted by the compiler and enforced by nobody — the worst place for a validation attribute to
/// sit, because it reads as a guarantee.
/// </para>
/// <para>
/// The endpoint generator is the only component that still knows what was declared on the parameter, so it
/// passes the attribute instances here. The error shape matches the object path exactly, so a client sees one
/// <c>ValidationFailed</c> envelope with member paths rather than two competing formats.
/// </para>
/// </remarks>
public static class AtriumValueValidator
{
    /// <summary>
    /// Runs the declared attributes over <paramref name="value"/> and throws
    /// <see cref="AtriumValidationException"/> when one of them refuses it.
    /// </summary>
    /// <param name="value">The bound value, which may be <see langword="null"/> when the parameter was optional.</param>
    /// <param name="attributes">The attributes declared on the parameter, in declaration order.</param>
    /// <param name="parameterName">Member path reported for a failure.</param>
    /// <param name="cancellationToken">Cancels before the checks run.</param>
    public static ValueTask ValidateAsync(
        object? value,
        IReadOnlyList<ValidationAttribute> attributes,
        string parameterName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parameterName);
        ArgumentNullException.ThrowIfNull(attributes);
        if (attributes.Count == 0)
        {
            return ValueTask.CompletedTask;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // ValidationContext requires a non-null instance even though a scalar has nothing to be a member of.
        // The parameter name stands in: attributes key their own results off MemberName and DisplayName, and
        // a RequiredAttribute still fails a null value, which is the case that would otherwise be skipped.
        var context = new ValidationContext(instance: value ?? parameterName)
        {
            MemberName = parameterName,
            DisplayName = parameterName,
        };

        List<ValidationResult> results = [];
        if (Validator.TryValidateValue(value!, context, results, attributes))
        {
            return ValueTask.CompletedTask;
        }

        List<AtriumValidationError> errors = [];
        foreach (var result in results)
        {
            var message = result.ErrorMessage ?? "The value is invalid.";
            var memberNames = result.MemberNames
                .Where(static name => !string.IsNullOrWhiteSpace(name))
                .ToArray();

            if (memberNames.Length == 0)
            {
                errors.Add(new AtriumValidationError(parameterName, AtriumValidationError.DefaultCode, message));
                continue;
            }

            foreach (var memberName in memberNames)
            {
                errors.Add(new AtriumValidationError(memberName, AtriumValidationError.DefaultCode, message));
            }
        }

        throw new AtriumValidationException(errors);
    }
}
