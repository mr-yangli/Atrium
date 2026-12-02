namespace Spark.Modularity;

public sealed class SparkModuleException : Exception
{
    public SparkModuleException(string message)
        : base(message)
    {
    }

    public SparkModuleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
