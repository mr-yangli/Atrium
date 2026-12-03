using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Atrium.Generators.HttpApi;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumApplicationEndpointGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateHttpRoutes()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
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
                public interface IFirstService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("GET", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }

                public interface ISecondService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("get", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "ATRIUMAPI002")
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

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Demo
            {
                public interface IUserService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("POST", "/users")]
                    System.Threading.Tasks.Task<string> CreateAsync(
                        string name,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            item => item.Id == "ATRIUMAPI003");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Generator_ReportsRoutesWithoutServiceMarkerAndRawHttpResults()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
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
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("GET", "/unmarked")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }

                public interface IRawResultService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("GET", "/raw")]
                    Task<Microsoft.AspNetCore.Http.IResult> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "ATRIUMAPI001")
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

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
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
                public interface ICollisionService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("GET", "/collision")]
                    Task<int> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromQuery] int atriumEndpoint0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int atriumHttpContext0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int atriumService0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int atriumValue0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int atriumResult0,
                        CancellationToken __atriumEndpoints);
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

        Assert.Contains("IEndpointRouteBuilder __atriumEndpoints_1", generatedSource);
        Assert.Contains("var atriumEndpoint0_1 = __atriumEndpoints_1.MapMethods", generatedSource);
        Assert.Contains("HttpContext atriumHttpContext0_1", generatedSource);
        Assert.Contains("var atriumService0_1 =", generatedSource);
        Assert.Contains("var atriumValue0_1 =", generatedSource);
    }

    [Fact]
    public void Generator_RequiresBodyForProtectedEndpointsAndAddsProtectionMetadata()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumPayloadProtectionAttribute : Attribute { }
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

                public interface IInvalidService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("POST", "/protected/no-body")]
                    [Atrium.AspNetCore.HttpApi.AtriumPayloadProtection]
                    Task<string> PostAsync(CancellationToken cancellationToken);
                }

                public interface IValidService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("POST", "/protected/body")]
                    [Atrium.AspNetCore.HttpApi.AtriumPayloadProtection]
                    [Microsoft.AspNetCore.Authorization.Authorize]
                    Task<string> PostAsync(
                        [Microsoft.AspNetCore.Mvc.FromBody] Payload payload,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var result = RunGenerator(source).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "ATRIUMAPI004");
        var generatedSource = Assert.Single(result.Results.Single().GeneratedSources)
            .SourceText.ToString();

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(
            ".WithMetadata(new global::Atrium.AspNetCore.HttpApi.AtriumPayloadProtectionAttribute());",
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

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRateLimitAttribute(string policyName) : Attribute
                {
                    public string PolicyName { get; } = policyName;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumIdempotentAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
            }

            namespace Demo
            {
                public sealed class Request { }
                public interface IWriteService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("POST", "/writes")]
                    [Atrium.AspNetCore.HttpApi.AtriumRateLimit("writes")]
                    [Atrium.AspNetCore.HttpApi.AtriumIdempotent]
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
            ".WithMetadata(new global::Atrium.AspNetCore.HttpApi.AtriumIdempotentAttribute());",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Atrium.AspNetCore.Http.AtriumApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests);",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Atrium.AspNetCore.Http.AtriumApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);",
            generatedSource);
    }

    [Fact]
    public void Generator_ReportsEmptyRateLimitPolicyName()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Atrium.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class AtriumRateLimitAttribute(string policyName) : Attribute { }
            }

            namespace Demo
            {
                public interface IWriteService : Atrium.AspNetCore.HttpApi.IApplicationService
                {
                    [Atrium.AspNetCore.HttpApi.AtriumRoute("GET", "/writes")]
                    [Atrium.AspNetCore.HttpApi.AtriumRateLimit("")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            static item => item.Id == "ATRIUMAPI005");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "AtriumApplicationEndpointGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new AtriumApplicationEndpointGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
