using Motte.Results;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteResultTests
{
    [Fact]
    public void Success_ExposesValueAndRejectsErrorAccess()
    {
        var result = MotteResult<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Throws<InvalidOperationException>(() => result.Error);
    }

    [Fact]
    public void Failure_ExposesErrorAndRejectsValueAccess()
    {
        var error = new MotteError("Orders.NotFound", "Order was not found.");
        var result = MotteResult<int>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Same(error, result.Error);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }
}
