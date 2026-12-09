namespace Motte.AuditLogging;

/// <summary>
/// Excludes the marked type, method, parameter, or property from audit capture.
/// </summary>
/// <remarks>
/// On a parameter or property the name is still recorded and only the value becomes null, so a reviewer can
/// see that the field existed. On a type or method the whole operation is skipped, mirroring ABP.
/// <para>
/// Interfaces are a target because that is where an application service declares its routes: a generated
/// endpoint is built from the contract, and the implementation class is not visible to the generator at
/// all, so a class-only attribute would describe an operation the endpoint never sees.
/// </para>
/// </remarks>
[AttributeUsage(
    AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface | AttributeTargets.Method
    | AttributeTargets.Property | AttributeTargets.Parameter,
    Inherited = true)]
public sealed class DisableMotteAuditingAttribute : Attribute;
