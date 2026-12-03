using Atrium.Modularity;

namespace Atrium.Data;

/// <summary>
/// Composition marker for the provider-neutral data contracts.
/// </summary>
/// <remarks>
/// Seed data contributors and schema contribution arrive with the persistence modules that need them;
/// this module only carries the entity contracts so domain layers can depend on data semantics without
/// referencing an ORM.
/// </remarks>
public sealed class AtriumDataModule : AtriumModule;
