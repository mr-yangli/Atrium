using Microsoft.Extensions.DependencyInjection;
using Riok.Mapperly.Abstractions;
using Motte.Modularity;
using Motte.ObjectMapping;
using Motte.ObjectMapping.DependencyInjection;
using Motte.ObjectMapping.Mapperly;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteObjectMappingTests
{
    [Fact]
    public void AddMotteObjectMapper_RegistersExplicitStronglyTypedMapper()
    {
        var services = new ServiceCollection();
        services.AddMotteCoreTestsObjectMappers(); // one generated entry per compilation
        services.AddMotteApplication<ObjectMappingHostModule>();
        using var provider = services.BuildServiceProvider();

        var mapper = provider.GetRequiredService<IMotteObjectMapper<CreateUserRequest, UserResponse>>();
        var response = mapper.Map(new CreateUserRequest("Ada", IsAdministrator: true));

        Assert.Equal("Ada", response.Name);
        Assert.False(response.IsAdministrator);
    }

    [Fact]
    public void AddMotteObjectMapper_RejectsDuplicateSourceDestinationPair()
    {
        var services = new ServiceCollection();
        services.AddMotteObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddMotteObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>());
    }

    [Fact]
    public void GeneratedRegistrationIsNamedPerAssemblySoTwoModulesCannotCollide()
    {
        // A fixed member name emits the same extension method into every module assembly. A host that
        // references two of them then has an invocation matching two candidates, which the compiler refuses
        // to resolve (CS0121) and the application can only escape with an extern alias.
        var left = GeneratedMemberNames("Orders.Application");
        var right = GeneratedMemberNames("Customers.Application");

        // The names a host actually writes: one entry point per module assembly, so no invocation can be
        // ambiguous between two referenced modules.
        Assert.Equal(
            ["MotteGeneratedOrdersApplicationObjectMappingRegistrationExtensions", "OrdersApplicationObjectMappers"],
            left);
        Assert.Equal(
            ["MotteGeneratedCustomersApplicationObjectMappingRegistrationExtensions", "CustomersApplicationObjectMappers"],
            right);
    }

    static string[] GeneratedMemberNames(string assemblyName)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(path))
            .Append(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(IMotteObjectMapper<,>).Assembly.Location));
        var parseOptions = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(
            Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            assemblyName,
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using Motte.ObjectMapping;

                public sealed record Src(int Value);
                public sealed record Dst(int Value);

                public sealed class SrcMapper : IMotteObjectMapper<Src, Dst>
                {
                    public Dst Map(Src source) => new(source.Value);
                }
                """, parseOptions)],
            references,
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

        // The driver parses generated text with the same options as the input, or the compilation refuses the
        // mixed language versions.
        var driver = Microsoft.CodeAnalysis.CSharp.CSharpGeneratorDriver.Create(
            [Microsoft.CodeAnalysis.GeneratorExtensions.AsSourceGenerator(
                new Motte.Generators.ObjectMapping.MotteObjectMappingRegistrationGenerator())],
            parseOptions: parseOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out _);

        // The emitted type and method names, read out of the generated text.
        var names = new List<string>();
        foreach (var tree in updated.SyntaxTrees.Skip(1))
        {
            var text = tree.ToString();
            if (!text.Contains("ObjectMappingRegistrationExtensions", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                         text, @"public static class (\w+)|IServiceCollection (Add\w+)\("))
            {
                names.Add(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value[3..]);
            }
        }

        return [.. names];
    }
}

[DependsOn(typeof(MotteObjectMappingMapperlyModule))]
public sealed class ObjectMappingHostModule : MotteModule;

public sealed record CreateUserRequest(string Name, bool IsAdministrator);

public sealed class UserResponse
{
    public UserResponse()
    {
    }

    public string Name { get; set; } = string.Empty;

    public bool IsAdministrator { get; set; }
}

[Mapper]
public partial class CreateUserMapper : IMotteObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
