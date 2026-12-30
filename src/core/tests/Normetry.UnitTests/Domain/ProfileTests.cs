using Normetry.Domain.Identity;
using Xunit;

namespace Normetry.UnitTests.Domain;

public sealed class ProfileTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    private static string[] Defaults(string systemKey) =>
        Profile.DefaultPermissions(systemKey).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void The_system_profiles_are_Owner_Manager_and_Auditor()
    {
        var owner = Profile.Own(Tenant, Guid.NewGuid(), Profile.SystemKeys.Owner);
        var manager = Profile.Own(Tenant, Guid.NewGuid(), Profile.SystemKeys.Manager);
        var custom = Profile.Own(Tenant, Guid.NewGuid());

        Assert.Equal(
            ["Owner", "Manager", "Auditor"],
            Profile.SystemKeys.All.Select(Profile.SystemName)
        );
        Assert.Equal((true, true), (owner.IsSystem, owner.GrantsAll));
        Assert.Equal((true, false), (manager.IsSystem, manager.GrantsAll));
        Assert.Equal((false, false), (custom.IsSystem, custom.GrantsAll));
        // Owner holds the whole catalog as rows: Lumen has no flag for it.
        Assert.Equal(
            Permissions.All.Order(StringComparer.Ordinal),
            Defaults(Profile.SystemKeys.Owner)
        );
        Assert.Equal(
            Permissions
                .All.Where(name =>
                    name != Permissions.Profiles.Manage
                    && name != Permissions.Mcp.ListEstablishments
                    && name != Permissions.Mcp.StartInspection
                    && name != Permissions.Mcp.SetDocumentExpiry
                    && name != Permissions.Mcp.SetActionItemStatus
                    && name != Permissions.Mcp.ReviewFinding
                    && name != Permissions.Audit.Read
                )
                .Order(StringComparer.Ordinal),
            Defaults(Profile.SystemKeys.Manager)
        );
        // What an AI agent may do is granted by an administrator, never by default.
        Assert.DoesNotContain(
            Defaults(Profile.SystemKeys.Manager).Concat(Defaults(Profile.SystemKeys.Auditor)),
            name => Permissions.AreaOf(name) == Permissions.Mcp.Area
        );
        Assert.Equal(
            [
                Permissions.Chat.Ask,
                Permissions.Documents.Read,
                Permissions.Establishments.Read,
                Permissions.Inspections.Read,
                Permissions.Profiles.Read,
            ],
            Defaults(Profile.SystemKeys.Auditor)
        );
        // Manager can run and review inspections; Auditor only reads them.
        Assert.Contains(Permissions.Inspections.Run, Defaults(Profile.SystemKeys.Manager));
        Assert.Contains(Permissions.Inspections.Review, Defaults(Profile.SystemKeys.Manager));
    }

    [Fact]
    public void An_unknown_system_key_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Profile.Own(Tenant, Guid.NewGuid(), "admin")
        );
        Assert.Throws<ArgumentOutOfRangeException>(() => Profile.SystemName("admin"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Profile.DefaultPermissions("admin"));
    }

    [Fact]
    public void A_profile_needs_a_tenant_and_an_id()
    {
        Assert.Throws<ArgumentException>(() => Profile.Own(Guid.Empty, Guid.NewGuid()));
        Assert.Throws<ArgumentException>(() => Profile.Own(Tenant, Guid.Empty));
    }

    [Theory]
    [InlineData(new[] { "documents.upload" }, new[] { "documents.read", "documents.upload" })]
    [InlineData(
        new[] { "establishments.manage", "profiles.manage" },
        new[] { "establishments.manage", "establishments.read", "profiles.manage", "profiles.read" }
    )]
    [InlineData(new[] { "chat.ask" }, new[] { "chat.ask" })]
    // An MCP tool permission brings no data permission: the tool then stays out of reach.
    [InlineData(new[] { "mcp.list_establishments" }, new[] { "mcp.list_establishments" })]
    [InlineData(new string[0], new string[0])]
    public void A_permission_brings_the_read_its_area_implies(string[] given, string[] expected) =>
        Assert.Equal(expected, Profile.WithImpliedReads(given).Order(StringComparer.Ordinal));

    [Fact]
    public void A_permission_outside_the_catalog_is_refused() =>
        Assert.Throws<ArgumentException>(() => Profile.WithImpliedReads(["reports.export"]));
}
