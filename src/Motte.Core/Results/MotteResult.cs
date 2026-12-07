namespace Motte.Results;

/// <summary>Outcome of an operation that can fail for reasons the caller must handle: expected failures are values, only programmer errors and infrastructure faults throw.</summary>
public sealed class MotteResult<T>
    where T : notnull
{
    readonly T? _value;
    readonly MotteError? _error;

    MotteResult(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _value = value;
        IsSuccess = true;
    }

    MotteResult(MotteError error)
    {
        _error = error;
        IsSuccess = false;
    }

    /// <summary>Whether the operation produced a value.</summary>
    public bool IsSuccess { get; }

    /// <summary>Whether the operation produced an <see cref="Error"/>.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>The result value; reading it on a failure throws rather than returning a default.</summary>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException("A failed result does not contain a value.");

    /// <summary>The failure; reading it on success throws.</summary>
    public MotteError Error => IsFailure
        ? _error!
        : throw new InvalidOperationException("A successful result does not contain an error.");

    /// <summary>Creates a successful result. Named <c>Of</c> on the non-generic form because <c>Task.Success</c> is a member, not a method, and a static with that name hides it in derived scopes.</summary>
    public static MotteResult<T> Success(T value) => new(value);

    /// <summary>Creates a failed result.</summary>
    public static MotteResult<T> Failure(MotteError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new MotteResult<T>(error);
    }
}

/// <summary>Outcome of an operation that produces no value.</summary>
/// <remarks>
/// Use this for commands whose only interesting result is whether the operation was allowed, so callers
/// do not have to inspect a <see cref="MotteResult{T}"/> of <see langword="bool"/>.
/// </remarks>
public sealed class MotteResult
{
    readonly MotteError? _error;

    MotteResult(MotteError? error)
    {
        _error = error;
        IsSuccess = error is null;
    }

    /// <summary>Gets whether the operation completed.</summary>
    public bool IsSuccess { get; }

    /// <summary>Gets whether the operation was refused.</summary>
    public bool IsFailure => !IsSuccess;

    /// <summary>Gets the failure, or throws when the operation succeeded.</summary>
    public MotteError Error => IsFailure
        ? _error!
        : throw new InvalidOperationException("A successful result does not contain an error.");

    /// <summary>A completed operation.</summary>
    public static MotteResult Success() => new(null);

    /// <summary>An operation refused for a reason.</summary>
    public static MotteResult Failure(MotteError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new MotteResult(error);
    }

    /// <summary>Converts a valued result into a valueless one, keeping the failure.</summary>
    public static MotteResult From<T>(MotteResult<T> result) where T : notnull
        => result.IsSuccess ? Success() : Failure(result.Error);
}
