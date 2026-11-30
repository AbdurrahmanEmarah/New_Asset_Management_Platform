using NpgsqlTypes;

namespace Inventra.Search.Domain;

/// <summary>
/// One thing people can find: an asset, a work order or a part, with what's needed to decide who may
/// see it (site, requester, assignee) and to show it (title, subtitle, link). Tsv is computed by
/// PostgreSQL on save (simple config, accents removed); the title weighs more than the rest.
/// </summary>
public sealed class SearchDocument
{
    public const string Asset = "asset";
    public const string WorkOrder = "work_order";
    public const string Part = "part";
    public static readonly string[] Types = [Asset, WorkOrder, Part];

    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string Type { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Link { get; set; } = "";
    public string Body { get; set; } = "";
    public Guid? SiteId { get; set; }
    public Guid? RequesterId { get; set; }
    public Guid? AssigneeId { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public NpgsqlTsVector Tsv { get; set; } = null!;
}

/// <summary>Search's copy of the client's site names (from Access).</summary>
public sealed class SiteName
{
    public Guid SiteId { get; set; }
    public Guid TenantId { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
}

/// <summary>When Search asked the other services for this client's data (its first search).</summary>
public sealed class ClientState
{
    public Guid TenantId { get; set; }
    public DateTimeOffset IndexRequestedAt { get; set; }
}
