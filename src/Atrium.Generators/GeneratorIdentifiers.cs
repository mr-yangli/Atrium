namespace Atrium.Generators;

/// <summary>
/// Names generated members after the compilation that produced them.
/// </summary>
/// <remarks>
/// A generator that emits one fixed type or method name for every project delivers the same symbol twice as
/// soon as a host references two modules whose compilations each produced one: the call then matches two
/// extension methods and the compiler refuses to choose (CS0121), and the only escape an application has is
/// an extern alias. Naming the member per assembly makes the collision impossible and leaves the compiler's
/// message pointing at the module that owns the mapping.
/// </remarks>
internal static class GeneratorIdentifiers
{
    /// <summary>A C# identifier fragment for an assembly name, safe for empty and digit-leading names.</summary>
    internal static string ForAssembly(string? assemblyName)
    {
        var identifier = new string((assemblyName ?? "Application")
            .Where(static character => char.IsLetterOrDigit(character) || character == '_')
            .ToArray());
        if (identifier.Length == 0)
        {
            return "Application";
        }

        return char.IsLetter(identifier[0]) || identifier[0] == '_'
            ? identifier
            : "Application" + identifier;
    }
}
