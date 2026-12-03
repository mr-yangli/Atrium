namespace Atrium.Authorization;

internal static class PermissionDefinitionExtensions
{
    internal static IEnumerable<PermissionDefinition> Flatten(this PermissionDefinition permission)
    {
        yield return permission;
        foreach (var child in permission.Children.SelectMany(Flatten))
        {
            yield return child;
        }
    }
}
