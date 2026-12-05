namespace Atrium.AspNetCore.Scalar.DependencyInjection;

/// <summary>
/// Records which shared OpenAPI document was registered, so a second registration cannot replace the one
/// a host or an earlier module configured, and the pipeline maps the same document.
/// </summary>
/// <remarks>Internal: the convention scan only reads public types, so this never becomes a service.</remarks>
/// <param name="DocumentName">Name of the registered document.</param>
internal sealed class AtriumOpenApiAnchor(string DocumentName)
{
    /// <summary>Gets the name of the document that was registered.</summary>
    public string DocumentName { get; } = DocumentName;
}
