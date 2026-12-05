using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Atrium.AspNetCore.Http;
using Atrium.AspNetCore;
using Atrium.Modularity;
using Atrium.Validation;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumValidationTests
{
    [Fact]
    public async Task ValidationService_CollectsDataAnnotationErrors()
    {
        using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<CreateRequest>>();

        var exception = await Assert.ThrowsAsync<AtriumValidationException>(
            async () => await validationService.ValidateAsync(new CreateRequest()));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(nameof(CreateRequest.Name), error.MemberName);
        Assert.Equal(AtriumValidationError.DefaultCode, error.Code);
        Assert.Equal("Name is required.", error.Message);
    }

    [Fact]
    public async Task ValidationService_AllowsValidInputAndHonorsCancellation()
    {
        using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<CreateRequest>>();

        await validationService.ValidateAsync(new CreateRequest { Name = "atrium" });

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await validationService.ValidateAsync(
                new CreateRequest { Name = "atrium" },
                cancellation.Token));
    }

    [Fact]
    public async Task ValidationService_RecursivelyCollectsNestedErrorsWithMemberPaths()
    {
        using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<NestedRequest>>();

        var exception = await Assert.ThrowsAsync<AtriumValidationException>(
            async () => await validationService.ValidateAsync(
                new NestedRequest
                {
                    Address = new NestedAddress(),
                    Items = [new NestedItem()]
                }));

        Assert.Equal(2, exception.Errors.Count);
        Assert.Contains(exception.Errors, static error => error.MemberName == "Address.City");
        Assert.Contains(exception.Errors, static error => error.MemberName == "Items[0].Name");
    }

    [Fact]
    public async Task ValidationService_DoesNotRecurseForeverForCyclicObjects()
    {
        using var provider = CreateProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<CyclicRequest>>();
        var request = new CyclicRequest { Name = "valid" };
        request.Child = request;

        await validationService.ValidateAsync(request);
    }

    [Fact]
    public async Task ValidationService_RunsCustomValidatorsAndPreservesTheirErrorCodes()
    {
        var services = new ServiceCollection();
        services.AddScoped<IAtriumValidator<CreateRequest>, BlockedNameValidator>();
        services.AddAtriumApplication<ValidationHostModule>();
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<CreateRequest>>();

        var exception = await Assert.ThrowsAsync<AtriumValidationException>(
            async () => await validationService.ValidateAsync(
                new CreateRequest { Name = "blocked" }));

        var error = Assert.Single(exception.Errors);
        Assert.Equal("Validation.BlockedName", error.Code);
    }

    [Fact]
    public async Task ValidationService_RunsValidatorsRegisteredForABaseType()
    {
        // IAtriumValidator<in T> is contravariant deliberately, but a container knows nothing of variance: it
        // returns only what was registered under this exact closed type. A shared rule written against a
        // request base was therefore registered, never resolved, and silently validated nothing.
        var services = new ServiceCollection();
        services.AddScoped<IAtriumValidator<RequestBase>, BaseNameValidator>();
        services.AddAtriumApplication<ValidationHostModule>();
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<DerivedCreateRequest>>();

        var exception = await Assert.ThrowsAsync<AtriumValidationException>(
            async () => await validationService.ValidateAsync(new DerivedCreateRequest { Name = "blocked" }));

        Assert.Contains(exception.Errors, static error => error.Code == "Validation.BlockedName");
    }

    [Fact]
    public async Task ValidationService_AggregatesErrorsFromAllValidators()
    {
        var services = new ServiceCollection();
        services.AddScoped<IAtriumValidator<CreateRequest>, BlockedNameValidator>();
        services.AddAtriumApplication<ValidationHostModule>();
        using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var validationService = scope.ServiceProvider
            .GetRequiredService<IAtriumValidationService<CreateRequest>>();

        var exception = await Assert.ThrowsAsync<AtriumValidationException>(
            async () => await validationService.ValidateAsync(new CreateRequest()));

        Assert.Equal(2, exception.Errors.Count);
        Assert.Contains(exception.Errors, error => error.Code == AtriumValidationError.DefaultCode);
        Assert.Contains(exception.Errors, error => error.Code == "Validation.BlockedName");
    }

    [Fact]
    public async Task ExceptionHandler_MapsValidationErrorsToBadRequestEnvelope()
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "validation-trace";
        await using var body = new MemoryStream();
        context.Response.Body = body;
        var exception = new AtriumValidationException(
        [
            new AtriumValidationError(
                nameof(CreateRequest.Name),
                "Validation.Required",
                "Name is required.")
        ]);
        var handler = new AtriumExceptionHandler(NullLogger<AtriumExceptionHandler>.Instance);

        var handled = await handler.TryHandleAsync(
            context,
            exception,
            TestContext.Current.CancellationToken);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);

        body.Position = 0;
        using var document = await JsonDocument.ParseAsync(body);
        var root = document.RootElement;
        Assert.False(root.GetProperty("success").GetBoolean());
        Assert.Equal(AtriumValidationException.ErrorCode, root.GetProperty("code").GetString());
        Assert.Equal("validation-trace", root.GetProperty("traceId").GetString());
        var error = Assert.Single(root.GetProperty("data").EnumerateArray().ToArray());
        Assert.Equal(nameof(CreateRequest.Name), error.GetProperty("memberName").GetString());
        Assert.Equal("Validation.Required", error.GetProperty("code").GetString());
        Assert.Equal("Name is required.", error.GetProperty("message").GetString());
    }

    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<ValidationHostModule>();
        return services.BuildServiceProvider();
    }

    [DependsOn(typeof(AtriumAspNetCoreModule))]
    public sealed class ValidationHostModule : AtriumModule;

    private class RequestBase
    {
        [Required(ErrorMessage = "Name is required.")]
        public string? Name { get; init; }
    }

    private sealed class DerivedCreateRequest : RequestBase;

    private sealed class BaseNameValidator : IAtriumValidator<RequestBase>
    {
        public ValueTask<IReadOnlyList<AtriumValidationError>> ValidateAsync(
            RequestBase instance,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult<IReadOnlyList<AtriumValidationError>>(
                instance.Name == "blocked"
                    ? [new AtriumValidationError(nameof(RequestBase.Name), "Validation.BlockedName", "That name is reserved.")]
                    : []);
    }

    private sealed class CreateRequest
    {
        [Required(ErrorMessage = "Name is required.")]
        public string? Name { get; init; }
    }

    private sealed class NestedRequest
    {
        public NestedAddress? Address { get; init; }

        public List<NestedItem>? Items { get; init; }
    }

    private sealed class NestedAddress
    {
        [Required]
        public string? City { get; init; }
    }

    private sealed class NestedItem
    {
        [Required]
        public string? Name { get; init; }
    }

    private sealed class CyclicRequest
    {
        [Required]
        public string? Name { get; init; }

        public CyclicRequest? Child { get; set; }
    }

    private sealed class BlockedNameValidator : IAtriumValidator<CreateRequest>
    {
        public ValueTask<IReadOnlyList<AtriumValidationError>> ValidateAsync(
            CreateRequest instance,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<AtriumValidationError> errors =
                string.IsNullOrEmpty(instance.Name) || instance.Name == "blocked"
                ? [new AtriumValidationError(
                    nameof(CreateRequest.Name),
                    "Validation.BlockedName",
                    "This name is reserved or missing.")]
                : Array.Empty<AtriumValidationError>();
            return ValueTask.FromResult(errors);
        }
    }
}
