using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Spark.Generators.ObjectMapping;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkObjectMappingGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateSourceDestinationMappings()
    {
        const string source = """
            namespace Spark.ObjectMapping
            {
                public interface ISparkObjectMapper<in TSource, out TDestination>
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
                    : Spark.ObjectMapping.ISparkObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }

                public sealed class SecondMapper
                    : Spark.ObjectMapping.ISparkObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "SPARKMAP002")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Generator_ReportsGenericMapperAsNotAutomaticallyRegistrable()
    {
        const string source = """
            namespace Spark.ObjectMapping
            {
                public interface ISparkObjectMapper<in TSource, out TDestination>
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
                    : Spark.ObjectMapping.ISparkObjectMapper<Source, Destination>
                {
                    public Destination Map(Source source) => new();
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            item => item.Id == "SPARKMAP001");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "SparkObjectMappingGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SparkObjectMappingRegistrationGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
