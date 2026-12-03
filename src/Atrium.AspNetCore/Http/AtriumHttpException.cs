namespace Atrium.AspNetCore.Http;

/// <summary>An application exception with an explicit, safe HTTP error mapping.</summary>
public sealed class AtriumHttpException : Exception
{
    /// <summary>Creates an exception whose status and public message are safe to return to the caller.</summary>
    /// <param name="statusCode">An HTTP client or server error status from 400 through 599.</param>
    /// <param name="code">A stable machine-readable error code.</param>
    /// <param name="publicMessage">A safe message intended for the API caller.</param>
    public AtriumHttpException(int statusCode, string code, string publicMessage)
        : base(publicMessage)
    {
        if (statusCode is < 400 or > 599)
        {
            throw new ArgumentOutOfRangeException(
                nameof(statusCode),
                statusCode,
                "AtriumHttpException requires an HTTP error status between 400 and 599.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicMessage);
        StatusCode = statusCode;
        Code = code;
        PublicMessage = publicMessage;
    }

    /// <summary>Gets the HTTP status code to return.</summary>
    public int StatusCode { get; }

    /// <summary>Gets the stable machine-readable error code.</summary>
    public string Code { get; }

    /// <summary>Gets the message safe to return to the API caller.</summary>
    public string PublicMessage { get; }
}
