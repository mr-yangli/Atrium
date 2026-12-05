using Microsoft.Extensions.DependencyInjection;
using Riok.Mapperly.Abstractions;
using Atrium.Modularity;
using Atrium.ObjectMapping;
using Atrium.ObjectMapping.DependencyInjection;
using Atrium.ObjectMapping.Mapperly;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumObjectMappingTests
{
    [Fact]
    public void AddAtriumObjectMapper_RegistersExplicitStronglyTypedMapper()
    {
        var services = new ServiceCollection();
        services.AddAtriumCoreTestsObjectMappers(); // one generated entry per compilation
        services.AddAtriumApplication<ObjectMappingHostModule>();
        using var provider = services.BuildServiceProvider();

        var mapper = provider.GetRequiredService<IAtriumObjectMapper<CreateUserRequest, UserResponse>>();
        var response = mapper.Map(new CreateUserRequest("Ada", IsAdministrator: true));

        Assert.Equal("Ada", response.Name);
        Assert.False(response.IsAdministrator);
    }

    [Fact]
    public void AddAtriumObjectMapper_RejectsDuplicateSourceDestinationPair()
    {
        var services = new ServiceCollection();
        services.AddAtriumObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>();

        Assert.Throws<InvalidOperationException>(() =>
            services.AddAtriumObjectMapper<CreateUserRequest, UserResponse, CreateUserMapper>());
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
            ["AtriumGeneratedOrdersApplicationObjectMappingRegistrationExtensions", "OrdersApplicationObjectMappers"],
            left);
        Assert.Equal(
            ["AtriumGeneratedCustomersApplicationObjectMappingRegistrationExtensions", "CustomersApplicationObjectMappers"],
            right);
    }

    static string[] GeneratedMemberNames(string assemblyName)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(static path => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(path))
            .Append(Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(typeof(IAtriumObjectMapper<,>).Assembly.Location));
        var parseOptions = new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(
            Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview);
        var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            assemblyName,
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("""
                using Atrium.ObjectMapping;

                public sealed record Src(int Value);
                public sealed record Dst(int Value);

                public sealed class SrcMapper : IAtriumObjectMapper<Src, Dst>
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
                new Atrium.Generators.ObjectMapping.AtriumObjectMappingRegistrationGenerator())],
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

[DependsOn(typeof(AtriumObjectMappingMapperlyModule))]
public sealed class ObjectMappingHostModule : AtriumModule;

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
public partial class CreateUserMapper : IAtriumObjectMapper<CreateUserRequest, UserResponse>
{
    [MapperIgnoreSource(nameof(CreateUserRequest.IsAdministrator))]
    [MapperIgnoreTarget(nameof(UserResponse.IsAdministrator))]
    public partial UserResponse Map(CreateUserRequest source);
}
