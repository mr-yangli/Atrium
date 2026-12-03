using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Atrium.Modularity;
using Atrium.Options;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumOptionsTests
{
    [Fact]
    public async Task AddAtriumOptions_ValidatesOptionsBeforeHostedModulesStart()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Sample:RequiredValue"] = "";
        ValidationProbeModule.Started = false;
        builder.Services.AddAtriumApplication<ValidationProbeModule>();
        builder.Services.AddAtriumOptions<SampleOptions>(builder.Configuration)
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.RequiredValue),
                "RequiredValue must be provided.");
        using var host = builder.Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.False(ValidationProbeModule.Started);
    }

    [Fact]
    public void AddAtriumOptions_InferSectionByRemovingOptionsSuffix()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Minio:Endpoint"] = "https://objects.example";
        builder.Services.AddAtriumOptions<MinioOptions>(builder.Configuration);
        using var provider = builder.Services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<MinioOptions>>().Value;

        Assert.Equal("https://objects.example", options.Endpoint);
    }

    [Fact]
    public void AddAtriumOptions_ExplicitSectionOverridesInferredName()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Storage:Endpoint"] = "https://objects.example";
        builder.Services.AddAtriumOptions<MinioOptions>(builder.Configuration, "Storage");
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

    public sealed class ValidationProbeModule : AtriumModule
    {
        public static bool Started { get; set; }

        public override ValueTask OnApplicationInitializationAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
        {
            Started = true;
            return ValueTask.CompletedTask;
        }
    }
}
