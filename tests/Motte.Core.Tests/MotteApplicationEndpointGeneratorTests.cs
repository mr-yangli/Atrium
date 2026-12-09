using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Motte.Generators.HttpApi;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteApplicationEndpointGeneratorTests
{
    [Fact]
    public void Generator_ReportsDuplicateHttpRoutes()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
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
                public interface IFirstService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("GET", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }

                public interface ISecondService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("get", "/items/{id}")]
                    System.Threading.Tasks.Task<string> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromRoute] int id,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "MOTTEAPI002")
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

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Demo
            {
                public interface IUserService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("POST", "/users")]
                    System.Threading.Tasks.Task<string> CreateAsync(
                        string name,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            item => item.Id == "MOTTEAPI003");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void Generator_ReportsRoutesWithoutServiceMarkerAndRawHttpResults()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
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
                    [Motte.AspNetCore.HttpApi.MotteRoute("GET", "/unmarked")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }

                public interface IRawResultService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("GET", "/raw")]
                    Task<Microsoft.AspNetCore.Http.IResult> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostics = RunGenerator(source).GetRunResult().Diagnostics
            .Where(item => item.Id == "MOTTEAPI001")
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

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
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
                public interface ICollisionService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("GET", "/collision")]
                    Task<int> GetAsync(
                        [Microsoft.AspNetCore.Mvc.FromQuery] int motteEndpoint0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int motteHttpContext0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int motteService0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int motteValue0,
                        [Microsoft.AspNetCore.Mvc.FromQuery] int motteResult0,
                        CancellationToken __motteEndpoints);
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

        Assert.Contains("IEndpointRouteBuilder __motteEndpoints_1", generatedSource);
        Assert.Contains("var motteEndpoint0_1 = __motteEndpoints_1.MapMethods", generatedSource);
        Assert.Contains("HttpContext motteHttpContext0_1", generatedSource);
        Assert.Contains("var motteService0_1 =", generatedSource);
        Assert.Contains("var motteValue0_1 =", generatedSource);
    }

    [Fact]
    public void Generator_RequiresBodyForProtectedEndpointsAndAddsProtectionMetadata()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MottePayloadProtectionAttribute : Attribute { }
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

                public interface IInvalidService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("POST", "/protected/no-body")]
                    [Motte.AspNetCore.HttpApi.MottePayloadProtection]
                    Task<string> PostAsync(CancellationToken cancellationToken);
                }

                public interface IValidService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("POST", "/protected/body")]
                    [Motte.AspNetCore.HttpApi.MottePayloadProtection]
                    [Microsoft.AspNetCore.Authorization.Authorize]
                    Task<string> PostAsync(
                        [Microsoft.AspNetCore.Mvc.FromBody] Payload payload,
                        CancellationToken cancellationToken);
                }
            }
            """;

        var result = RunGenerator(source).GetRunResult();
        var diagnostic = Assert.Single(result.Diagnostics, item => item.Id == "MOTTEAPI004");
        var generatedSource = Assert.Single(result.Results.Single().GeneratedSources)
            .SourceText.ToString();

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(
            ".WithMetadata(new global::Motte.AspNetCore.HttpApi.MottePayloadProtectionAttribute());",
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

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRateLimitAttribute(string policyName) : Attribute
                {
                    public string PolicyName { get; } = policyName;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteIdempotentAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
            }

            namespace Demo
            {
                public sealed class Request { }
                public interface IWriteService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("POST", "/writes")]
                    [Motte.AspNetCore.HttpApi.MotteRateLimit("writes")]
                    [Motte.AspNetCore.HttpApi.MotteIdempotent]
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
            ".WithMetadata(new global::Motte.AspNetCore.HttpApi.MotteIdempotentAttribute());",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests);",
            generatedSource);
        Assert.Contains(
            ".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);",
            generatedSource);
    }

    [Fact]
    public void Generator_ForwardsDisableAuditingOntoTheEndpointItGenerates()
    {
        // The audit middleware decides from endpoint metadata alone. A service that marked itself out of the
        // audit trail would keep being captured — parameters and response body included — if the generator
        // did not carry the declaration across.
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
            }

            namespace Motte.AuditLogging
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface | AttributeTargets.Method)]
                public sealed class DisableMotteAuditingAttribute : Attribute { }
            }

            namespace Microsoft.AspNetCore.Mvc
            {
                [AttributeUsage(AttributeTargets.Parameter)]
                public sealed class FromBodyAttribute : Attribute { }
            }

            namespace Demo
            {
                public sealed class Request { }
                public interface IWriteService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("POST", "/writes")]
                    [Motte.AuditLogging.DisableMotteAuditing]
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

        Assert.Contains(
            ".WithMetadata(new global::Motte.AuditLogging.DisableMotteAuditingAttribute());",
            generatedSource);
    }

    [Fact]
    public void Generator_ReportsEmptyRateLimitPolicyName()
    {
        const string source = """
            using System;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Motte.AspNetCore.HttpApi
            {
                public interface IApplicationService { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRouteAttribute(string method, string template) : Attribute
                {
                    public string Method { get; } = method;
                    public string Template { get; } = template;
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class MotteRateLimitAttribute(string policyName) : Attribute { }
            }

            namespace Demo
            {
                public interface IWriteService : Motte.AspNetCore.HttpApi.IApplicationService
                {
                    [Motte.AspNetCore.HttpApi.MotteRoute("GET", "/writes")]
                    [Motte.AspNetCore.HttpApi.MotteRateLimit("")]
                    Task<string> GetAsync(CancellationToken cancellationToken);
                }
            }
            """;

        var diagnostic = Assert.Single(
            RunGenerator(source).GetRunResult().Diagnostics,
            static item => item.Id == "MOTTEAPI005");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    private static GeneratorDriver RunGenerator(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "MotteApplicationEndpointGeneratorTests",
            [CSharpSyntaxTree.ParseText(
                source,
                new CSharpParseOptions(LanguageVersion.Preview))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new MotteApplicationEndpointGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Preview));

        return driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out _,
            out _);
    }
}
