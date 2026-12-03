namespace Atrium.Validation;

/// <summary>A machine-readable validation error associated with an input member.</summary>
public sealed record AtriumValidationError
{
    /// <summary>The default code used for DataAnnotations validation failures.</summary>
    public const string DefaultCode = "Validation.Invalid";

    /// <summary>Creates a validation error.</summary>
    /// <param name="memberName">The member name, or an empty string for an object-level error.</param>
    /// <param name="code">A stable machine-readable error code.</param>
    /// <param name="message">A safe, user-facing message.</param>
    public AtriumValidationError(string memberName, string code, string message)
    {
        ArgumentNullException.ThrowIfNull(memberName);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        MemberName = memberName;
        Code = code;
        Message = message;
    }

    /// <summary>Gets the associated member name, or an empty string for object-level errors.</summary>
    public string MemberName { get; }

    /// <summary>Gets the stable machine-readable error code.</summary>
    public string Code { get; }

    /// <summary>Gets the safe, user-facing error message.</summary>
    public string Message { get; }
}
