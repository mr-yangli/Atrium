namespace Atrium.AspNetCore.HttpApi;

/// <summary>Provides the OpenAPI tag and summary for a generated application-service endpoint.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AtriumApiOperationAttribute(string tag, string summary) : Attribute
{
    /// <summary>Gets the OpenAPI tag used to group this operation.</summary>
    public string Tag { get; } = tag;

    /// <summary>Gets the short summary shown for this operation.</summary>
    public string Summary { get; } = summary;

    /// <summary>Gets or sets the optional detailed description shown for this operation.</summary>
    public string? Description { get; set; }
}
