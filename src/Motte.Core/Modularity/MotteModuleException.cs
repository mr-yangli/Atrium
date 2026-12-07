namespace Motte.Modularity;

/// <summary>Thrown when the module graph cannot be built, or a module fails during composition.</summary>
public sealed class MotteModuleException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public MotteModuleException(string message)
        : base(message)
    {
    }

    /// <inheritdoc />
    public MotteModuleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
