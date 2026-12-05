using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Atrium.Modularity;

namespace Atrium.Conventions;

/// <summary>
/// Registers types by naming and interface convention, once, during composition.
/// </summary>
/// <remarks>
/// <para>
/// Three rules are applied, and only these, so a scan result stays explainable: an interface carrying
/// <see cref="AtriumCollectionContractAttribute"/> collects its implementations as a service collection; an
/// interface named <c>I</c> plus the implementation name is registered as a single service; and a type
/// descending from <c>AtriumDbContext</c> registers itself, because contexts are resolved by their own type.
/// </para>
/// <para>
/// Anything already registered is left alone, which is what makes a host or module line an override rather
/// than a race. Ambiguity between two convention-derived implementations throws here instead of resolving to
/// whichever registration happened to come last.
/// </para>
/// </remarks>
public static class AtriumConventionScanner
{
    const string CoreAssemblyName = "Atrium.Core";
    const string ContextBaseName = "AtriumDbContext";

    /// <summary>Runs the scan and returns what it registered.</summary>
    public static AtriumConventionReport Register(
        IServiceCollection services,
        Assembly rootAssembly,
        AtriumConventionDiscovery? discovery = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(rootAssembly);

        discovery ??= new AtriumConventionDiscovery();
        var report = new AtriumConventionReport();
        if (!discovery.IsEnabled)
        {
            return report;
        }

        var assemblies = discovery.Assemblies is { } replacement
            ? [.. replacement]
            : ResolveScanSet(rootAssembly, discovery);
        report.ScannedAssemblies = [.. assemblies.Select(static assembly => assembly.GetName().Name ?? assembly.FullName ?? "?")];

        // Registration order is resolution priority for a collection, so candidates are collected first and
        // then written in declared order rather than in metadata order.
        var candidates = new List<Candidate>();
        foreach (var type in DiscoverTypes(assemblies))
        {
            Collect(type, candidates);
        }

        // Only what was registered before the scan counts as an override. If the live collection were
        // consulted per candidate, the first registration the scan itself made would hide every later one and
        // an ambiguous contract would never be reported.
        var explicitServices = services.Select(static descriptor => descriptor.ServiceType).ToHashSet();
        var claimed = new Dictionary<Type, Type>();
        foreach (var candidate in candidates
                     .Where(static candidate => !candidate.IsCollection)
                     .OrderBy(static candidate => candidate.Order)
                     .ThenBy(static candidate => candidate.Implementation.FullName, StringComparer.Ordinal))
        {
            if (claimed.TryGetValue(candidate.Contract, out var existing))
            {
                throw new AtriumModuleException(
                    $"Convention scan found two implementations for '{candidate.Contract.FullName}': " +
                    $"'{existing.FullName}' and '{candidate.Implementation.FullName}'. Register one explicitly or mark " +
                    $"the other with {nameof(AtriumRegisterServicesAttribute)}({nameof(AtriumRegisterServicesAttribute.Ignore)} = true).");
            }

            if (explicitServices.Contains(candidate.Contract))
            {
                continue;
            }

            claimed[candidate.Contract] = candidate.Implementation;
            services.Add(ServiceDescriptor.Describe(candidate.Contract, candidate.Implementation, candidate.Lifetime));
            report.Add(new AtriumConventionRegistration(
                candidate.Contract,
                candidate.Implementation,
                candidate.Lifetime,
                candidate.Rule));
        }

        foreach (var group in candidates
                     .Where(static candidate => candidate.IsCollection)
                     .GroupBy(static candidate => candidate.Contract))
        {
            foreach (var candidate in group
                         .OrderBy(static entry => entry.Order)
                         .ThenBy(static entry => entry.Implementation.FullName, StringComparer.Ordinal))
            {
                if (services.Any(descriptor => descriptor.ServiceType == candidate.Contract
                        && descriptor.ImplementationType == candidate.Implementation))
                {
                    continue;
                }

                services.Add(ServiceDescriptor.Describe(candidate.Contract, candidate.Implementation, candidate.Lifetime));
                report.Add(new AtriumConventionRegistration(
                    candidate.Contract,
                    candidate.Implementation,
                    candidate.Lifetime,
                    candidate.Rule));
            }
        }

        // Extensions run last and may add registrations of their own — a persistence package publishing default
        // repositories for the sessions this scan found cannot decide earlier, because it needs the scan result.
        // They are constructed here rather than resolved: the collection is still a list of descriptors, and an
        // extension that needed a service would fail in a way that reads like a container bug.
        foreach (var extension in candidates
                     .Where(static candidate => candidate.Contract == typeof(IAtriumConventionExtension))
                     .Select(static candidate => candidate.Implementation)
                     .Distinct())
        {
            ((IAtriumConventionExtension)(Activator.CreateInstance(extension)
                ?? throw new AtriumModuleException(
                    $"{extension.FullName} needs a public parameterless constructor to extend the convention scan.")))
                .AfterScan(services, report);
        }

        return report;
    }

    static void Collect(Type type, List<Candidate> candidates)
    {
        var attribute = type.GetCustomAttribute<AtriumRegisterServicesAttribute>();
        if (attribute?.Ignore is true)
        {
            return;
        }

        var lifetime = attribute?.Lifetime ?? ServiceLifetime.Scoped;
        var order = attribute?.Order ?? 0;
        // Only an explicit list widens what this type is a service for. An attribute that names a lifetime or
        // an order is a modifier on the normal rules, not a declaration that every interface the type happens
        // to implement — IDisposable, IHostedService through a base class — is a published contract.
        var explicitServices = attribute is { Services.Length: > 0 };
        var contracts = explicitServices
            ? attribute!.Services
            : [.. ImplementedInterfaces(type)];

        foreach (var contract in contracts)
        {
            if (!contract.IsAssignableFrom(type))
            {
                // A typo in an explicit Services list would otherwise surface as a container failure far
                // from the attribute that caused it.
                throw new AtriumModuleException(
                    $"'{type.FullName}' declares {nameof(AtriumRegisterServicesAttribute)} for " +
                    $"'{contract.FullName}', which it does not implement.");
            }

            if (CollectionLifetime(contract, out var collectionLifetime))
            {
                if (attribute is not null && attribute.Lifetime != collectionLifetime)
                {
                    // The contract decides how its implementations are consumed, so a class that asks for a
                    // different lifetime is contradicting the collection rather than itself: registering it
                    // silently would produce a singleton holding scoped dependencies, which either throws
                    // under scope validation in development or captures them in production.
                    throw new AtriumModuleException(
                        $"'{type.FullName}' declares {nameof(AtriumRegisterServicesAttribute)} " +
                        $"{attribute.Lifetime} for '{contract.FullName}', which is a " +
                        $"{nameof(AtriumCollectionContractAttribute)} of {collectionLifetime} lifetime. "
                        + "Remove the lifetime from the class or change the contract.");
                }

                // A collection contract expects every implementation, so two candidates are not ambiguity.
                candidates.Add(new Candidate(contract, type, collectionLifetime, IsCollection: true, order, "collection"));
                continue;
            }

            if (!explicitServices && !IsNameMatch(contract, type))
            {
                // Interfaces a type happens to implement (IDisposable, framework hooks) are not services.
                continue;
            }

            candidates.Add(new Candidate(contract, type, lifetime, IsCollection: false, order, "name"));
        }

        if (DerivesFromContext(type))
        {
            candidates.Add(new Candidate(type, type, lifetime, IsCollection: false, order, "context"));
        }
    }

    static bool CollectionLifetime(Type contract, out ServiceLifetime lifetime)
    {
        var attribute = contract.GetCustomAttribute<AtriumCollectionContractAttribute>(inherit: false);
        lifetime = attribute?.Lifetime ?? ServiceLifetime.Scoped;
        return attribute is not null;
    }

    static bool IsNameMatch(Type contract, Type implementation)
    {
        var name = implementation.Name;
        var generic = name.IndexOf('`');
        if (generic > 0)
        {
            // A generic implementation cannot be reached by a non-generic contract name.
            return false;
        }

        return string.Equals(contract.Name, "I" + name, StringComparison.Ordinal)
            || string.Equals(contract.Name, name, StringComparison.Ordinal);
    }

    static IEnumerable<Type> ImplementedInterfaces(Type type)
    {
        // Only contracts the type declares itself are considered: an inherited set belongs to the base
        // class, and promoting it here would register a derived type as a service nobody asked for. This is
        // what makes 'class Job : BackgroundService' not an IHostedService registration.
        var inherited = type.BaseType?.GetInterfaces() ?? [];
        return type.GetInterfaces()
            .Where(candidate => (candidate.IsPublic || candidate.IsNestedPublic)
                && !Array.Exists(inherited, baseContract => baseContract == candidate))
            .OrderBy(static candidate => candidate.FullName, StringComparer.Ordinal);
    }

    static bool DerivesFromContext(Type type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.Name == ContextBaseName)
            {
                return true;
            }
        }

        return false;
    }

    static List<Assembly> ResolveScanSet(Assembly rootAssembly, AtriumConventionDiscovery discovery)
    {
        var selected = new List<Assembly>();
        var seen = new HashSet<Assembly>();
        var pending = new Stack<Assembly>();
        pending.Push(rootAssembly);

        while (pending.Count != 0)
        {
            var assembly = pending.Pop();
            if (!seen.Add(assembly) || !IsCandidate(assembly, rootAssembly))
            {
                continue;
            }

            selected.Add(assembly);
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (Excluded(reference.Name) || reference.Name == CoreAssemblyName)
                {
                    continue;
                }

                try
                {
                    pending.Push(Assembly.Load(reference));
                }
                catch (Exception exception) when (exception is FileNotFoundException or BadImageFormatException or NotSupportedException)
                {
                    // A reference that cannot be loaded is not part of what this application can register.
                }
            }
        }

        foreach (var extra in discovery.AdditionalAssemblies)
        {
            if (seen.Add(extra))
            {
                selected.Add(extra);
            }
        }

        return [.. selected.OrderBy(static assembly => assembly.GetName().Name, StringComparer.Ordinal)];
    }

    static bool IsCandidate(Assembly assembly, Assembly rootAssembly)
    {
        if (ReferenceEquals(assembly, rootAssembly) || ReferenceEquals(assembly, typeof(AtriumConventionScanner).Assembly))
        {
            return true;
        }

        var name = assembly.GetName().Name;
        if (name is null || Excluded(name))
        {
            return false;
        }

        // A type can only implement an Atrium contract if its assembly references one, so anything that does
        // not is skipped without reading its metadata.
        return name.StartsWith("Atrium", StringComparison.Ordinal)
            || assembly.GetReferencedAssemblies().Any(static reference => reference.Name?.StartsWith("Atrium", StringComparison.Ordinal) == true);
    }

    static bool Excluded(string? name)
        // Only framework and test plumbing is skipped by name. Third-party data libraries (QuickSql, QuickId,
        // Quick.Redis) cannot implement an Atrium contract without referencing one, and IsCandidate rejects
        // those assemblies anyway — excluding them by prefix here would also silently drop a host library
        // named QuickNet.Domain, which is a much worse failure than reading metadata nobody registered.
        => name is null
        || name.StartsWith("System", StringComparison.Ordinal)
        || name.StartsWith("Microsoft", StringComparison.Ordinal)
        || name.StartsWith("netstandard", StringComparison.Ordinal)
        || name.StartsWith("WindowsBase", StringComparison.Ordinal)
        || name.StartsWith("xunit", StringComparison.Ordinal)
        || name.StartsWith("Newtonsoft", StringComparison.Ordinal);

    static IEnumerable<Type> DiscoverTypes(IEnumerable<Assembly> assemblies)
    {
        foreach (var assembly in assemblies)
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                // A single unloadable dependency must not remove the rest of the assembly from the scan.
                types = [.. exception.Types.OfType<Type>()];
            }

            foreach (var type in types
                         .Where(static candidate => candidate is { IsAbstract: false, IsGenericTypeDefinition: false, IsInterface: false }
                                                      && (candidate.IsPublic || candidate.IsNestedPublic)
                                                      && !candidate.IsValueType
                                                      && !candidate.ContainsGenericParameters)
                         .OrderBy(static candidate => candidate.FullName, StringComparer.Ordinal))
            {
                yield return type;
            }
        }
    }

    readonly record struct Candidate(
        Type Contract,
        Type Implementation,
        ServiceLifetime Lifetime,
        bool IsCollection,
        int Order,
        string Rule);
}
