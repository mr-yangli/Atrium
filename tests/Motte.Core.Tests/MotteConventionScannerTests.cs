using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Motte.Conventions;
using Motte.Identity;
using Motte.Modularity;
using Motte.QuickSql;
using Motte.Security;
using Xunit;

namespace Motte.Core.Tests;

/// <summary>
/// Covers the convention scan against throwaway compiled assemblies, so each case sees exactly the types it
/// asserts on instead of whatever else happens to live in the test book.
/// </summary>
public sealed class MotteConventionScannerTests
{
    [Fact]
    public void NameMatchedContractsAndCollectionContractsAreRegistered()
    {
        var services = new ServiceCollection();
        var report = MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                public interface IWidget { }
                public sealed class Widget : IWidget { }

                [MotteCollectionContract(ServiceLifetime.Singleton)]
                public interface ICollector { }
                public sealed class FirstCollector : ICollector { }
                public sealed class SecondCollector : ICollector { }
                """)] });

        Assert.Contains(services, static descriptor => descriptor.ServiceType.Name == "IWidget"
            && descriptor.ImplementationType?.Name == "Widget"
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Equal(2, services.Count(static descriptor => descriptor.ServiceType.Name == "ICollector"));
        Assert.All(
            services.Where(static descriptor => descriptor.ServiceType.Name == "ICollector"),
            descriptor => Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime));
        Assert.Contains(report.Registrations, static entry => entry.Rule == "collection");
        Assert.Contains(report.Registrations, static entry => entry.Rule == "name");
    }

    [Fact]
    public void CollectionImplementationsFollowDeclaredOrder()
    {
        var services = new ServiceCollection();
        MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                [MotteCollectionContract(ServiceLifetime.Scoped)]
                public interface ICollector { }

                [MotteRegisterServices(Order = 20)]
                public sealed class LaterCollector : ICollector { }

                [MotteRegisterServices(Order = 5)]
                public sealed class EarlierCollector : ICollector { }
                """)] });

        var order = services
            .Where(static descriptor => descriptor.ServiceType.Name == "ICollector")
            .Select(static descriptor => descriptor.ImplementationType!.Name)
            .ToArray();
        Assert.Equal(["EarlierCollector", "LaterCollector"], order);
    }

    [Fact]
    public void AmbiguousSingleServiceFailsAtComposition()
    {
        var services = new ServiceCollection();
        var exception = Assert.Throws<MotteModuleException>(() => MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using System;

                public interface IWidget { }

                [MotteRegisterServices(Services = [typeof(IWidget)])]
                public sealed class WidgetA : IWidget { }

                [MotteRegisterServices(Services = [typeof(IWidget)])]
                public sealed class WidgetB : IWidget { }
                """)] }));

        Assert.Contains("two implementations", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingRegistrationIsNotOverwrittenAndIgnoreIsHonoured()
    {
        var assembly = Compile("""
            using System;
            using Motte.Conventions;
            using Motte.Security;

            [MotteRegisterServices(Services = [typeof(IMotteCorrelationIdProvider)])]
            public sealed class ProbeCorrelationProvider : IMotteCorrelationIdProvider
            {
                public string CorrelationId => "probe";
                public IDisposable Change(string? correlationId) => null!;
            }

            [MotteRegisterServices(Ignore = true)]
            public sealed class IgnoredCorrelationProvider : IMotteCorrelationIdProvider
            {
                public string CorrelationId => "ignored";
                public IDisposable Change(string? correlationId) => null!;
            }
            """);
        var services = new ServiceCollection();
        // A host that registered the service first keeps its own choice, including an instance registration.
        services.AddSingleton<IMotteCorrelationIdProvider>(new MotteCorrelationIdProvider());

        var report = MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [assembly] });

        Assert.DoesNotContain(report.Registrations, static entry => entry.ServiceType == typeof(IMotteCorrelationIdProvider));
        Assert.Single(services, static descriptor => descriptor.ServiceType == typeof(IMotteCorrelationIdProvider));
    }

    [Fact]
    public void ContextDerivedTypesRegisterThemselves()
    {
        var services = new ServiceCollection();
        MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                public abstract class MotteDbContext { }
                public sealed class OrdersDbContext : MotteDbContext { }
                """)] });

        Assert.Contains(services, static descriptor => descriptor.ServiceType.Name == "OrdersDbContext"
            && descriptor.Lifetime == ServiceLifetime.Scoped);
    }

    [Fact]
    public void ScanIsIdempotentAndCanBeTurnedOff()
    {
        var assembly = Compile("""
            public interface IWidget { }
            public sealed class Widget : IWidget { }
            """);
        var services = new ServiceCollection();
        var first = MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [assembly] });
        var second = MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [assembly] });

        Assert.NotEmpty(first.Registrations);
        Assert.Empty(second.Registrations);
        Assert.Single(services, static descriptor => descriptor.ServiceType.Name == "IWidget");

        var off = new ServiceCollection();
        MotteConventionScanner.Register(
            off,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [assembly], IsEnabled = false });
        Assert.Empty(off);
    }

    [Fact]
    public void ApplicationCompositionRegistersByConventionAndPublishesTheReport()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddMotteApplication<ScannerProbeModule>();

        // The identity module no longer hand-registers its managers; the scan must produce them instead.
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IMotteUserManager)
            && descriptor.ImplementationType == typeof(MotteUserManager)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IMottePasswordHasher)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(MotteIdentityDbContext));
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IQuickSqlSchemaContributor)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(MotteConventionReport));
    }

    [DependsOn(typeof(MotteIdentityModule))]
    sealed class ScannerProbeModule : MotteModule;

    [Fact]
    public void DeclaredServiceMustActuallyBeImplemented()
    {
        var services = new ServiceCollection();
        var exception = Assert.Throws<MotteModuleException>(() => MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;

                public interface INotImplemented { }

                [MotteRegisterServices(Services = [typeof(INotImplemented)])]
                public sealed class Unrelated { }
                """)] }));

        Assert.Contains("does not implement", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AttributeWithoutAnExplicitListDoesNotPublishEveryImplementedInterface()
    {
        // The attribute states a lifetime and an order for the contracts the rules already find. Treating its
        // mere presence as "publish everything this type implements" registers IDisposable as a service, and
        // a class deriving from BackgroundService would register IHostedService — a job started by accident.
        var services = new ServiceCollection();
        MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using Microsoft.Extensions.DependencyInjection;
                using System;

                public interface IWidget { }
                public interface IIncidental { }

                [MotteRegisterServices(ServiceLifetime.Singleton, Order = 5)]
                public sealed class Widget : IWidget, IIncidental, IDisposable
                {
                    public void Dispose() { }
                }
                """)] });

        Assert.Single(services, static descriptor => descriptor.ServiceType.Name == "IWidget");
        Assert.DoesNotContain(services, static descriptor => descriptor.ServiceType.Name == "IIncidental");
        Assert.DoesNotContain(services, static descriptor => descriptor.ServiceType.Name == "IDisposable");
    }

    [Fact]
    public void ExplicitServiceListReplacesTheDiscoveredContracts()
    {
        var services = new ServiceCollection();
        MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                public interface IWidget { }
                public interface IReport { }

                [MotteRegisterServices(Services = [typeof(IReport)])]
                public sealed class Widget : IWidget, IReport { }
                """)] });

        Assert.Contains(services, static descriptor =>
            descriptor.ServiceType.Name == "IReport" && descriptor.ImplementationType?.Name == "Widget");
        Assert.DoesNotContain(services, static descriptor => descriptor.ServiceType.Name == "IWidget");
    }

    [Fact]
    public void InterfacesInheritedFromABaseClassAreNotPromotedToTheDerivedType()
    {
        var services = new ServiceCollection();
        MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                public interface IFromBase { }
                public interface IDerived { }

                public abstract class Base : IFromBase { }

                public sealed class Derived : Base, IDerived { }
                """)] });

        Assert.DoesNotContain(services, static descriptor =>
            descriptor.ServiceType.Name == "IFromBase" && descriptor.ImplementationType?.Name == "Derived");
        Assert.Contains(services, static descriptor =>
            descriptor.ServiceType.Name == "IDerived" && descriptor.ImplementationType?.Name == "Derived");
    }

    [Fact]
    public void ClassLifetimeConflictingWithACollectionContractFailsAtComposition()
    {
        // The contract decides how its implementations are consumed. Registering a scoped class into a
        // singleton collection either throws under ValidateScopes or silently captures its dependencies.
        var services = new ServiceCollection();
        var exception = Assert.Throws<MotteModuleException>(() => MotteConventionScanner.Register(
            services,
            typeof(MotteConventionScannerTests).Assembly,
            new MotteConventionDiscovery { Assemblies = [Compile("""
                using Motte.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                [MotteCollectionContract(ServiceLifetime.Singleton)]
                public interface ICollector { }

                [MotteRegisterServices(ServiceLifetime.Scoped)]
                public sealed class Collector : ICollector { }
                """)] }));
        Assert.Contains("lifetime", exception.Message, StringComparison.Ordinal);
    }

    static Assembly Compile(string source)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            $"MotteConventionProbes-{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            references.Append(MetadataReference.CreateFromFile(typeof(MotteCollectionContractAttribute).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(static d => d.ToString())));
        return Assembly.Load(stream.ToArray());
    }
}
