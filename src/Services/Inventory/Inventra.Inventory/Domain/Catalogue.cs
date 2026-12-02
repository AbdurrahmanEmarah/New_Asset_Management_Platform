namespace Inventra.Inventory.Domain;

/// <summary>A part in the client's catalogue. Stock is kept per store (<see cref="StockLevel"/>).</summary>
public sealed class Part
{
    public const int NumberMax = 40;
    public const int NameMax = 160;
    public const int DescriptionMax = 2000;
    public const int CategoryMax = 60;
    public const int UnitMax = 16;

    private Part() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }

    /// <summary>The client's own part number, unique per client (case-insensitive).</summary>
    public string Number { get; private set; } = "";
    public string NormalizedNumber { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Description { get; private set; } = "";

    /// <summary>each, m, l, kg… Quantities in this unit may have up to 3 decimals.</summary>
    public string Unit { get; private set; } = "";
    public string Category { get; private set; } = "";

    /// <summary>Asset types (Catalog ids) this part fits. Empty: any.</summary>
    public List<Guid> CompatibleTypeIds { get; private set; } = [];
    public decimal UnitCost { get; private set; }
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public uint Version { get; private set; }

    public static string Normalize(string number) => number.Trim().ToUpperInvariant();

    public static Part Create(Guid tenantId, string number, string name, string description, string unit, string category,
        IEnumerable<Guid> compatibleTypeIds, decimal unitCost, DateTimeOffset now)
    {
        var part = new Part { Id = Guid.CreateVersion7(now), TenantId = tenantId, CreatedAt = now };
        part.Update(number, name, description, unit, category, compatibleTypeIds, unitCost, now);
        return part;
    }

    public void Update(string number, string name, string description, string unit, string category, IEnumerable<Guid> compatibleTypeIds,
        decimal unitCost, DateTimeOffset now)
    {
        Number = number.Trim();
        NormalizedNumber = Normalize(number);
        Name = name.Trim();
        Description = description.Trim();
        Unit = unit.Trim();
        Category = category.Trim();
        CompatibleTypeIds = compatibleTypeIds.Distinct().ToList();
        UnitCost = unitCost;
        UpdatedAt = now;
    }

    public string? CannotUseReason() => Active ? null : $"{Number} {Name} is archived. Restore it in the parts catalogue first.";

    public string? CannotArchiveReason(decimal onHand, decimal reserved) =>
        !Active ? $"{Number} is already archived."
        : reserved > 0 ? $"{Number} has {reserved:0.###} {Unit} reserved for work orders. Release or use them first."
        : onHand > 0 ? $"{Number} still has {onHand:0.###} {Unit} in stock. Issue or adjust it to zero first."
        : null;

    public void Archive(DateTimeOffset now) => (Active, UpdatedAt) = (false, now);

    public void Restore(DateTimeOffset now) => (Active, UpdatedAt) = (true, now);
}

/// <summary>A storeroom at a site. A site can have several.</summary>
public sealed class Store
{
    public const int NameMax = 80;

    private Store() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid SiteId { get; private set; }
    public string Name { get; private set; } = "";
    public string NormalizedName { get; private set; } = "";
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public uint Version { get; private set; }

    public static Store Create(Guid tenantId, Guid siteId, string name, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now), TenantId = tenantId, SiteId = siteId, Name = name.Trim(), NormalizedName = name.Trim().ToLowerInvariant(), CreatedAt = now,
    };

    public void Rename(string name) => (Name, NormalizedName) = (name.Trim(), name.Trim().ToLowerInvariant());

    public void SetActive(bool active) => Active = active;

    public string? CannotMoveStockReason() => Active ? null : $"{Name} is closed. Reopen it, or choose another store.";
}

/// <summary>Inventory's copy of a client's site (from Access events).</summary>
public sealed class SiteCopy
{
    private SiteCopy() { }

    public Guid SiteId { get; private set; }
    public Guid TenantId { get; private set; }
    public string Name { get; private set; } = "";
    public bool IsActive { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }

    public static SiteCopy Create(Guid tenantId, Guid siteId) => new() { TenantId = tenantId, SiteId = siteId, ChangedAt = DateTimeOffset.MinValue };

    public bool TryApply(string name, bool active, DateTimeOffset at)
    {
        if (at < ChangedAt) return false;
        (Name, IsActive, ChangedAt) = (name, active, at);
        return true;
    }

    public string? CannotHostStoresReason() => IsActive ? null : $"{Name} isn't an active site. Ask your Admin to turn it back on, or choose another site.";
}

/// <summary>Per-client state: when Inventory asked Access for the client's sites (a one-off backfill).</summary>
public sealed class ClientState
{
    private ClientState() { }

    public Guid TenantId { get; private set; }
    public DateTimeOffset? SitesRequestedAt { get; private set; }

    public static ClientState Create(Guid tenantId) => new() { TenantId = tenantId };

    public void SitesRequested(DateTimeOffset at) => SitesRequestedAt = at;
}

/// <summary>The next purchase request number of a client.</summary>
public sealed class NumberCounter
{
    public Guid TenantId { get; set; }
    public int NextNumber { get; set; }
}
