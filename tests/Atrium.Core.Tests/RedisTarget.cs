using QuickRedis;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Shared probe for tests that need a live Redis target.
/// </summary>
/// <remarks>
/// An unavailable server reports as skipped rather than passing without having checked anything. The
/// default target is database 13 on the local server, which keeps these tests out of the QuickRedis and
/// QuickSql test databases; override with <c>ATRIUM_REDIS_CONNECTION</c>.
/// </remarks>
static class RedisTarget
{
    static readonly Lazy<Task<bool>> Available = new(() => ProbeAsync());

    internal static string ConnectionString
        => Environment.GetEnvironmentVariable("ATRIUM_REDIS_CONNECTION")
            ?? "127.0.0.1:6379,defaultDatabase=13";

    internal static async Task SkipUnlessAvailableAsync()
        => Assert.SkipUnless(await Probe.Value, "Redis 靶不可用，跳过共享缓存实测。");

    internal static IRedisClient Connect() => QuickRedisClient.Standalone(ConnectionString);

    static Lazy<Task<bool>> Probe => Available;

    static async Task<bool> ProbeAsync()
    {
        try
        {
            await using var client = Connect();

            // A dead port must not stall a run, so the probe is bounded rather than left to timeouts.
            return await client.PingAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception exception) when (exception is TimeoutException or System.Net.Sockets.SocketException
            or OperationCanceledException or InvalidOperationException)
        {
            return false;
        }
    }
}
