namespace Atrium.Data;

/// <summary>One column-level change observed while a tracked entity was saved.</summary>
/// <param name="PropertyName">Mapped member name.</param>
/// <param name="OldValue">Value the store held, or <see langword="null"/> for a new row.</param>
/// <param name="NewValue">Value being written.</param>
public readonly record struct AtriumEntityChange(
    string PropertyName,
    object? OldValue,
    object? NewValue);
