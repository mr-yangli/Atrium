using Microsoft.Extensions.DependencyInjection;
using Atrium.Modularity;
using Xunit;

namespace Atrium.Core.Tests;

[Collection("Module lifecycle")]
public sealed class ModuleGraphTests
{
    [Fact]
    public void Create_OrdersDependenciesBeforeDependentsAndDeduplicatesSharedModules()
    {
        var graph = AtriumModuleGraph.Create<RootModule>();

        Assert.Equal(
            [typeof(SharedModule), typeof(LeftModule), typeof(RightModule), typeof(RootModule)],
            graph.ModuleTypes);
    }

    [Fact]
    public void Create_ReportsDependencyCycle()
    {
        var exception = Assert.Throws<AtriumModuleException>(
            () => AtriumModuleGraph.Create(typeof(CycleAModule)));

        Assert.Contains(nameof(CycleAModule), exception.Message);
        Assert.Contains(nameof(CycleBModule), exception.Message);
    }

    [Fact]
    public async Task AddAtriumApplication_RunsConfigurationAndLifecycleInModuleOrder()
    {
        ModuleTrace.Events.Clear();
        var services = new ServiceCollection();
        services.AddAtriumApplication<RootModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<AtriumApplication>();

        Assert.Equal(
            ["shared:pre", "left:pre", "right:pre", "root:pre",
             "shared:configure", "left:configure", "right:configure", "root:configure",
             "shared:post", "left:post", "right:post", "root:post"],
            ModuleTrace.Events);

        await application.InitializeAsync();
        await application.ShutdownAsync();

        Assert.Equal(
            ["shared:pre", "left:pre", "right:pre", "root:pre",
             "shared:configure", "left:configure", "right:configure", "root:configure",
             "shared:post", "left:post", "right:post", "root:post",
             "shared:pre-init", "left:pre-init", "right:pre-init", "root:pre-init",
             "shared:init", "left:init", "right:init", "root:init",
             "shared:post-init", "left:post-init", "right:post-init", "root:post-init",
             "root:shutdown", "right:shutdown", "left:shutdown", "shared:shutdown"],
            ModuleTrace.Events);
    }

    [Fact]
    public async Task Initialize_CanOnlyRunOnce()
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<SharedModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<AtriumApplication>();

        await application.InitializeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.InitializeAsync());
    }

    [Fact]
    public async Task Initialize_FailureDoesNotAllowUnsafeRetry()
    {
        var services = new ServiceCollection();
        services.AddAtriumApplication<FailingStartupModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<AtriumApplication>();

        await Assert.ThrowsAsync<AtriumModuleException>(
            async () => await application.InitializeAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.InitializeAsync());
    }

    [Fact]
    public async Task Shutdown_BeforeInitializationDoesNotRunModuleShutdownCallbacks()
    {
        ModuleTrace.Events.Clear();
        var services = new ServiceCollection();
        services.AddAtriumApplication<SharedModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<AtriumApplication>();

        await application.ShutdownAsync();

        Assert.DoesNotContain("shared:shutdown", ModuleTrace.Events);
        Assert.DoesNotContain("shared:pre-init", ModuleTrace.Events);
    }

    static class ModuleTrace
    {
        public static List<string> Events { get; } = [];
    }

    [CollectionDefinition("Module lifecycle", DisableParallelization = true)]
    public sealed class ModuleLifecycleCollection;

    [DependsOn(typeof(LeftModule), typeof(RightModule))]
    public sealed class RootModule() : TracedModule("root")
    {
    }

    [DependsOn(typeof(SharedModule))]
    public sealed class LeftModule() : TracedModule("left")
    {
    }

    [DependsOn(typeof(SharedModule))]
    public sealed class RightModule() : TracedModule("right")
    {
    }

    public sealed class SharedModule() : TracedModule("shared")
    {
    }

    [DependsOn(typeof(CycleBModule))]
    public sealed class CycleAModule : AtriumModule;

    [DependsOn(typeof(CycleAModule))]
    public sealed class CycleBModule : AtriumModule;

    public sealed class FailingStartupModule : AtriumModule
    {
        public override ValueTask OnApplicationInitializationAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
            => ValueTask.FromException(new InvalidOperationException("Startup failed."));
    }

    public abstract class TracedModule(string name) : AtriumModule
    {
        public override void PreConfigureServices(AtriumModuleContext context)
            => ModuleTrace.Events.Add($"{name}:pre");

        public override void ConfigureServices(AtriumModuleContext context)
            => ModuleTrace.Events.Add($"{name}:configure");

        public override void PostConfigureServices(AtriumModuleContext context)
            => ModuleTrace.Events.Add($"{name}:post");

        public override ValueTask OnPreApplicationInitializationAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:pre-init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnApplicationInitializationAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnPostApplicationInitializationAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:post-init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnApplicationShutdownAsync(
            AtriumApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:shutdown");
            return ValueTask.CompletedTask;
        }
    }
}
