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
