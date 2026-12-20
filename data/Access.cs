namespace Eisenberg.Data;

/// <summary>What a membership allows inside one organization. Seeing records stays open to every member.</summary>
public static class Access
{
    public static bool CanUpload(AppUser user, Guid organizationId) =>
        user.Memberships.Any(membership => membership.OrganizationId == organizationId && membership.CanUpload);

    public static bool CanEdit(AppUser user, Guid organizationId) =>
        user.Memberships.Any(membership => membership.OrganizationId == organizationId && membership.CanEdit);

    public static bool CanFill(AppUser user, Guid organizationId) =>
        user.Memberships.Any(membership => membership.OrganizationId == organizationId && membership.CanFill);
}
