namespace Normetry.Domain.Identity;

/// <summary>
/// The permission catalog, fixed in code as <c>area.action</c>. A data migration seeds the same
/// names as Lumen.Authorization permissions (ADR 016), one group per area, and a test checks
/// that both agree. The Owner profile holds every permission: a startup step gives it the ones a
/// new migration adds; the tenant grants them to its other profiles.
/// </summary>
public static class Permissions
{
    private const char AreaSeparator = '.';
    private const string ReadAction = "read";

    public static class Establishments
    {
        public const string Read = "establishments.read";
        public const string Manage = "establishments.manage";
    }

    public static class Documents
    {
        public const string Read = "documents.read";

        /// <summary>Also covers uploading a new version.</summary>
        public const string Upload = "documents.upload";
        public const string Delete = "documents.delete";
    }

    public static class Chat
    {
        public const string Ask = "chat.ask";
    }

    public static class Inspections
    {
        /// <summary>Also covers watching a run's progress.</summary>
        public const string Read = "inspections.read";
        public const string Run = "inspections.run";

        /// <summary>Accepting, rejecting and editing findings, and marking actions done.</summary>
        public const string Review = "inspections.review";
    }

    public static class Profiles
    {
        public const string Read = "profiles.read";

        /// <summary>Also covers assigning profiles to users.</summary>
        public const string Manage = "profiles.manage";
    }

    /// <summary>
    /// What an AI agent may do for the user through the MCP server, one permission per tool. A
    /// tool also needs the permission of the data it reads (<c>establishments.read</c> for
    /// <c>list_establishments</c>) or of the action it proposes (<c>inspections.run</c> for
    /// <c>start_inspection</c>), so an agent never gets more than its user. No profile but
    /// Owner holds one until an administrator grants it.
    /// </summary>
    public static class Mcp
    {
        public const string Area = "mcp";

        public const string ListEstablishments = "mcp.list_establishments";

        /// <summary>Proposing an inspection, which starts only when the user confirms it.</summary>
        public const string StartInspection = "mcp.start_inspection";

        /// <summary>Proposing a document's expiry date (the action needs <c>documents.upload</c>).</summary>
        public const string SetDocumentExpiry = "mcp.set_document_expiry";

        /// <summary>Proposing an action item done or reopened (<c>inspections.review</c>).</summary>
        public const string SetActionItemStatus = "mcp.set_action_item_status";

        /// <summary>Proposing to accept or reject a finding (<c>inspections.review</c>).</summary>
        public const string ReviewFinding = "mcp.review_finding";
    }

    /// <summary>
    /// Reading the audit trail (ADR 017). No profile but Owner holds it until an administrator
    /// grants it.
    /// </summary>
    public static class Audit
    {
        public const string Area = "audit";

        public const string Read = "audit.read";
    }

    public static readonly IReadOnlyList<string> All =
    [
        Establishments.Read,
        Establishments.Manage,
        Documents.Read,
        Documents.Upload,
        Documents.Delete,
        Chat.Ask,
        Inspections.Read,
        Inspections.Run,
        Inspections.Review,
        Profiles.Read,
        Profiles.Manage,
        Mcp.ListEstablishments,
        Mcp.StartInspection,
        Mcp.SetDocumentExpiry,
        Mcp.SetActionItemStatus,
        Mcp.ReviewFinding,
        Audit.Read,
    ];

    /// <summary>
    /// The area of an <c>area.action</c> name: <c>documents</c> for <c>documents.upload</c>, empty
    /// for a name without one.
    /// </summary>
    public static string AreaOf(string name) => name[..Math.Max(name.IndexOf(AreaSeparator), 0)];

    /// <summary>
    /// The read permission of the name's area: <c>documents.read</c> for <c>documents.upload</c>.
    /// It may be outside the catalog.
    /// </summary>
    public static string ReadOf(string name) => $"{AreaOf(name)}{AreaSeparator}{ReadAction}";
}
