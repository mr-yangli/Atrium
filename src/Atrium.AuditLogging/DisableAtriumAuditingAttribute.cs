namespace Atrium.AuditLogging;

/// <summary>
/// Excludes the marked type, method, parameter, or property from audit capture.
/// </summary>
/// <remarks>
/// On a parameter or property the name is still recorded and only the value becomes null, so a reviewer can
/// see that the field existed. On a type or method the whole operation is skipped, mirroring ABP.
/// </remarks>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method
    | AttributeTargets.Property | AttributeTargets.Parameter,
    Inherited = true)]
public sealed class DisableAtriumAuditingAttribute : Attribute;
