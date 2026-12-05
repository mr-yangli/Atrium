using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Atrium.Conventions;
using Atrium.Identity;
using Atrium.Modularity;
using Atrium.QuickSql;
using Atrium.Security;
using Xunit;

namespace Atrium.Core.Tests;

/// <summary>
/// Covers the convention scan against throwaway compiled assemblies, so each case sees exactly the types it
/// asserts on instead of whatever else happens to live in the test book.
/// </summary>
public sealed class AtriumConventionScannerTests
{
    [Fact]
    public void NameMatchedContractsAndCollectionContractsAreRegistered()
    {
        var services = new ServiceCollection();
        var report = AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                public interface IWidget { }
                public sealed class Widget : IWidget { }

                [AtriumCollectionContract(ServiceLifetime.Singleton)]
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
        AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                [AtriumCollectionContract(ServiceLifetime.Scoped)]
                public interface ICollector { }

                [AtriumRegisterServices(Order = 20)]
                public sealed class LaterCollector : ICollector { }

                [AtriumRegisterServices(Order = 5)]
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
        var exception = Assert.Throws<AtriumModuleException>(() => AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using System;

                public interface IWidget { }

                [AtriumRegisterServices(Services = [typeof(IWidget)])]
                public sealed class WidgetA : IWidget { }

                [AtriumRegisterServices(Services = [typeof(IWidget)])]
                public sealed class WidgetB : IWidget { }
                """)] }));

        Assert.Contains("two implementations", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExistingRegistrationIsNotOverwrittenAndIgnoreIsHonoured()
    {
        var assembly = Compile("""
            using System;
            using Atrium.Conventions;
            using Atrium.Security;

            [AtriumRegisterServices(Services = [typeof(IAtriumCorrelationIdProvider)])]
            public sealed class ProbeCorrelationProvider : IAtriumCorrelationIdProvider
            {
                public string CorrelationId => "probe";
                public IDisposable Change(string? correlationId) => null!;
            }

            [AtriumRegisterServices(Ignore = true)]
            public sealed class IgnoredCorrelationProvider : IAtriumCorrelationIdProvider
            {
                public string CorrelationId => "ignored";
                public IDisposable Change(string? correlationId) => null!;
            }
            """);
        var services = new ServiceCollection();
        // A host that registered the service first keeps its own choice, including an instance registration.
        services.AddSingleton<IAtriumCorrelationIdProvider>(new AtriumCorrelationIdProvider());

        var report = AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [assembly] });

        Assert.DoesNotContain(report.Registrations, static entry => entry.ServiceType == typeof(IAtriumCorrelationIdProvider));
        Assert.Single(services, static descriptor => descriptor.ServiceType == typeof(IAtriumCorrelationIdProvider));
    }

    [Fact]
    public void ContextDerivedTypesRegisterThemselves()
    {
        var services = new ServiceCollection();
        AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                public abstract class AtriumDbContext { }
                public sealed class OrdersDbContext : AtriumDbContext { }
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
        var first = AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [assembly] });
        var second = AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [assembly] });

        Assert.NotEmpty(first.Registrations);
        Assert.Empty(second.Registrations);
        Assert.Single(services, static descriptor => descriptor.ServiceType.Name == "IWidget");

        var off = new ServiceCollection();
        AtriumConventionScanner.Register(
            off,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [assembly], IsEnabled = false });
        Assert.Empty(off);
    }

    [Fact]
    public void ApplicationCompositionRegistersByConventionAndPublishesTheReport()
    {
        var services = new ServiceCollection();
        services.AddSingleton(TimeProvider.System);
        services.AddAtriumApplication<ScannerProbeModule>();

        // The identity module no longer hand-registers its managers; the scan must produce them instead.
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IAtriumUserManager)
            && descriptor.ImplementationType == typeof(AtriumUserManager)
            && descriptor.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IAtriumPasswordHasher)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(AtriumIdentityDbContext));
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(IQuickSqlSchemaContributor)
            && descriptor.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, static descriptor => descriptor.ServiceType == typeof(AtriumConventionReport));
    }

    [DependsOn(typeof(AtriumIdentityModule))]
    sealed class ScannerProbeModule : AtriumModule;

    [Fact]
    public void DeclaredServiceMustActuallyBeImplemented()
    {
        var services = new ServiceCollection();
        var exception = Assert.Throws<AtriumModuleException>(() => AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;

                public interface INotImplemented { }

                [AtriumRegisterServices(Services = [typeof(INotImplemented)])]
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
        AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using Microsoft.Extensions.DependencyInjection;
                using System;

                public interface IWidget { }
                public interface IIncidental { }

                [AtriumRegisterServices(ServiceLifetime.Singleton, Order = 5)]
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
        AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                public interface IWidget { }
                public interface IReport { }

                [AtriumRegisterServices(Services = [typeof(IReport)])]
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
        AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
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
        var exception = Assert.Throws<AtriumModuleException>(() => AtriumConventionScanner.Register(
            services,
            typeof(AtriumConventionScannerTests).Assembly,
            new AtriumConventionDiscovery { Assemblies = [Compile("""
                using Atrium.Conventions;
                using Microsoft.Extensions.DependencyInjection;

                [AtriumCollectionContract(ServiceLifetime.Singleton)]
                public interface ICollector { }

                [AtriumRegisterServices(ServiceLifetime.Scoped)]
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
            $"AtriumConventionProbes-{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview))],
            references.Append(MetadataReference.CreateFromFile(typeof(AtriumCollectionContractAttribute).Assembly.Location)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics.Select(static d => d.ToString())));
        return Assembly.Load(stream.ToArray());
    }
}
