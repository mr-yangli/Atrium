using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Motte.Generators.ObjectMapping;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteObjectMappingGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateSourceDestinationMappings()
    {
        const string source = """
            namespace Motte.ObjectMapping
            {
                public interface IMotteObjectMapper<in TSource, out TDestination>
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
                    : Motte.ObjectMapping.IMotteObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }

                public sealed class SecondMapper
                    : Motte.ObjectMapping.IMotteObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "MOTTEMAP002")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Generator_ReportsGenericMapperAsNotAutomaticallyRegistrable()
    {
        const string source = """
            namespace Motte.ObjectMapping
            {
                public interface IMotteObjectMapper<in TSource, out TDestination>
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
                    : Motte.ObjectMapping.IMotteObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var run = RunGenerator(source).GetRunResult();
        var diagnostic = Assert.Single(
            run.Diagnostics,
            item => item.Id == "MOTTEMAP001");

        // A warning, not an error: an open generic mapper is a legitimate type whose registration a host
        // writes itself, and a failed build would leave no way out except suppressing the generator.
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("AddMotteObjectMapper", diagnostic.GetMessage(), StringComparison.Ordinal);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "MotteObjectMappingGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new MotteObjectMappingRegistrationGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
