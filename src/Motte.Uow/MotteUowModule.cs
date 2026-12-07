using Motte.Modularity;

namespace Motte.Uow;

/// <summary>Registers the provider-neutral unit of work contracts.</summary>
/// <remarks>A persistence adapter (such as <c>Motte.QuickSql</c>) supplies the manager implementation.</remarks>
public sealed class MotteUowModule : MotteModule;
