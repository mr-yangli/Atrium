namespace Atrium.Results;

/// <summary>A stable machine-readable code plus a message that is safe to show a caller.</summary>
public sealed record AtriumError
{
    /// <summary>Creates an error.</summary>
    public AtriumError(string code, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        Code = code;
        Message = message;
    }

    /// <summary>Stable identifier for clients to branch on. Changing it is a breaking change; changing the message is not.</summary>
    public string Code { get; }

    /// <summary>Human-readable text. It must not leak stack traces, credentials, connection strings, or internal identifiers.</summary>
    public string Message { get; }
}
