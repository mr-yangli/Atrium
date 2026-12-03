namespace Spark.Results;

public sealed class SparkResult<T>
    where T : notnull
{
    readonly T? _value;
    readonly SparkError? _error;

    SparkResult(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        IsSuccess = true;
    }

    SparkResult(SparkError error)
    {
        _error = error;
        IsSuccess = false;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException("A failed result does not contain a value.");

    public SparkError Error => IsFailure
        ? _error!
        : throw new InvalidOperationException("A successful result does not contain an error.");

    public static SparkResult<T> Success(T value) => new(value);

    public static SparkResult<T> Failure(SparkError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new SparkResult<T>(error);
    }
}

/// <summary>Outcome of an operation that produces no value.</summary>
/// <remarks>
/// Use this for commands whose only interesting result is whether the operation was allowed, so callers
/// do not have to inspect a <see cref="SparkResult{T}"/> of <see langword="bool"/>.
/// </remarks>
public sealed class SparkResult
{
    readonly SparkError? _error;

    SparkResult(SparkError? error)
    {
        _error = error;
        IsSuccess = error is null;
    }

    /// <summary>Gets whether the operation completed.</summary>
    public bool IsSuccess { get; }

    /// <summary>Gets whether the operation was refused.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>Gets the failure, or throws when the operation succeeded.</summary>
    public SparkError Error => IsFailure
        ? _error!
        : throw new InvalidOperationException("A successful result does not contain an error.");

    /// <summary>A completed operation.</summary>
    public static SparkResult Success() => new(null);

    /// <summary>An operation refused for a reason.</summary>
    public static SparkResult Failure(SparkError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new SparkResult(error);
    }

    /// <summary>Converts a valued result into a valueless one, keeping the failure.</summary>
    public static SparkResult From<T>(SparkResult<T> result) where T : notnull
        => result.IsSuccess ? Success() : Failure(result.Error);
}
