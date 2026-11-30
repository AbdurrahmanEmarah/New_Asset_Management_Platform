namespace Inventra.WorkOrders.Domain;

public enum IntervalUnit
{
    Days,
    Weeks,
    Months,
    /// <summary>Every N units of a meter reading (e.g. every 250 run hours), from readings in MeterUnit.</summary>
    Meter,
}

public sealed record ChecklistTemplateItem(string Text, string? Unit);

/// <summary>
/// Planned maintenance: one asset, or every asset of a type at a site, every N days, weeks, months or
/// meter units. The generator raises a work order LeadDays before it's due, and never a second one
/// while one from this schedule is still open for that asset.
/// </summary>
public sealed class PmSchedule
{
    public const int MaxEvery = 1000;

    private PmSchedule() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public Guid? AssetId { get; private set; }
    public Guid? AssetTypeId { get; private set; }
    public Guid? SiteId { get; private set; }
    public int Every { get; private set; }
    public IntervalUnit Unit { get; private set; }

    /// <summary>For meter schedules: the reading unit, e.g. "h" or "km".</summary>
    public string? MeterUnit { get; private set; }
    public int LeadDays { get; private set; }
    public Priority Priority { get; private set; }

    /// <summary>Raise work orders as Approved (planned work) instead of Requested.</summary>
    public bool AutoApprove { get; private set; }
    public List<ChecklistTemplateItem> Checklist { get; private set; } = [];

    /// <summary>Calendar schedules: the next due date. Moves on by the interval each time a work order is raised.</summary>
    public DateOnly? NextDueOn { get; private set; }
    public bool Active { get; private set; } = true;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public bool IsMeter => Unit == IntervalUnit.Meter;

    public static PmSchedule Create(Guid tenantId, string title, string description, Guid? assetId, Guid? assetTypeId, Guid? siteId,
        int every, IntervalUnit unit, string? meterUnit, int leadDays, Priority priority, bool autoApprove,
        IEnumerable<ChecklistTemplateItem> checklist, DateOnly? firstDueOn, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TenantId = tenantId,
        Title = title.Trim(),
        Description = description.Trim(),
        AssetId = assetId,
        AssetTypeId = assetTypeId,
        SiteId = siteId,
        Every = every,
        Unit = unit,
        MeterUnit = unit == IntervalUnit.Meter ? meterUnit?.Trim() : null,
        LeadDays = leadDays,
        Priority = priority,
        AutoApprove = autoApprove,
        Checklist = checklist.ToList(),
        NextDueOn = unit == IntervalUnit.Meter ? null : firstDueOn,
        CreatedAt = now,
        UpdatedAt = now,
    };

    public void Update(string title, string description, int every, string? meterUnit, int leadDays, Priority priority, bool autoApprove,
        IEnumerable<ChecklistTemplateItem> checklist, DateOnly? nextDueOn, bool active, DateTimeOffset now)
    {
        Title = title.Trim();
        Description = description.Trim();
        Every = every;
        if (IsMeter) MeterUnit = meterUnit?.Trim();
        LeadDays = leadDays;
        Priority = priority;
        AutoApprove = autoApprove;
        Checklist = checklist.ToList();
        if (!IsMeter) NextDueOn = nextDueOn;
        Active = active;
        UpdatedAt = now;
    }

    /// <summary>A schedule with open work orders keeps them traceable: pause it (Active = false) instead, or finish them first.</summary>
    public string? CannotDeleteReason(int openWorkOrders) => openWorkOrders > 0
        ? $"\"{Title}\" still has {openWorkOrders} open work order{(openWorkOrders == 1 ? "" : "s")}. Pause the schedule instead, or close or cancel {(openWorkOrders == 1 ? "it" : "them")} first."
        : null;

    /// <summary>True when a calendar schedule is within its lead time of the due date.</summary>
    public bool IsDueForCalendar(DateOnly today) => Active && !IsMeter && NextDueOn is { } due && today >= due.AddDays(-LeadDays);

    /// <summary>Moves the due date on by one interval, past today, so a long pause doesn't raise a backlog.</summary>
    public void AdvanceDueDate(DateOnly today)
    {
        if (NextDueOn is not { } due) return;
        do due = Unit switch
        {
            IntervalUnit.Days => due.AddDays(Every),
            IntervalUnit.Weeks => due.AddDays(7 * Every),
            _ => due.AddMonths(Every),
        };
        while (due.AddDays(-LeadDays) <= today);
        NextDueOn = due;
    }

    /// <summary>Why the work order would be raised now for this meter reading, given the reading at the last one.</summary>
    public bool IsDueForMeter(decimal latest, decimal? baseline) => Active && IsMeter && latest >= (baseline ?? 0) + Every;
}

/// <summary>A meter reading on an asset: from a completed checklist line with a unit, or recorded directly.</summary>
public sealed class MeterReading
{
    private MeterReading() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid AssetId { get; private set; }
    public string Unit { get; private set; } = "";
    public decimal Value { get; private set; }
    public DateTimeOffset At { get; private set; }
    public string Source { get; private set; } = "";

    public static MeterReading Record(Guid tenantId, Guid assetId, string unit, decimal value, string source, DateTimeOffset at) =>
        new() { Id = Guid.CreateVersion7(at), TenantId = tenantId, AssetId = assetId, Unit = unit.Trim(), Value = value, Source = source, At = at };
}

/// <summary>For meter schedules: the reading at which this schedule last raised a work order for this asset.</summary>
public sealed class MeterBaseline
{
    private MeterBaseline() { }

    public Guid ScheduleId { get; private set; }
    public Guid AssetId { get; private set; }
    public Guid TenantId { get; private set; }
    public decimal Reading { get; private set; }

    public static MeterBaseline Create(Guid tenantId, Guid scheduleId, Guid assetId, decimal reading) =>
        new() { TenantId = tenantId, ScheduleId = scheduleId, AssetId = assetId, Reading = reading };

    public void Move(decimal reading) => Reading = reading;
}

/// <summary>
/// Which clients have PM schedules or work orders, so the background run knows whom to visit. Ids only, no client data:
/// the one table without row-level security (the generator can't list clients any other way).
/// </summary>
public sealed class PmClient
{
    /// <summary>Not named tenant_id on purpose: this table is shared, with no row-level security.</summary>
    public Guid ClientId { get; set; }
}
