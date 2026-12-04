namespace Atrium.Modularity;

/// <summary>Thrown when the module graph cannot be built, or a module fails during composition.</summary>
public sealed class AtriumModuleException : Exception
{
    /// <summary>Creates the exception with a message.</summary>
    public AtriumModuleException(string message)
        : base(message)
    {
    }

    /// <inheritdoc />
    public AtriumModuleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
