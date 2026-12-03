namespace Atrium.Modularity;

public sealed class AtriumModuleException : Exception
{
    public AtriumModuleException(string message)
        : base(message)
    {
    }

    public AtriumModuleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
