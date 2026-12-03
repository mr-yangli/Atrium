namespace Atrium.AspNetCore.HttpApi;

/// <summary>Applies a named ASP.NET Core rate-limit policy to an application-service endpoint.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AtriumRateLimitAttribute : Attribute
{
    /// <summary>Creates endpoint metadata for the named policy.</summary>
    /// <param name="policyName">The policy registered with Atrium rate-limiting services.</param>
    public AtriumRateLimitAttribute(string policyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        PolicyName = policyName;
    }

    /// <summary>Gets the registered rate-limit policy name.</summary>
    public string PolicyName { get; }
}
