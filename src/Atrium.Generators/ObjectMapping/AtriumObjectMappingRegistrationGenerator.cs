using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Atrium.Generators.ObjectMapping;

/// <summary>Registers discovered mapper types with the object-mapping service collection.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class AtriumObjectMappingRegistrationGenerator : IIncrementalGenerator
{
    private const string MapperInterfaceMetadataName = "Atrium.ObjectMapping.IAtriumObjectMapper`2";
    private const string GeneratedSourceHintName = "AtriumObjectMappingRegistration.g.cs";

    private static readonly DiagnosticDescriptor InvalidMapper = new(
        "ATRIUMMAP001",
        "Mapper cannot be registered automatically",
        "Mapper '{0}' is not registered automatically: it must be a non-generic, accessible, concrete class with a public constructor. Register it by hand with AddAtriumObjectMapper<TSource, TDestination, TMapper>() when it is meant to be used.",
        "Atrium.ObjectMapping",
        // A warning rather than an error. Such a mapper is a legitimate type a host registers itself (an open
        // generic like CloneMapper<T>), and failing the build for something that is merely not
        // auto-registrable leaves the author no way out except suppressing the whole generator.
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DuplicateMapper = new(
        "ATRIUMMAP002",
        "Duplicate object mapper",
        "More than one mapper is registered for '{0}' to '{1}'",
        "Atrium.ObjectMapping",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>Registers the generator pipeline.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var mapperTypes = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is TypeDeclarationSyntax { BaseList: not null },
                static (syntaxContext, cancellationToken) =>
                    syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken)
                    as INamedTypeSymbol)
            .Where(static symbol => symbol is not null)
            .Select(static (symbol, _) => symbol!);

        context.RegisterSourceOutput(
            mapperTypes.Collect().Combine(context.CompilationProvider),
            static (productionContext, input) =>
                Generate(productionContext, input.Right, input.Left));
    }

    private static void Generate(
        SourceProductionContext context,
        Compilation compilation,
        ImmutableArray<INamedTypeSymbol> candidates)
    {
        var mapperInterface = compilation.GetTypeByMetadataName(MapperInterfaceMetadataName);
        if (mapperInterface is null)
        {
            return;
        }

        var uniqueCandidates = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var registrations = new List<MapperRegistration>();

        foreach (var mapper in candidates)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (!uniqueCandidates.Add(mapper) || mapper.IsAbstract)
            {
                continue;
            }

            var mappingInterfaces = mapper.AllInterfaces
                .Where(type => SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, mapperInterface))
                .ToArray();

            if (mappingInterfaces.Length == 0)
            {
                continue;
            }

            if (!IsAutoRegistrable(mapper))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidMapper,
                    GetSourceLocation(mapper),
                    mapper.ToDisplayString()));
                continue;
            }

            foreach (var mappingInterface in mappingInterfaces)
            {
                registrations.Add(new MapperRegistration(
                    mapper,
                    mappingInterface.TypeArguments[0],
                    mappingInterface.TypeArguments[1]));
            }
        }

        var duplicateFound = false;
        foreach (var group in registrations.GroupBy(
                     static registration => (registration.SourceType, registration.DestinationType),
                     MappingPairComparer.Instance)
                 .Where(static group => group.Count() > 1))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            duplicateFound = true;
            var sourceName = group.Key.SourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var destinationName = group.Key.DestinationType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            foreach (var registration in group)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DuplicateMapper,
                    GetSourceLocation(registration.MapperType),
                    sourceName,
                    destinationName));
            }
        }

        if (duplicateFound || registrations.Count == 0)
        {
            return;
        }

        // Named per compilation on purpose: a fixed name is the same symbol emitted into every module, and a
        // host that references two of them cannot call it — the extension matches two candidates and the
        // compiler refuses to pick one (CS0121), leaving an extern alias as the only escape.
        var identifier = GeneratorIdentifiers.ForAssembly(compilation.AssemblyName);
        var source = new StringBuilder()
            .AppendLine("// <auto-generated />")
            .AppendLine("#pragma warning disable CS1591 // generated surface is documented by the source it reflects")
            .AppendLine("#nullable enable")
            .AppendLine("namespace Atrium.ObjectMapping.DependencyInjection;")
            .AppendLine()
            .Append("public static class AtriumGenerated")
            .Append(identifier)
            .AppendLine("ObjectMappingRegistrationExtensions")
            .AppendLine("{")
            .AppendLine("    /// <summary>Registers all object mappers found in this compilation.</summary>")
            .Append("    public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection Add")
            .Append(identifier)
            .AppendLine("ObjectMappers(")
            .AppendLine("        this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)")
            .AppendLine("    {")
            .AppendLine("        global::System.ArgumentNullException.ThrowIfNull(services);");

        foreach (var registration in registrations
                     .OrderBy(
                         static registration => registration.MappingKey,
                         StringComparer.Ordinal)
                     .ThenBy(
                         static registration => registration.MapperType.ToDisplayString(
                             SymbolDisplayFormat.FullyQualifiedFormat),
                         StringComparer.Ordinal))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            source.Append("        global::Atrium.ObjectMapping.DependencyInjection.AtriumObjectMappingServiceCollectionExtensions")
                .Append(".AddAtriumObjectMapper<")
                .Append(registration.SourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Append(", ")
                .Append(registration.DestinationType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Append(", ")
                .Append(registration.MapperType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .AppendLine(">(services);");
        }

        source.AppendLine("        return services;")
            .AppendLine("    }")
            .AppendLine("}");
        context.AddSource(GeneratedSourceHintName, SourceText.From(source.ToString(), Encoding.UTF8));
    }

    private static bool IsAutoRegistrable(INamedTypeSymbol mapper)
    {
        return mapper.TypeKind == TypeKind.Class
            && mapper.Arity == 0
            && !HasGenericContainingType(mapper)
            && HasGeneratedCodeAccessibility(mapper)
            && mapper.InstanceConstructors.Any(
                static constructor => constructor.DeclaredAccessibility == Accessibility.Public);
    }

    private static bool HasGenericContainingType(INamedTypeSymbol mapper)
    {
        for (var current = mapper; current is not null; current = current.ContainingType)
        {
            if (current.Arity != 0)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasGeneratedCodeAccessibility(INamedTypeSymbol mapper)
    {
        for (var current = mapper; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
            {
                return false;
            }
        }

        return true;
    }

    private static Location? GetSourceLocation(INamedTypeSymbol type)
        => type.Locations.FirstOrDefault(static location => location.IsInSource);

    private sealed class MapperRegistration(
        INamedTypeSymbol mapperType,
        ITypeSymbol sourceType,
        ITypeSymbol destinationType)
    {
        public INamedTypeSymbol MapperType { get; } = mapperType;

        public ITypeSymbol SourceType { get; } = sourceType;

        public ITypeSymbol DestinationType { get; } = destinationType;

        public string MappingKey => string.Concat(
            SourceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            "->",
            DestinationType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
    }

    // Compare symbols rather than display strings to preserve semantic type identity.
    private sealed class MappingPairComparer : IEqualityComparer<(ITypeSymbol SourceType, ITypeSymbol DestinationType)>
    {
        public static MappingPairComparer Instance { get; } = new();

        public bool Equals(
            (ITypeSymbol SourceType, ITypeSymbol DestinationType) x,
            (ITypeSymbol SourceType, ITypeSymbol DestinationType) y)
            => SymbolEqualityComparer.Default.Equals(x.SourceType, y.SourceType)
                && SymbolEqualityComparer.Default.Equals(x.DestinationType, y.DestinationType);

        public int GetHashCode((ITypeSymbol SourceType, ITypeSymbol DestinationType) pair)
            => unchecked(
                (SymbolEqualityComparer.Default.GetHashCode(pair.SourceType) * 397)
                ^ SymbolEqualityComparer.Default.GetHashCode(pair.DestinationType));
    }
}
