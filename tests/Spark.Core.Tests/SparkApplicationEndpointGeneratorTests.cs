using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Spark.Generators.HttpApi;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkApplicationEndpointGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateHttpRoutes()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromRouteAttribute : Attribute
                {
                    public string? Name { get; set; }
                }
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromQueryAttribute : Attribute
                {
                    public string? Name { get; set; }
                }
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromServicesAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Authorization
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AuthorizeAttribute : Attribute
                {
                    public string? Policy { get; set; }
                    public string? Roles { get; set; }
                    public string? AuthenticationSchemes { get; set; }
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AllowAnonymousAttribute : Attribute { }
            }

            namespace Demo
            {
                public interface IFirstService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("GET", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }

                public interface ISecondService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("get", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "SPARKAPI002")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Generator_ReportsParametersWithoutExplicitBinding()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Demo
            {
                public interface IUserService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("POST", "/users")]
                    System.Threading.Tasks.Task<string> CreateAsync(
                        string name,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            item => item.Id == "SPARKAPI003");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Generator_ReportsRoutesWithoutServiceMarkerAndRawHttpResults()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Microsoft.AspNetCore.Http
            {
                public interface IResult { }
            }

            namespace Demo
            {
                public interface IUnmarkedService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("GET", "/unmarked")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }

                public interface IRawResultService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("GET", "/raw")]
                    Task<Microsoft.AspNetCore.Http.IResult> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "SPARKAPI001")
            .ToArray();

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic =>
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void Generator_UsesUniqueIdentifiersWhenParametersMatchGeneratedNames()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromQueryAttribute : Attribute
                {
                    public string? Name { get; set; }
                }
            }

            namespace Demo
            {
                public interface ICollisionService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("GET", "/collision")]
                    Task<int> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromQuery] int sparkEndpoint0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int sparkHttpContext0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int sparkService0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int sparkValue0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int sparkResult0,
                        CancellationToken __sparkEndpoints);
                }
            }
            """;

        var generatedSource = RunGenerator(source)
            .GetRunResult()
            .Results
            .Single()
            .GeneratedSources
            .Single()
            .SourceText
            .ToString();

        Assert.Contains("IEndpointRouteBuilder __sparkEndpoints_1", generatedSource);
        Assert.Contains("var sparkEndpoint0_1 = __sparkEndpoints_1.MapMethods", generatedSource);
        Assert.Contains("HttpContext sparkHttpContext0_1", generatedSource);
        Assert.Contains("var sparkService0_1 =", generatedSource);
        Assert.Contains("var sparkValue0_1 =", generatedSource);
    }

    [Fact]
    public void Generator_RequiresBodyForProtectedEndpointsAndAddsProtectionMetadata()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkPayloadProtectionAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Authorization
            {
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AuthorizeAttribute : Attribute { }
            }

            namespace Demo
            {
                public sealed class Payload { }

                public interface IInvalidService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("POST", "/protected/no-body")]
                    [Spark.AspNetCore.HttpApi.SparkPayloadProtection]
                    Task<string> PostAsync(CancellationToken cancellationToken);
                }

                public interface IValidService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("POST", "/protected/body")]
                    [Spark.AspNetCore.HttpApi.SparkPayloadProtection]
                    [Microsoft.AspNetCore.Authorization.Authorize]
                    Task<string> PostAsync(
                        [Microsoft.AspNetCore.Mvc.FromBody] Payload payload,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var result = RunGenerator(source).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "SPARKAPI004");
        var generatedSource = Assert.Single(result.Results.Single().GeneratedSources)
            .SourceText.ToString();

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(
            ".WithMetadata(new global::Spark.AspNetCore.HttpApi.SparkPayloadProtectionAttribute());",
            generatedSource);
        Assert.Contains(
            ".Produces(global::Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized);",
            generatedSource);
        Assert.Contains(
            ".Produces(global::Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);",
            generatedSource);
    }

    [Fact]
    public void Generator_AddsRateLimitAndIdempotencyEndpointMetadata()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRateLimitAttribute(string policyName) : Attribute
                {
                    public string PolicyName { get; } = policyName;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkIdempotentAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
            }

            namespace Demo
            {
                public sealed class Request { }
                public interface IWriteService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("POST", "/writes")]
                    [Spark.AspNetCore.HttpApi.SparkRateLimit("writes")]
                    [Spark.AspNetCore.HttpApi.SparkIdempotent]
                    Task<string> CreateAsync(
                        [Microsoft.AspNetCore.Mvc.FromBody] Request request,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var result = RunGenerator(source).GetRunResult();
        Assert.Empty(result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var generatedSource = Assert.Single(result.Results.Single().GeneratedSources)
            .SourceText.ToString();

        Assert.Contains(".RequireRateLimiting(\"writes\");", generatedSource);
        Assert.Contains(
            ".WithMetadata(new global::Spark.AspNetCore.HttpApi.SparkIdempotentAttribute());",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Spark.AspNetCore.Http.SparkApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests);",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Spark.AspNetCore.Http.SparkApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);",
            generatedSource);
    }

    [Fact]
    public void Generator_ReportsEmptyRateLimitPolicyName()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Spark.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class SparkRateLimitAttribute(string policyName) : Attribute { }
            }

            namespace Demo
            {
                public interface IWriteService : Spark.AspNetCore.HttpApi.IApplicationService
                {
                    [Spark.AspNetCore.HttpApi.SparkRoute("GET", "/writes")]
                    [Spark.AspNetCore.HttpApi.SparkRateLimit("")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            static item => item.Id == "SPARKAPI005");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "SparkApplicationEndpointGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new SparkApplicationEndpointGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
