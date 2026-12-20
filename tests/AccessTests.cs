using Eisenberg.Data;
using Xunit;

namespace Eisenberg.Tests;

public class AccessTests
{
    [Fact]
    public void A_membership_can_allow_seeing_records_and_refuse_filling()
    {
        var organization = Guid.NewGuid();
        var user = new AppUser
        {
            Memberships = [new Membership { OrganizationId = organization, CanUpload = true, CanEdit = false, CanFill = false }]
        };

        Assert.True(Access.CanUpload(user, organization));
        Assert.False(Access.CanEdit(user, organization));
        Assert.False(Access.CanFill(user, organization));
        Assert.False(Access.CanFill(user, Guid.NewGuid()));
    }

    [Fact]
    public void A_new_membership_allows_upload_edit_and_fill()
    {
        var membership = new Membership();
        Assert.True(membership.CanUpload);
        Assert.True(membership.CanEdit);
        Assert.True(membership.CanFill);
    }
}
