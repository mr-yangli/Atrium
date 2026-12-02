namespace Spark.AspNetCore.HttpApi;

/// <summary>Opts an application-service endpoint into Idempotency-Key replay handling.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class SparkIdempotentAttribute : Attribute;
