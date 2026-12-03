using Atrium.Results;
using Xunit;

namespace Atrium.Core.Tests;

public sealed class AtriumResultTests
{
    [Fact]
    public void Success_ExposesValueAndRejectsErrorAccess()
    {
        var result = AtriumResult<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(42, result.Value);
        Assert.Throws<InvalidOperationException>(() => result.Error);
    }

    [Fact]
    public void Failure_ExposesErrorAndRejectsValueAccess()
    {
        var error = new AtriumError("Orders.NotFound", "Order was not found.");
        var result = AtriumResult<int>.Failure(error);

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Same(error, result.Error);
        Assert.Throws<InvalidOperationException>(() => result.Value);
    }
}
