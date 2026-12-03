using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Atrium.Generators.ObjectMapping;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumObjectMappingGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateSourceDestinationMappings()
    {
        const string source = """
            namespace Atrium.ObjectMapping
            {
                public interface IAtriumObjectMapper<in TSource, out TDestination>
                    where TSource : notnull
                    where TDestination : notnull
                {
                    TDestination Map(TSource source);
                }
            }

            namespace Demo
            {
                public sealed class Source { }
                public sealed class Destination { }

                public sealed class FirstMapper
                    : Atrium.ObjectMapping.IAtriumObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }

                public sealed class SecondMapper
                    : Atrium.ObjectMapping.IAtriumObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "ATRIUMMAP002")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Generator_ReportsGenericMapperAsNotAutomaticallyRegistrable()
    {
        const string source = """
            namespace Atrium.ObjectMapping
            {
                public interface IAtriumObjectMapper<in TSource, out TDestination>
                    where TSource : notnull
                    where TDestination : notnull
                {
                    TDestination Map(TSource source);
                }
            }

            namespace Demo
            {
                public sealed class Source { }
                public sealed class Destination { }

                public sealed class GenericMapper<T>
                    : Atrium.ObjectMapping.IAtriumObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            item => item.Id == "ATRIUMMAP001");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "AtriumObjectMappingGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new AtriumObjectMappingRegistrationGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
