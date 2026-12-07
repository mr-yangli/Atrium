using Microsoft.Extensions.DependencyInjection;
using Motte.Modularity;
using Xunit;

namespace Motte.Core.Tests;

[Collection("Module lifecycle")]
public sealed class ModuleGraphTests
{
    [Fact]
    public void Create_OrdersDependenciesBeforeDependentsAndDeduplicatesSharedModules()
    {
        var graph = MotteModuleGraph.Create<RootModule>();

        Assert.Equal(
            [typeof(SharedModule), typeof(LeftModule), typeof(RightModule), typeof(RootModule)],
            graph.ModuleTypes);
    }

    [Fact]
    public void Create_ReportsDependencyCycle()
    {
        var exception = Assert.Throws<MotteModuleException>(
            () => MotteModuleGraph.Create(typeof(CycleAModule)));

        Assert.Contains(nameof(CycleAModule), exception.Message);
        Assert.Contains(nameof(CycleBModule), exception.Message);
    }

    [Fact]
    public async Task AddMotteApplication_RunsConfigurationAndLifecycleInModuleOrder()
    {
        ModuleTrace.Events.Clear();
        var services = new ServiceCollection();
        services.AddMotteApplication<RootModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<MotteApplication>();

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
        services.AddMotteApplication<SharedModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<MotteApplication>();

        await application.InitializeAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.InitializeAsync());
    }

    [Fact]
    public async Task Initialize_FailureDoesNotAllowUnsafeRetry()
    {
        var services = new ServiceCollection();
        services.AddMotteApplication<FailingStartupModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<MotteApplication>();

        await Assert.ThrowsAsync<MotteModuleException>(
            async () => await application.InitializeAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await application.InitializeAsync());
    }

    [Fact]
    public async Task Shutdown_BeforeInitializationDoesNotRunModuleShutdownCallbacks()
    {
        ModuleTrace.Events.Clear();
        var services = new ServiceCollection();
        services.AddMotteApplication<SharedModule>();
        await using var provider = services.BuildServiceProvider();
        var application = provider.GetRequiredService<MotteApplication>();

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
    public sealed class CycleAModule : MotteModule;

    [DependsOn(typeof(CycleAModule))]
    public sealed class CycleBModule : MotteModule;

    public sealed class FailingStartupModule : MotteModule
    {
        public override ValueTask OnApplicationInitializationAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
            => ValueTask.FromException(new InvalidOperationException("Startup failed."));
    }

    public abstract class TracedModule(string name) : MotteModule
    {
        public override void PreConfigureServices(MotteModuleContext context)
            => ModuleTrace.Events.Add($"{name}:pre");

        public override void ConfigureServices(MotteModuleContext context)
            => ModuleTrace.Events.Add($"{name}:configure");

        public override void PostConfigureServices(MotteModuleContext context)
            => ModuleTrace.Events.Add($"{name}:post");

        public override ValueTask OnPreApplicationInitializationAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:pre-init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnApplicationInitializationAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnPostApplicationInitializationAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:post-init");
            return ValueTask.CompletedTask;
        }

        public override ValueTask OnApplicationShutdownAsync(
            MotteApplicationContext context,
            CancellationToken cancellationToken)
        {
            ModuleTrace.Events.Add($"{name}:shutdown");
            return ValueTask.CompletedTask;
        }
    }
}
