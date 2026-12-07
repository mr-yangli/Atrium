using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Motte.Modularity;
using Motte.Options;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteOptionsTests
{
    [Fact]
    public async Task AddMotteOptions_ValidatesOptionsBeforeHostedModulesStart()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:RequiredValue"] = "";
        ValidationProbeModule.Started = false;
        builder.Services.AddMotteApplication<ValidationProbeModule>();
        builder.Services.AddMotteOptions<SampleOptions>(builder.Configuration)
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.RequiredValue),
                "RequiredValue must be provided.");
        using var host = builder.Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.False(ValidationProbeModule.Started);
    }

    [Fact]
    public void AddMotteOptions_InferSectionByRemovingOptionsSuffix()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Minio:Endpoint"] = "https://objects.example";
        builder.Services.AddMotteOptions<MinioOptions>(builder.Configuration);
        using var provider = builder.Services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;

        Assert.Equal("https://objects.example", options.Endpoint);
    }

    [Fact]
    public void AddMotteOptions_ExplicitSectionOverridesInferredName()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:Endpoint"] = "https://objects.example";
        builder.Services.AddMotteOptions<MinioOptions>(builder.Configuration, "Storage");
        using var provider = builder.Services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;

        Assert.Equal("https://objects.example", options.Endpoint);
    }

    public sealed class SampleOptions
    {
        public string? RequiredValue { get; set; }
    }

    public sealed class MinioOptions
    {
        public string? Endpoint { get; set; }
    }

    public sealed class ValidationProbeModule : MotteModule
    {
        public static bool Started { get; set; }

        public override ValueTask OnApplicationInitializationAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
        {
            Started = true;
            return ValueTask.CompletedTask;
        }
    }
}
