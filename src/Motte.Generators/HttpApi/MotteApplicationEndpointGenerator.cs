using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Motte.Generators.HttpApi;

/// <summary>Emits route mappings for generated application-service endpoints, so the HTTP surface comes from declarations the compiler can check rather than reflection at startup.</summary>
[Generator(LanguageNames.CSharp)]
public sealed class MotteApplicationEndpointGenerator : IIncrementalGenerator
{
    private const string ApplicationServiceMetadataName = "Motte.AspNetCore.HttpApi.IApplicationService";
    private const string RouteAttributeMetadataName = "Motte.AspNetCore.HttpApi.MotteRouteAttribute";
    private const string ApiOperationMetadataName = "Motte.AspNetCore.HttpApi.MotteApiOperationAttribute";
    private const string PayloadProtectionMetadataName = "Motte.AspNetCore.HttpApi.MottePayloadProtectionAttribute";
    private const string RateLimitMetadataName = "Motte.AspNetCore.HttpApi.MotteRateLimitAttribute";
    private const string IdempotentMetadataName = "Motte.AspNetCore.HttpApi.MotteIdempotentAttribute";
    private const string DisableAuditingMetadataName = "Motte.AuditLogging.DisableMotteAuditingAttribute";
    private const string UnitOfWorkMetadataName = "Motte.AspNetCore.HttpApi.MotteUnitOfWorkAttribute";
    private const string FromRouteMetadataName = "Microsoft.AspNetCore.Mvc.FromRouteAttribute";
    private const string FromQueryMetadataName = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string FromBodyMetadataName = "Microsoft.AspNetCore.Mvc.FromBodyAttribute";
    private const string FromServicesMetadataName = "Microsoft.AspNetCore.Mvc.FromServicesAttribute";
    private const string AuthorizeMetadataName = "Microsoft.AspNetCore.Authorization.AuthorizeAttribute";
    private const string AllowAnonymousMetadataName = "Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute";
    private const string CancellationTokenMetadataName = "System.Threading.CancellationToken";
    private const string GeneratedSourceHintName = "MotteApplicationEndpointRegistration.g.cs";

    private static readonly DiagnosticDescriptor InvalidService = new(
        "MOTTEAPI001",
        "Application service endpoint is invalid",
        "Application service '{0}' cannot generate endpoint '{1}': {2}",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DuplicateRoute = new(
        "MOTTEAPI002",
        "Duplicate application service route",
        "HTTP route '{0} {1}' is declared by more than one application service method",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidParameter = new(
        "MOTTEAPI003",
        "Application service parameter binding is invalid",
        "Parameter '{0}' on application service method '{1}' must have exactly one supported binding attribute (FromRoute, FromQuery, FromBody, or FromServices), or be a CancellationToken",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidPayloadProtection = new(
        "MOTTEAPI004",
        "Payload protection requires a JSON body",
        "Application service endpoint '{0}' cannot use payload protection without one FromBody parameter",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidRateLimit = new(
        "MOTTEAPI005",
        "Rate limit policy name is invalid",
        "Application service endpoint '{0}' must specify a non-empty rate-limit policy name",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnenforceableValidation = new(
        "MOTTEAPI007",
        "Parameter validation attribute cannot be generated",
        "The validation attribute '{0}' on parameter '{1}' has an argument of kind '{2}' that cannot be emitted, so the annotation could not be enforced",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidUnitOfWork = new(
        "MOTTEAPI006",
        "Unit of work declaration cannot be generated",
        "Application service method '{0}' sets the unit of work option '{1}' with an argument of unsupported kind '{2}'",
        "Motte.HttpApi",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>Registers the pipeline. Inputs are declared by predicate instead of attribute display name, because an alias such as <c>Http = Motte.Http</c> makes a name-based match silently drop every endpoint — a failure that is invisible until a route 404s in production.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var serviceTypes = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is InterfaceDeclarationSyntax,
                static (syntaxContext, cancellationToken) =>
                    syntaxContext.SemanticModel.GetDeclaredSymbol(syntaxContext.Node, cancellationToken)
                    as INamedTypeSymbol)
            .Where(static symbol => symbol is not null)
            .Select(static (symbol, _) => symbol!);

        context.RegisterSourceOutput(
            serviceTypes.Collect().Combine(context.CompilationProvider),
            static (productionContext, input) =>
                Generate(productionContext, input.Right, input.Left));
    }

    private static void Generate(
        SourceProductionContext context,
        Compilation compilation,
        ImmutableArray<INamedTypeSymbol> candidates)
    {
        var applicationService = compilation.GetTypeByMetadataName(ApplicationServiceMetadataName);
        var routeAttribute = compilation.GetTypeByMetadataName(RouteAttributeMetadataName);
        if (applicationService is null || routeAttribute is null)
        {
            return;
        }

        var uniqueTypes = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var endpoints = new List<EndpointModel>();

        // Contracts that some application service inherits are shared operation declarations, not services of
        // their own: an interface carrying [MotteRoute] for its implementers must not be reported as a
        // misconfigured service, because its routes are generated through the service that inherits it. The
        // original definition is recorded too, so an open generic base matches its constructed use.
        var inheritedContracts = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var candidate in candidates)
        {
            if (!candidate.AllInterfaces.Any(type => SymbolEqualityComparer.Default.Equals(type, applicationService)))
            {
                continue;
            }

            foreach (var contract in candidate.AllInterfaces)
            {
                inheritedContracts.Add(contract);
                inheritedContracts.Add(contract.OriginalDefinition);
            }
        }

        foreach (var serviceType in candidates)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (!uniqueTypes.Add(serviceType))
            {
                continue;
            }

            var serviceMethods = GetServiceMethods(serviceType).ToArray();
            var isApplicationService = serviceType.AllInterfaces.Any(
                type => SymbolEqualityComparer.Default.Equals(type, applicationService));
            if (!isApplicationService)
            {
                if (inheritedContracts.Contains(serviceType))
                {
                    // A base contract, mapped through the services that inherit it.
                    continue;
                }

                foreach (var method in serviceMethods.Where(method =>
                             method.GetAttributes().Any(attribute =>
                                 SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, routeAttribute))))
                {
                    ReportInvalidService(context, serviceType, method, "the interface must implement IApplicationService");
                }

                continue;
            }

            foreach (var method in serviceMethods)
            {
                var routeData = method.GetAttributes()
                    .FirstOrDefault(attribute =>
                        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, routeAttribute));
                if (routeData is null)
                {
                    continue;
                }

                if (routeData.ConstructorArguments.Length != 2
                    || routeData.ConstructorArguments[0].Value is not string httpMethod
                    || routeData.ConstructorArguments[1].Value is not string routeTemplate
                    || string.IsNullOrWhiteSpace(httpMethod)
                    || string.IsNullOrWhiteSpace(routeTemplate)
                    || !IsValidHttpMethod(httpMethod))
                {
                    ReportInvalidService(context, serviceType, method, "the route attribute must specify a supported HTTP method and a non-empty template");
                    continue;
                }

                if (!IsAccessibleService(serviceType))
                {
                    ReportInvalidService(context, serviceType, method, "the service interface must be non-generic and accessible to generated code");
                    continue;
                }

                if (!IsSupportedMethod(compilation, method, out var payloadType, out var isApplicationResult))
                {
                    ReportInvalidService(context, serviceType, method, "the method must be non-generic, return Task/ValueTask, and not return a raw IResult");
                    continue;
                }

                var parameters = new List<ParameterModel>();
                var validParameters = true;
                var bodyParameterCount = 0;
                var rateLimitAttribute = method.GetAttributes()
                    .FirstOrDefault(attribute =>
                        attribute.AttributeClass?.ToDisplayString() == RateLimitMetadataName);
                var rateLimitPolicy = rateLimitAttribute?.ConstructorArguments
                    .ElementAtOrDefault(0).Value as string;
                if (rateLimitAttribute is not null && string.IsNullOrWhiteSpace(rateLimitPolicy))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidRateLimit,
                        method.Locations.FirstOrDefault(static location => location.IsInSource),
                        method.Name));
                    continue;
                }

                var usesPayloadProtection = method.GetAttributes().Any(
                    attribute => attribute.AttributeClass?.ToDisplayString() == PayloadProtectionMetadataName);
                foreach (var parameter in method.Parameters)
                {
                    if (parameter.RefKind != RefKind.None)
                    {
                        validParameters = false;
                        ReportInvalidParameter(context, parameter, method);
                        continue;
                    }

                    var binding = GetParameterBinding(parameter);
                    if (IsCancellationToken(parameter.Type))
                    {
                        if (binding.Kind != BindingKind.None)
                        {
                            validParameters = false;
                            ReportInvalidParameter(context, parameter, method);
                        }

                        parameters.Add(new ParameterModel(
                            parameter,
                            BindingKind.CancellationToken,
                            null,
                            FormatDefaultValue(parameter)));
                        continue;
                    }

                    if (binding.Kind == BindingKind.None)
                    {
                        validParameters = false;
                        ReportInvalidParameter(context, parameter, method);
                        continue;
                    }

                    if (binding.Kind == BindingKind.Body)
                    {
                        bodyParameterCount++;
                    }

                    parameters.Add(new ParameterModel(
                        parameter,
                        binding.Kind,
                        binding.Name,
                        FormatDefaultValue(parameter)));
                }

                var routeParametersMatch = RouteParametersMatch(routeTemplate, parameters, out var validRouteTemplate);
                if (!validRouteTemplate)
                {
                    ReportInvalidService(context, serviceType, method, "the route template contains malformed parameter braces");
                    continue;
                }

                if (!validParameters || bodyParameterCount > 1 || !routeParametersMatch)
                {
                    if (bodyParameterCount > 1 || !routeParametersMatch)
                    {
                        ReportInvalidService(context, serviceType, method, "route placeholders must match FromRoute parameters, and a method may have at most one FromBody parameter");
                    }

                    continue;
                }

                if (usesPayloadProtection && bodyParameterCount != 1)
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        InvalidPayloadProtection,
                        method.Locations.FirstOrDefault(static location => location.IsInSource),
                        method.Name));
                    continue;
                }

                endpoints.Add(new EndpointModel(
                    serviceType,
                    method,
                    httpMethod.ToUpperInvariant(),
                    routeTemplate,
                    parameters,
                    payloadType,
                    isApplicationResult,
                    routeData.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                        ?? method.Locations.FirstOrDefault(static location => location.IsInSource)));
            }
        }

        var duplicateFound = false;
        foreach (var group in endpoints
                     .GroupBy(
                         static endpoint => endpoint.HttpMethod + "\n" + endpoint.RouteTemplate,
                         StringComparer.OrdinalIgnoreCase)
                     .Where(static group => group.Count() > 1))
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            duplicateFound = true;
            var separator = group.Key.IndexOf('\n');
            var httpMethod = group.Key.Substring(0, separator);
            var route = group.Key.Substring(separator + 1);
            foreach (var endpoint in group)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DuplicateRoute,
                    endpoint.Location,
                    httpMethod,
                    route));
            }
        }

        if (duplicateFound || endpoints.Count == 0)
        {
            return;
        }

        var orderedEndpoints = endpoints
            .OrderBy(static endpoint => endpoint.HttpMethod, StringComparer.Ordinal)
            .ThenBy(static endpoint => endpoint.RouteTemplate, StringComparer.Ordinal)
            .ThenBy(
                static endpoint => endpoint.ServiceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                StringComparer.Ordinal)
            .ThenBy(static endpoint => endpoint.Method.Name, StringComparer.Ordinal)
            .ToArray();
        var occupiedIdentifiers = new HashSet<string>(
            orderedEndpoints.SelectMany(static endpoint => endpoint.Parameters)
                .Select(static parameter => parameter.Symbol.Name),
            StringComparer.Ordinal);
        var endpointRouteBuilderName = GetUniqueIdentifier("__motteEndpoints", occupiedIdentifiers);
        var source = new StringBuilder()
            .AppendLine("// <auto-generated />")
            .AppendLine("#pragma warning disable CS1591 // generated surface is documented by the source it reflects")
            .AppendLine("#nullable enable")
            .AppendLine("using Microsoft.AspNetCore.Builder;")
            .AppendLine("using Microsoft.AspNetCore.Http;")
            .AppendLine("namespace Motte.AspNetCore.HttpApi;")
            .AppendLine()
            .Append("public static class MotteGenerated")
            .Append(GeneratorIdentifiers.ForAssembly(compilation.AssemblyName))
            .AppendLine("ApplicationEndpointExtensions")
            .AppendLine("{")
            .AppendLine("    /// <summary>Maps application service endpoints discovered by the Motte source generator.</summary>")
            .Append("    public static global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder Map")
            .Append(GeneratorIdentifiers.ForAssembly(compilation.AssemblyName))
            .AppendLine("ApplicationEndpoints(")
            .Append("        this global::Microsoft.AspNetCore.Routing.IEndpointRouteBuilder ")
            .Append(endpointRouteBuilderName)
            .AppendLine(")")
            .AppendLine("    {")
            .Append("        global::System.ArgumentNullException.ThrowIfNull(")
            .Append(endpointRouteBuilderName)
            .AppendLine(");");

        for (var index = 0; index < orderedEndpoints.Length; index++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            AppendEndpoint(context, source, orderedEndpoints[index], index, endpointRouteBuilderName, occupiedIdentifiers);
        }

        source.Append("        return ")
            .Append(endpointRouteBuilderName)
            .AppendLine(";")
            .AppendLine("    }")
            .AppendLine("}");
        context.AddSource(GeneratedSourceHintName, SourceText.From(source.ToString(), Encoding.UTF8));
    }


    private static IEnumerable<IMethodSymbol> GetServiceMethods(INamedTypeSymbol serviceType)
    {
        // A contract commonly declares its routes on a base it inherits (the CRUD-shaped case). Reading only
        // the members declared here drops those endpoints without a word: no route is mapped, no diagnostic
        // is reported, and the caller meets a 404 that looks like a routing bug.
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var declaringType in ContractHierarchy(serviceType))
        {
            foreach (var method in declaringType.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary
                    || !IsDeclaredContract(declaringType)
                    || !seen.Add(method.OriginalDefinition))
                {
                    continue;
                }

                yield return method;
            }
        }
    }

    /// <summary>The service contract itself, then every interface it inherits.</summary>
    static IEnumerable<INamedTypeSymbol> ContractHierarchy(INamedTypeSymbol serviceType)
    {
        yield return serviceType;
        foreach (var contract in serviceType.AllInterfaces)
        {
            yield return contract;
        }
    }

    /// <summary>
    /// Whether methods of this contract may become endpoints at all.
    /// </summary>
    /// <remarks>
    /// A base interface with type parameters is fine — <c>AllInterfaces</c> hands over the constructed type, so
    /// the members already carry the derived contract's substitutions — but an inaccessible or erroneous one
    /// cannot be named from generated code, and reporting each of its methods as invalid would bury the real
    /// problem in repeated diagnostics.
    /// </remarks>
    static bool IsDeclaredContract(INamedTypeSymbol contract)
        => contract.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
            && !contract.IsUnboundGenericType
            && !contract.TypeArguments.Any(static argument => argument.TypeKind == TypeKind.Error);

    private static bool IsAccessibleService(INamedTypeSymbol serviceType)
    {
        if (serviceType.Arity != 0)
        {
            return false;
        }

        for (var current = serviceType; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
            {
                return false;
            }

            if (current.Arity != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSupportedMethod(
        Compilation compilation,
        IMethodSymbol method,
        out ITypeSymbol? payloadType,
        out bool isApplicationResult)
    {
        payloadType = null;
        isApplicationResult = false;
        if (method.IsStatic || method.IsGenericMethod)
        {
            return false;
        }

        if (method.ReturnType is not INamedTypeSymbol returnType)
        {
            return false;
        }

        var metadataName = returnType.OriginalDefinition.ToDisplayString();
        if (metadataName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
        {
            return !returnType.IsGenericType;
        }

        if (metadataName is not ("System.Threading.Tasks.Task<TResult>"
            or "System.Threading.Tasks.ValueTask<TResult>"))
        {
            return false;
        }

        payloadType = returnType.TypeArguments[0];
        var resultDefinition = (payloadType as INamedTypeSymbol)?.OriginalDefinition.ToDisplayString();

        // Both result shapes map a failure onto an error status; the valueless one carries no data.
        isApplicationResult = resultDefinition
            is "Motte.Results.MotteResult<T>"
            or "Motte.Results.MotteResult";
        var httpResult = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.IResult");
        if (httpResult is not null
            && (SymbolEqualityComparer.Default.Equals(payloadType, httpResult)
                || payloadType is INamedTypeSymbol payloadNamedType
                && payloadNamedType.AllInterfaces.Any(
                    type => SymbolEqualityComparer.Default.Equals(type, httpResult))))
        {
            return false;
        }

        return true;
    }

    private static (BindingKind Kind, string? Name) GetParameterBinding(IParameterSymbol parameter)
    {
        var candidates = parameter.GetAttributes()
            .Select(static attribute => (attribute.AttributeClass?.ToDisplayString(), attribute))
            .Where(static pair => pair.Item1 is FromRouteMetadataName
                or FromQueryMetadataName
                or FromBodyMetadataName
                or FromServicesMetadataName)
            .ToArray();

        if (candidates.Length != 1)
        {
            return (BindingKind.None, null);
        }

        var attributeName = candidates[0].Item1;
        if (attributeName == FromBodyMetadataName)
        {
            return (BindingKind.Body, null);
        }

        if (attributeName == FromServicesMetadataName)
        {
            return (BindingKind.Services, null);
        }

        var kind = attributeName == FromRouteMetadataName
            ? BindingKind.Route
            : BindingKind.Query;
        var bindingAttribute = candidates[0].attribute;
        var name = bindingAttribute.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "Name")
            .Value.Value as string;

        return (kind, string.IsNullOrEmpty(name) ? parameter.Name : name);
    }

    private static bool IsCancellationToken(ITypeSymbol type)
        => type.ToDisplayString() == CancellationTokenMetadataName;

    private static bool RouteParametersMatch(
        string routeTemplate,
        List<ParameterModel> parameters,
        out bool validRouteTemplate)
    {
        validRouteTemplate = TryGetRouteParameterNames(routeTemplate, out var routeNames);
        if (!validRouteTemplate)
        {
            return false;
        }

        var boundRouteNames = new HashSet<string>(parameters
            .Where(static parameter => parameter.BindingKind == BindingKind.Route)
            .Select(static parameter => parameter.BindingName!)
            , StringComparer.OrdinalIgnoreCase);

        return routeNames.SetEquals(boundRouteNames);
    }

    private static bool TryGetRouteParameterNames(
        string routeTemplate,
        out HashSet<string> names)
    {
        names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < routeTemplate.Length; index++)
        {
            if (routeTemplate[index] == '{'
                && index + 1 < routeTemplate.Length
                && routeTemplate[index + 1] == '{')
            {
                index++;
                continue;
            }

            if (routeTemplate[index] == '}'
                && index + 1 < routeTemplate.Length
                && routeTemplate[index + 1] == '}')
            {
                index++;
                continue;
            }

            if (routeTemplate[index] == '}')
            {
                return false;
            }

            if (routeTemplate[index] != '{')
            {
                continue;
            }

            var closingBrace = -1;
            var constraintDepth = 0;
            var nameEnd = -1;
            for (var cursor = index + 1; cursor < routeTemplate.Length; cursor++)
            {
                var character = routeTemplate[cursor];
                if (character == '(')
                {
                    constraintDepth++;
                }
                else if (character == ')')
                {
                    if (constraintDepth == 0)
                    {
                        return false;
                    }

                    constraintDepth--;
                }
                else if (constraintDepth == 0 && character is (':' or '=') && nameEnd < 0)
                {
                    nameEnd = cursor;
                }
                else if (constraintDepth == 0 && character == '}')
                {
                    closingBrace = cursor;
                    break;
                }
            }

            if (closingBrace < 0 || constraintDepth != 0)
            {
                return false;
            }

            var nameLength = (nameEnd < 0 ? closingBrace : nameEnd) - index - 1;
            var name = routeTemplate.Substring(index + 1, nameLength);
            name = name.TrimStart('*').TrimEnd('?');
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
            {
                return false;
            }

            index = closingBrace;
        }

        return true;
    }

    private static bool IsValidHttpMethod(string httpMethod)
        => httpMethod.All(static character =>
            character <= 0x7f
            && (char.IsLetterOrDigit(character) || "!#$%&'*+-.^_`|~".IndexOf(character) >= 0));

    private static void ReportInvalidService(
        SourceProductionContext context,
        INamedTypeSymbol serviceType,
        IMethodSymbol method,
        string reason)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            InvalidService,
            method.Locations.FirstOrDefault(static location => location.IsInSource),
            serviceType.ToDisplayString(),
            method.Name,
            reason));
    }

    private static void ReportInvalidParameter(
        SourceProductionContext context,
        IParameterSymbol parameter,
        IMethodSymbol method)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            InvalidParameter,
            parameter.Locations.FirstOrDefault(static location => location.IsInSource),
            parameter.Name,
            method.Name));
    }

    private static void AppendEndpoint(
        SourceProductionContext context,
        StringBuilder source,
        EndpointModel endpoint,
        int index,
        string endpointRouteBuilderName,
        HashSet<string> occupiedIdentifiers)
    {
        var localName = GetUniqueIdentifier("motteEndpoint" + index, occupiedIdentifiers);
        var httpContextName = GetUniqueIdentifier("motteHttpContext" + index, occupiedIdentifiers);
        var serviceName = GetUniqueIdentifier("motteService" + index, occupiedIdentifiers);
        var valueName = GetUniqueIdentifier("motteValue" + index, occupiedIdentifiers);
        var resultName = GetUniqueIdentifier("motteResult" + index, occupiedIdentifiers);
        source.Append("        var ")
            .Append(localName)
            .Append(" = ")
            .Append(endpointRouteBuilderName)
            .Append(".MapMethods(")
            .Append(SymbolDisplay.FormatLiteral(endpoint.RouteTemplate, quote: true))
            .Append(", new[] { ")
            .Append(SymbolDisplay.FormatLiteral(endpoint.HttpMethod, quote: true))
            .Append(" }, ")
            .Append("async (global::Microsoft.AspNetCore.Http.HttpContext ")
            .Append(httpContextName);

        foreach (var parameter in endpoint.Parameters)
        {
            source.Append(", ");
            AppendBoundParameter(source, parameter);
        }

        source.AppendLine(") =>")
            .AppendLine("        {");

        var validationParameters = endpoint.Parameters
            .Where(static parameter => parameter.BindingKind is BindingKind.Route or BindingKind.Query or BindingKind.Body)
            .ToArray();
        if (validationParameters.Length > 0)
        {
            var cancellationToken = endpoint.Parameters
                .FirstOrDefault(static parameter => parameter.BindingKind == BindingKind.CancellationToken);
            var cancellationTokenExpression = cancellationToken is null
                ? httpContextName + ".RequestAborted"
                : EscapeIdentifier(cancellationToken.Symbol.Name);

            foreach (var parameter in validationParameters)
            {
                AppendParameterValidation(
                    context,
                    source,
                    parameter,
                    httpContextName,
                    cancellationTokenExpression);
            }
        }

        source.Append("            var ")
            .Append(serviceName)
            .Append(" = global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<")
            .Append(endpoint.ServiceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
            .Append(">(")
            .Append(httpContextName)
            .AppendLine(".RequestServices);");

        var arguments = string.Join(
            ", ",
            endpoint.Parameters.Select(static parameter => EscapeIdentifier(parameter.Symbol.Name)));
        var invocation = serviceName + "." + EscapeIdentifier(endpoint.Method.Name) + "(" + arguments + ")";
        if (endpoint.PayloadType is null)
        {
            source.Append("            await ")
                .Append(invocation)
                .AppendLine(".ConfigureAwait(false);")
                .AppendLine("            return global::Microsoft.AspNetCore.Http.Results.Json(")
                .Append("                global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>.Succeeded(null, ")
                .Append(httpContextName)
                .AppendLine(".TraceIdentifier));");
        }
        else if (endpoint.IsApplicationResult)
        {
            source.Append("            var ")
                .Append(resultName)
                .Append(" = await ")
                .Append(invocation)
                .AppendLine(".ConfigureAwait(false);")
                .Append("            return global::Motte.AspNetCore.Http.MotteApiResultExtensions.ToApiResult(")
                .Append(resultName)
                .Append(", ")
                .Append(httpContextName)
                .AppendLine(");");
        }
        else
        {
            source.Append("            var ")
                .Append(valueName)
                .Append(" = await ")
                .Append(invocation)
                .AppendLine(".ConfigureAwait(false);")
                .AppendLine("            return global::Microsoft.AspNetCore.Http.Results.Json(")
                .Append("                global::Motte.AspNetCore.Http.MotteApiEnvelope<")
                .Append(endpoint.PayloadType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
                .Append(">.Succeeded(")
                .Append(valueName)
                .Append(", ")
                .Append(httpContextName)
                .AppendLine(".TraceIdentifier));");
        }

        source.AppendLine("        });")
            .Append("        ")
            .Append(localName)
            .Append(".WithName(")
            .Append(SymbolDisplay.FormatLiteral(endpoint.HttpMethod + " " + endpoint.RouteTemplate, quote: true))
            .AppendLine(");");

        // Every generated endpoint runs inside a unit of work by convention, and names the service method
        // behind it. Both are declared here rather than configured by the host, because only the generator
        // knows which service and method a route leads to.
        source.Append("        ")
            .Append(localName)
            .AppendLine(".AddEndpointFilter<global::Motte.AspNetCore.HttpApi.MotteUnitOfWorkEndpointFilter>();")
            .Append("        ")
            .Append(localName)
            .Append(".WithMetadata(new global::Motte.AspNetCore.HttpApi.MotteApplicationServiceMetadata(typeof(")
            .Append(endpoint.ServiceType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))
            .Append("), ")
            .Append(SymbolDisplay.FormatLiteral(endpoint.Method.Name, quote: true))
            .AppendLine("));");
        AppendUnitOfWorkMetadata(context, source, endpoint, localName);

        var rateLimitAttribute = GetAttributes(endpoint.Method, RateLimitMetadataName).FirstOrDefault();
        if (rateLimitAttribute?.ConstructorArguments.ElementAtOrDefault(0).Value is string rateLimitPolicy)
        {
            source.Append("        ")
                .Append(localName)
                .Append(".RequireRateLimiting(")
                .Append(SymbolDisplay.FormatLiteral(rateLimitPolicy, quote: true))
                .AppendLine(");");
        }

        if (GetAttributes(endpoint.Method, IdempotentMetadataName).Count > 0)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".WithMetadata(new global::Motte.AspNetCore.HttpApi.MotteIdempotentAttribute());");
        }

        AppendOpenApiMetadata(source, endpoint, localName);

        if (GetAttributes(endpoint.Method, PayloadProtectionMetadataName).Count > 0)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".WithMetadata(new global::Motte.AspNetCore.HttpApi.MottePayloadProtectionAttribute());");
        }

        var authorizations = GetAttributes(endpoint.Method, AuthorizeMetadataName);
        if (endpoint.Method.ContainingType is { } declaringType
            && !SymbolEqualityComparer.Default.Equals(declaringType, endpoint.ServiceType))
        {
            // The route came from a base contract, and so does the guard that belongs with it. Note that
            // Microsoft.AspNetCore.Authorization.AuthorizeAttribute cannot be applied to an interface at all
            // (CS0592), so a contract-wide policy is declared per method; this picks up attributes on the
            // interface that declared the method, which is where an inherited route's policy lives.
            authorizations.AddRange(GetAttributes(declaringType, AuthorizeMetadataName));
        }
        if (authorizations.Count > 0)
        {
            foreach (var authorize in authorizations)
            {
                source.Append("        ")
                    .Append(localName)
                    .Append(".RequireAuthorization(")
                    .Append(FormatAuthorizeAttribute(authorize))
                    .AppendLine(");");
            }
        }

        if (GetAttributes(endpoint.Method, AllowAnonymousMetadataName).Count > 0
            || GetAttributes(endpoint.ServiceType, AllowAnonymousMetadataName).Count > 0)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".WithMetadata(new global::Microsoft.AspNetCore.Authorization.AllowAnonymousAttribute());");
        }

        // The audit middleware decides from endpoint metadata alone, so an application service marked
        // [DisableMotteAuditing] would keep being captured in full — request parameters and response body
        // included — unless the declaration is carried onto the endpoint it generates for. The type is
        // referenced from the generated file only when the service actually used the attribute, so a host
        // without the audit package never sees the name.
        var disableAuditing = GetAttributes(endpoint.Method, DisableAuditingMetadataName).Count > 0
            || GetAttributes(endpoint.ServiceType, DisableAuditingMetadataName).Count > 0
            || (endpoint.Method.ContainingType is { } auditedDeclaringType
                && !SymbolEqualityComparer.Default.Equals(auditedDeclaringType, endpoint.ServiceType)
                && GetAttributes(auditedDeclaringType, DisableAuditingMetadataName).Count > 0);
        if (disableAuditing)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".WithMetadata(new global::Motte.AuditLogging.DisableMotteAuditingAttribute());");
        }
    }

    /// <summary>
    /// Emits the unit of work override for an endpoint, taken from the method or, failing that, from the
    /// service interface it belongs to.
    /// </summary>
    private static void AppendUnitOfWorkMetadata(
        SourceProductionContext context,
        StringBuilder source,
        EndpointModel endpoint,
        string localName)
    {
        var attribute = GetAttributes(endpoint.Method, UnitOfWorkMetadataName).FirstOrDefault();

        // The service interface is the fallback whether or not it declares the method itself: an override on
        // an inherited method wins, and otherwise the interface's own choice applies.
        attribute ??= GetAttributes(endpoint.ServiceType, UnitOfWorkMetadataName).FirstOrDefault();

        if (attribute is null)
        {
            // Without the attribute the endpoint follows the convention; the filter reads that from options.
            return;
        }

        var properties = new List<string>();
        foreach (var argument in attribute.NamedArguments)
        {
            if (!TryFormatNamedArgument(argument.Value, out var literal))
            {
                // An argument that cannot be written out is a refused declaration, not a skipped one: leaving
                // it out would run the endpoint with a boundary nobody asked for, which is exactly the kind of
                // silently ignored option this framework forbids.
                context.ReportDiagnostic(Diagnostic.Create(
                    InvalidUnitOfWork,
                    endpoint.Location,
                    endpoint.Method.Name,
                    argument.Key,
                    argument.Value.Kind));
                continue;
            }

            properties.Add(argument.Key + " = " + literal);
        }

        // Emitted even with no properties set: the bare attribute is an explicit request for a unit of work,
        // which is how an endpoint opts in once the convention is switched off.
        source.Append("        ")
            .Append(localName)
            .Append(".WithMetadata(new global::Motte.AspNetCore.HttpApi.MotteUnitOfWorkAttribute { ")
            .Append(string.Join(", ", properties))
            .AppendLine(" });");
    }

    /// <summary>Formats an attribute's named argument as C#, resolving an enum back to its member name.</summary>
    private static bool TryFormatNamedArgument(TypedConstant constant, out string literal)
    {
        switch (constant.Kind)
        {
            case TypedConstantKind.Primitive:
                literal = constant.Value switch
                {
                    bool boolean => boolean ? "true" : "false",
                    string text => SymbolDisplay.FormatLiteral(text, quote: true),
                    null => "null",
                    _ => Convert.ToString(constant.Value, CultureInfo.InvariantCulture)!,
                };
                return true;

            case TypedConstantKind.Enum when constant.Type is INamedTypeSymbol enumType:
                // The compiler hands over the underlying value; the qualified member name is what compiles in
                // generated code and stays reviewable in the emitted file.
                var member = enumType.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field =>
                    field is { IsStatic: true, HasConstantValue: true } && Equals(field.ConstantValue, constant.Value));
                literal = member is null
                    ? string.Empty
                    : enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + member.Name;
                return member is not null;

            default:
                literal = string.Empty;
                return false;
        }
    }

    private static void AppendOpenApiMetadata(
        StringBuilder source,
        EndpointModel endpoint,
        string localName)
    {
        var operation = GetAttributes(endpoint.Method, ApiOperationMetadataName).FirstOrDefault();
        var tag = operation?.ConstructorArguments.ElementAtOrDefault(0).Value as string
            ?? GetDefaultApiTag(endpoint.ServiceType.Name);
        source.Append("        ")
            .Append(localName)
            .Append(".WithTags(")
            .Append(SymbolDisplay.FormatLiteral(tag, quote: true))
            .AppendLine(");");

        if (operation?.ConstructorArguments.ElementAtOrDefault(1).Value is string summary)
        {
            source.Append("        ")
                .Append(localName)
                .Append(".WithSummary(")
                .Append(SymbolDisplay.FormatLiteral(summary, quote: true))
                .AppendLine(");");
        }

        var description = operation?.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "Description")
            .Value.Value as string;
        if (description is not null)
        {
            source.Append("        ")
                .Append(localName)
                .Append(".WithDescription(")
                .Append(SymbolDisplay.FormatLiteral(description, quote: true))
                .AppendLine(");");
        }

        var payloadType = endpoint.PayloadType;

        // An application result describes the payload inside the envelope, and a valueless result has none.
        var responseType = payloadType switch
        {
            null => "object?",
            INamedTypeSymbol { Arity: 1 } applicationResult when endpoint.IsApplicationResult =>
                applicationResult.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            INamedTypeSymbol { Arity: 0 } when endpoint.IsApplicationResult => "object?",
            _ => payloadType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
        };

        if (payloadType is null)
        {
            responseType = "object?";
        }

        source.Append("        ")
            .Append(localName)
            .Append(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<")
            .Append(responseType)
            .AppendLine(">>(global::Microsoft.AspNetCore.Http.StatusCodes.Status200OK);")
            .Append("        ")
            .Append(localName)
            .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<global::System.Collections.Generic.IReadOnlyList<global::Motte.Validation.MotteValidationError>>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status400BadRequest);")
            .Append("        ")
            .Append(localName)
            .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status500InternalServerError);");

        if (GetAttributes(endpoint.Method, RateLimitMetadataName).Count > 0)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status429TooManyRequests);");
        }

        if (GetAttributes(endpoint.Method, IdempotentMetadataName).Count > 0)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status409Conflict);")
                .Append("        ")
                .Append(localName)
                .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status413PayloadTooLarge);")
                .Append("        ")
                .Append(localName)
                .AppendLine(".Produces<global::Motte.AspNetCore.Http.MotteApiEnvelope<object?>>(global::Microsoft.AspNetCore.Http.StatusCodes.Status503ServiceUnavailable);");
        }

        var requiresAuthorization = GetAttributes(endpoint.Method, AuthorizeMetadataName).Count > 0
            || GetAttributes(endpoint.ServiceType, AuthorizeMetadataName).Count > 0;
        var allowsAnonymous = GetAttributes(endpoint.Method, AllowAnonymousMetadataName).Count > 0
            || GetAttributes(endpoint.ServiceType, AllowAnonymousMetadataName).Count > 0;
        if (requiresAuthorization && !allowsAnonymous)
        {
            source.Append("        ")
                .Append(localName)
                .AppendLine(".Produces(global::Microsoft.AspNetCore.Http.StatusCodes.Status401Unauthorized);")
                .Append("        ")
                .Append(localName)
                .AppendLine(".Produces(global::Microsoft.AspNetCore.Http.StatusCodes.Status403Forbidden);");
        }
    }

    private static string GetDefaultApiTag(string serviceTypeName)
    {
        var name = serviceTypeName;
        if (name.Length > 1 && name[0] == 'I' && char.IsUpper(name[1]))
        {
            name = name.Substring(1);
        }

        foreach (var suffix in new[] { "ApplicationService", "AppService", "Service" })
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length)
            {
                return name.Substring(0, name.Length - suffix.Length);
            }
        }

        return name;
    }

    private static string GetUniqueIdentifier(string preferred, HashSet<string> occupiedIdentifiers)
    {
        var identifier = preferred;
        var suffix = 0;
        while (!occupiedIdentifiers.Add(identifier))
        {
            suffix++;
            identifier = preferred + "_" + suffix;
        }

        return identifier;
    }

    private static void AppendParameterValidation(
        SourceProductionContext context,
        StringBuilder source,
        ParameterModel parameter,
        string httpContextName,
        string cancellationTokenExpression)
    {
        var parameterName = EscapeIdentifier(parameter.Symbol.Name);

        // Attributes declared on the parameter itself. Validator reflects the properties of the value's type,
        // which for an int, a string, or an enum is nothing at all, so [Range] on a query parameter was a
        // guarantee no code kept. Only this compilation still sees the declaration, so the attribute instances
        // are built here and handed to the runtime helper.
        if (TryBuildValidationAttributes(context, parameter, out var expressions))
        {
            source.AppendLine("            await global::Motte.Validation.MotteValueValidator.ValidateAsync(")
                .Append("                ").Append(parameterName).AppendLine(",")
                .Append("                [").Append(string.Join(", ", expressions)).AppendLine("],")
                .Append("                ")
                .Append(SymbolDisplay.FormatLiteral(
                    parameter.BindingName ?? parameter.Symbol.Name, quote: true))
                .AppendLine(",")
                .Append("                ").Append(cancellationTokenExpression)
                .AppendLine(").ConfigureAwait(false);");
        }

        var parameterType = parameter.Symbol.Type;
        var validationType = GetValidationType(parameterType)
            .ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var valueExpression = parameterType is INamedTypeSymbol
        {
            OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
        }
            ? parameterName + ".Value"
            : parameterName;
        var validationCall = "global::Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions"
            + ".GetRequiredService<global::Motte.Validation.IMotteValidationService<"
            + validationType
            + ">>("
            + httpContextName
            + ".RequestServices).ValidateAsync("
            + valueExpression
            + ", "
            + cancellationTokenExpression
            + ")";

        if (parameterType.IsReferenceType
            || parameterType is INamedTypeSymbol
            {
                OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
            })
        {
            source.Append("            if (")
                .Append(parameterName)
                .AppendLine(" is not null)")
                .AppendLine("            {")
                .Append("                await ")
                .Append(validationCall)
                .AppendLine(".ConfigureAwait(false);")
                .AppendLine("            }");

            if (parameterType.IsReferenceType
                && parameterType.NullableAnnotation != NullableAnnotation.Annotated)
            {
                source.AppendLine("            else")
                    .AppendLine("            {")
                    .AppendLine("                throw new global::Motte.Validation.MotteValidationException(")
                    .AppendLine("                    new global::Motte.Validation.MotteValidationError[]")
                    .AppendLine("                    {")
                    .Append("                        new global::Motte.Validation.MotteValidationError(")
                    .Append(SymbolDisplay.FormatLiteral(
                        parameter.BindingName ?? parameter.Symbol.Name,
                        quote: true))
                    .AppendLine(", \"Validation.Required\", \"The value is required.\")")
                    .AppendLine("                    });")
                    .AppendLine("            }");
            }

            return;
        }

        source.Append("            await ")
            .Append(validationCall)
            .AppendLine(".ConfigureAwait(false);");
    }

    /// <summary>
    /// Builds the constructor expressions for the DataAnnotations declared on one parameter.
    /// </summary>
    /// <remarks>
    /// An argument the generator cannot write out is an error rather than a dropped annotation: an attribute
    /// that quietly stops being enforced is the exact failure this step removes, and a guessed literal would be
    /// worse. A failed build has no way to ship the unenforced promise.
    /// </remarks>
    private static bool TryBuildValidationAttributes(
        SourceProductionContext context,
        ParameterModel parameter,
        out IReadOnlyList<string> expressions)
    {
        List<string> built = [];
        foreach (var data in parameter.Symbol.GetAttributes())
        {
            if (!IsValidationAttribute(data.AttributeClass))
            {
                continue;
            }

            var enforceable = true;
            var arguments = new List<string>();
            foreach (var argument in data.ConstructorArguments)
            {
                if (!TryFormatNamedArgument(argument, out var literal))
                {
                    ReportUnenforceable(context, parameter, data, argument);
                    enforceable = false;
                    continue;
                }

                arguments.Add(literal);
            }

            var properties = new List<string>();
            foreach (var named in data.NamedArguments)
            {
                if (!TryFormatNamedArgument(named.Value, out var literal))
                {
                    ReportUnenforceable(context, parameter, data, named.Value);
                    enforceable = false;
                    continue;
                }

                properties.Add(named.Key + " = " + literal);
            }

            if (!enforceable)
            {
                continue;
            }

            var name = data.AttributeClass!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            built.Add(properties.Count == 0
                ? "new " + name + "(" + string.Join(", ", arguments) + ")"
                : "new " + name + "(" + string.Join(", ", arguments) + ") { " + string.Join(", ", properties) + " }");
        }

        expressions = built;
        return built.Count > 0;
    }

    private static void ReportUnenforceable(
        SourceProductionContext context,
        ParameterModel parameter,
        AttributeData data,
        TypedConstant argument)
        => context.ReportDiagnostic(Diagnostic.Create(
            UnenforceableValidation,
            parameter.Symbol.Locations.FirstOrDefault(static location => location.IsInSource),
            data.AttributeClass?.Name,
            parameter.Symbol.Name,
            argument.Kind));

    static bool IsValidationAttribute(INamedTypeSymbol? attributeClass)
    {
        for (var current = attributeClass; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == "System.ComponentModel.DataAnnotations.ValidationAttribute")
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol GetValidationType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol nullableType
            && nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return nullableType.TypeArguments[0];
        }

        return type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    private static void AppendBoundParameter(StringBuilder source, ParameterModel parameter)
    {
        var typeName = parameter.Symbol.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var identifier = EscapeIdentifier(parameter.Symbol.Name);
        var defaultValue = parameter.DefaultValue is null ? string.Empty : " = " + parameter.DefaultValue;

        switch (parameter.BindingKind)
        {
            case BindingKind.CancellationToken:
                source.Append(typeName).Append(' ').Append(identifier).Append(defaultValue);
                break;
            case BindingKind.Route:
                source.Append("[global::Microsoft.AspNetCore.Mvc.FromRoute(Name = ")
                    .Append(SymbolDisplay.FormatLiteral(parameter.BindingName!, quote: true))
                    .Append(")] ")
                    .Append(typeName)
                    .Append(' ')
                    .Append(identifier)
                    .Append(defaultValue);
                break;
            case BindingKind.Query:
                source.Append("[global::Microsoft.AspNetCore.Mvc.FromQuery(Name = ")
                    .Append(SymbolDisplay.FormatLiteral(parameter.BindingName!, quote: true))
                    .Append(")] ")
                    .Append(typeName)
                    .Append(' ')
                    .Append(identifier)
                    .Append(defaultValue);
                break;
            case BindingKind.Body:
                source.Append("[global::Microsoft.AspNetCore.Mvc.FromBody] ")
                    .Append(typeName)
                    .Append(' ')
                    .Append(identifier)
                    .Append(defaultValue);
                break;
            case BindingKind.Services:
                source.Append("[global::Microsoft.AspNetCore.Mvc.FromServices] ")
                    .Append(typeName)
                    .Append(' ')
                    .Append(identifier)
                    .Append(defaultValue);
                break;
        }
    }

    private static string? FormatDefaultValue(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue)
        {
            return null;
        }

        var value = parameter.ExplicitDefaultValue;
        if (value is null)
        {
            return parameter.Type.IsReferenceType
                || parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T }
                ? "null"
                : "default";
        }

        var declaredType = parameter.Type is INamedTypeSymbol
        {
            OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
        } nullableType
            ? nullableType.TypeArguments[0]
            : parameter.Type;
        var valueType = declaredType is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType
            ? enumType.EnumUnderlyingType!
            : declaredType;
        var suffix = valueType.SpecialType switch
        {
            SpecialType.System_UInt32 => "U",
            SpecialType.System_Int64 => "L",
            SpecialType.System_UInt64 => "UL",
            SpecialType.System_Single => "F",
            SpecialType.System_Decimal => "M",
            _ => string.Empty
        };
        var literal = value switch
        {
            string text => SymbolDisplay.FormatLiteral(text, quote: true),
            char character => SymbolDisplay.FormatLiteral(character, quote: true),
            bool boolean => boolean ? "true" : "false",
            float single => single.ToString("R", CultureInfo.InvariantCulture),
            double number => number.ToString("R", CultureInfo.InvariantCulture),
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)!
        };

        if (declaredType.TypeKind == TypeKind.Enum)
        {
            literal = "(" + declaredType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")" + literal;
        }

        return literal + suffix;
    }

    private static List<AttributeData> GetAttributes(ISymbol symbol, string metadataName)
        => symbol.GetAttributes()
            .Where(attribute => attribute.AttributeClass?.ToDisplayString() == metadataName)
            .ToList();

    private static string FormatAuthorizeAttribute(AttributeData attribute)
    {
        var policy = attribute.ConstructorArguments.Length > 0
            ? attribute.ConstructorArguments[0].Value as string
            : null;
        policy ??= attribute.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "Policy")
            .Value.Value as string;
        var roles = attribute.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "Roles")
            .Value.Value as string;
        var schemes = attribute.NamedArguments
            .FirstOrDefault(static argument => argument.Key == "AuthenticationSchemes")
            .Value.Value as string;

        var properties = new List<string>();
        if (policy is not null)
        {
            properties.Add("Policy = " + SymbolDisplay.FormatLiteral(policy, quote: true));
        }

        if (roles is not null)
        {
            properties.Add("Roles = " + SymbolDisplay.FormatLiteral(roles, quote: true));
        }

        if (schemes is not null)
        {
            properties.Add("AuthenticationSchemes = " + SymbolDisplay.FormatLiteral(schemes, quote: true));
        }

        return "new global::Microsoft.AspNetCore.Authorization.AuthorizeAttribute { "
            + string.Join(", ", properties)
            + " }";
    }

    private static string EscapeIdentifier(string identifier)
        => SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None
            || SyntaxFacts.GetContextualKeywordKind(identifier) != SyntaxKind.None
            ? "@" + identifier
            : identifier;

    private enum BindingKind
    {
        None,
        CancellationToken,
        Route,
        Query,
        Body,
        Services
    }

    private sealed class ParameterModel(
        IParameterSymbol symbol,
        BindingKind bindingKind,
        string? bindingName,
        string? defaultValue)
    {
        public IParameterSymbol Symbol { get; } = symbol;

        public BindingKind BindingKind { get; } = bindingKind;

        public string? BindingName { get; } = bindingName;

        public string? DefaultValue { get; } = defaultValue;
    }

    private sealed class EndpointModel(
        INamedTypeSymbol serviceType,
        IMethodSymbol method,
        string httpMethod,
        string routeTemplate,
        List<ParameterModel> parameters,
        ITypeSymbol? payloadType,
        bool isApplicationResult,
        Location? location)
    {
        public INamedTypeSymbol ServiceType { get; } = serviceType;

        public IMethodSymbol Method { get; } = method;

        public string HttpMethod { get; } = httpMethod;

        public string RouteTemplate { get; } = routeTemplate;

        public List<ParameterModel> Parameters { get; } = parameters;

        public ITypeSymbol? PayloadType { get; } = payloadType;

        public bool IsApplicationResult { get; } = isApplicationResult;

        public Location? Location { get; } = location;
    }
}
