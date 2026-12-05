namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Names the application service and method behind a generated endpoint.
/// </summary>
/// <remarks>
/// Written into endpoint metadata by the generator, so anything that runs per request can attribute what it
/// observes to the method that did the work rather than to a route. The audit log uses it to name the action
/// row after the service, which is what makes a stored operation searchable by what happened rather than by
/// which URL happened to reach it.
/// </remarks>
/// <param name="ServiceType">The interface the endpoint was generated from.</param>
/// <param name="MethodName">The service method the endpoint invokes.</param>
public sealed class AtriumApplicationServiceMetadata(Type ServiceType, string MethodName)
{
    /// <summary>Gets the interface the endpoint was generated from.</summary>
    public Type ServiceType { get; } = ServiceType ?? throw new ArgumentNullException(nameof(ServiceType));

    /// <summary>Gets the service method the endpoint invokes.</summary>
    public string MethodName { get; } = MethodName ?? throw new ArgumentNullException(nameof(MethodName));

    /// <summary>Gets the service name recorded on audit rows: the contract's full type name.</summary>
    public string ServiceName => ServiceType.FullName ?? ServiceType.Name;
}
