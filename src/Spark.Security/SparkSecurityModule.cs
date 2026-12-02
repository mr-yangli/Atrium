using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Spark.Modularity;

namespace Spark.Security;

/// <summary>Registers provider-neutral security abstractions and the anonymous current-user default.</summary>
public sealed class SparkSecurityModule : SparkModule
{
    /// <inheritdoc />
    public override void ConfigureServices(SparkModuleContext context)
        => context.Services.TryAddSingleton<ICurrentUser, AnonymousCurrentUser>();
}

internal sealed class AnonymousCurrentUser : ICurrentUser
{
    public string? Id => null;

    public string? UserName => null;

    public bool IsAuthenticated => false;

    public IEnumerable<System.Security.Claims.Claim> Claims => [];

    public bool IsInRole(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return false;
    }

    public string? FindClaim(string claimType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return null;
    }

    public bool HasClaim(string claimType, string? value = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimType);
        return false;
    }
}
