using QuickRedis;
using Xunit;
using Xunit.Sdk;

namespace Spark.Core.Tests;

/// <summary>
/// Facts that need a live Redis target. The target is optional on a developer machine, so an unavailable
/// server reports as skipped rather than passing without having checked anything.
/// </summary>
/// <remarks>
/// Connection string comes from <c>SPARK_REDIS_CONNECTION</c>, defaulting to database 13 on the local
/// server so these tests cannot collide with another project's test database.
/// </remarks>
public sealed class RedisFactAttribute : FactAttribute
{
    static readonly Lazy<string?> Probe = new(Detect);

    public RedisFactAttribute()
    {
        if (Probe.Value is { } reason)
        {
            Skip = reason;
        }
    }

    internal static string ConnectionString
        => Environment.GetEnvironmentVariable("SPARK_REDIS_CONNECTION")
            ?? "127.0.0.1:6379,defaultDatabase=13";

    static string? Detect()
    {
        try
        {
            using var client = QuickRedisClient.Standalone(ConnectionString);

            // The attribute constructor is synchronous, so the probe is bounded instead of hanging a run.
            if (!client.PingAsync().AsTask().Wait(TimeSpan.FromSeconds(3)))
            {
                return "Redis 靶在 3 秒内未应答，跳过共享缓存实测。";
            }

            return null;
        }
        catch (Exception exception) when (exception is not XunitException)
        {
            return $"Redis 靶不可用（{exception.GetType().Name}），跳过共享缓存实测。";
        }
    }
}
