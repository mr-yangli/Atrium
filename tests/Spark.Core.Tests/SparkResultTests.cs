using Spark.Results;
using Xunit;

namespace Spark.Core.Tests;

public sealed class SparkResultTests
{
    [Fact]
    public void Success_ExposesValueAndRejectsErrorAccess()
    {
        var result = SparkResult<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Throws<InvalidOperationException>(() => result.Error);
    }

    [Fact]
    public void Failure_ExposesErrorAndRejectsValueAccess()
    {
        var error = new SparkError("Orders.NotFound", "Order was not found.");
        var result = SparkResult<int>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Same(error, result.Error);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }
}
