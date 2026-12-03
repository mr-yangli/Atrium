namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Marks an application-service endpoint as requiring encrypted JSON request and response payloads.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
public sealed class AtriumPayloadProtectionAttribute : Attribute;
