using Motte.Authorization;
using Xunit;

namespace Motte.Core.Tests;

public sealed class MotteAuthorizationAbstractionsTests
{
    [Fact]
    public void PermissionGroups_FlattenChildrenWithParentAndGroup()
    {
        var group = new PermissionGroupDefinition("Orders");
        var manage = group.AddPermission("Orders.Manage", "Manage orders", "Create and edit orders");
        var refund = manage.AddChild("Orders.Refund", "Issue refund");

        Assert.Equal("Orders", manage.GroupName);
        Assert.Null(manage.ParentName);
        Assert.Equal("Orders", refund.GroupName);
        Assert.Equal("Orders.Manage", refund.ParentName);
        Assert.Equal(
            new string[] { "Orders.Manage", "Orders.Refund" },
            group.GetSelfAndChildren().Select(static permission => permission.Name).ToArray());
    }

    [Fact]
    public void PermissionGroups_RejectBlankNames()
    {
        Assert.Throws<ArgumentException>(() => new PermissionGroupDefinition(" "));
        var group = new PermissionGroupDefinition("Orders");
        Assert.Throws<ArgumentException>(() => group.AddPermission("", "Missing name"));
    }

    [Fact]
    public void ResourceAccessDecision_RequiresReasonForDenials()
    {
        Assert.Equal(ResourceAccessDecisionKind.Undecided, ResourceAccessDecision.Undecided.Kind);
        Assert.True(ResourceAccessDecision.Allow().Kind == ResourceAccessDecisionKind.Allowed);
        Assert.Throws<ArgumentNullException>(() => ResourceAccessDecision.Deny(null!));
        Assert.Equal("not the owner", ResourceAccessDecision.Deny("not the owner").Reason);
    }

    [Fact]
    public void ForbiddenException_CarriesCodeAndPermission()
    {
        var exception = new MotteForbiddenException("Authz.PermissionDenied", "Not allowed", "Orders.Refund");

        Assert.Equal("Authz.PermissionDenied", exception.Code);
        Assert.Equal("Orders.Refund", exception.PermissionName);
        Assert.Throws<ArgumentException>(() => new MotteForbiddenException("", "message"));
    }
}
