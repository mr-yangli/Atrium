namespace Atrium.Validation;

/// <summary>Represents one or more expected input validation failures.</summary>
public sealed class AtriumValidationException : Exception
{
    /// <summary>The stable HTTP/API error code for validation failures.</summary>
    public const string ErrorCode = "ValidationFailed";

    /// <summary>The generic public message returned with validation errors.</summary>
    public const string PublicMessage = "One or more validation errors occurred.";

    /// <summary>Creates a validation exception containing an immutable snapshot of errors.</summary>
    /// <param name="errors">The validation errors; the collection must not be empty.</param>
    public AtriumValidationException(IEnumerable<AtriumValidationError> errors)
        : base(PublicMessage)
    {
        ArgumentNullException.ThrowIfNull(errors);

        var errorArray = errors.ToArray();
        if (errorArray.Length == 0)
        {
            throw new ArgumentException("At least one validation error is required.", nameof(errors));
        }

        if (errorArray.Any(static error => error is null))
        {
            throw new ArgumentException("Validation errors cannot contain null values.", nameof(errors));
        }

        Errors = Array.AsReadOnly(errorArray);
    }

    /// <summary>Gets the validation errors captured when the exception was created.</summary>
    public IReadOnlyList<AtriumValidationError> Errors { get; }
}
