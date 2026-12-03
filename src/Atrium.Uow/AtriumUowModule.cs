using System.Data;
using Atrium.Modularity;

namespace Atrium.Uow;

/// <summary>Registers the provider-neutral unit of work contracts.</summary>
/// <remarks>A persistence adapter (such as <c>Atrium.QuickSql</c>) supplies the manager implementation.</remarks>
public sealed class AtriumUowModule : AtriumModule;
