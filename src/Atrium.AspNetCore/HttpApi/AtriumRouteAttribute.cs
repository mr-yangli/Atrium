namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Declares the HTTP method and route template for a generated application-service endpoint.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AtriumRouteAttribute(string httpMethod, string template) : Attribute
{
    /// <summary>
    /// Gets the HTTP method used to map the endpoint.
    /// </summary>
    public string HttpMethod { get; } = httpMethod;

    /// <summary>
    /// Gets the ASP.NET Core route template used to map the endpoint.
    /// </summary>
    public string Template { get; } = template;
}
