namespace Inventra.WorkOrders.Domain;

public enum WorkOrderStatus
{
    Requested,
    Approved,
    Assigned,
    InProgress,
    OnHold,
    Completed,
    Closed,
    Cancelled,
}

public enum Priority
{
    Low,
    Normal,
    High,
    Urgent,
}

/// <summary>A person as the work order shows them (an Access user id and name).</summary>
public sealed record PersonRef(Guid UserId, string Name);

/// <summary>A checklist line. With a Unit it asks for a reading (e.g. run hours) before it can be ticked.</summary>
public sealed class ChecklistItem
{
    public Guid Id { get; set; }
    public string Text { get; set; } = "";
    public string? Unit { get; set; }
    public bool Done { get; set; }
    public decimal? Reading { get; set; }
    public string? DoneByName { get; set; }
    public DateTimeOffset? DoneAt { get; set; }

    public bool NeedsReading => !string.IsNullOrWhiteSpace(Unit);
}

public sealed class WorkNote
{
    public Guid Id { get; set; }
    public string Text { get; set; } = "";
    public string AuthorName { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>One status change, for reports (time on hold, time to repair). Kept from milestone 06 on.</summary>
public sealed record StatusStep(WorkOrderStatus From, WorkOrderStatus To, DateTimeOffset At);

public sealed class LabourEntry
{
    public Guid Id { get; set; }
    public int Minutes { get; set; }
    public string? Note { get; set; }
    public string ByName { get; set; } = "";
    public DateTimeOffset At { get; set; }
}

/// <summary>
/// A job on one asset. Its site comes from the asset (Work Orders' copy of it), so site scope follows
/// the asset. Every move of the life cycle has its own Cannot…Reason; endpoints answer 409 with it.
/// </summary>
public sealed class WorkOrder
{
    public const int TitleMax = 160;
    public const int DescriptionMax = 4000;
    public const int NoteMax = 2000;

    private WorkOrder() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }

    /// <summary>WO-000001, numbered per client, never reused.</summary>
    public string Number { get; private set; } = "";
    public Guid AssetId { get; private set; }

    /// <summary>The asset's site when the work order was raised; follows the asset if it moves.</summary>
    public Guid? SiteId { get; private set; }
    public string Title { get; private set; } = "";
    public string Description { get; private set; } = "";
    public Priority Priority { get; private set; }
    public DateOnly? DueOn { get; private set; }
    public WorkOrderStatus Status { get; private set; }
    public Guid? RequesterId { get; private set; }
    public string RequesterName { get; private set; } = "";
    public Guid? AssigneeId { get; private set; }
    public string? AssigneeName { get; private set; }

    /// <summary>The PM schedule that raised it, if any. Only one open work order per schedule and asset.</summary>
    public Guid? ScheduleId { get; private set; }
    public List<ChecklistItem> Checklist { get; private set; } = [];
    public List<WorkNote> Notes { get; private set; } = [];
    public List<LabourEntry> Labour { get; private set; } = [];

    /// <summary>Every status change since milestone 06 (older work orders start with an empty history).</summary>
    public List<StatusStep> History { get; private set; } = [];

    /// <summary>Hours spent on hold: closed holds, plus an open one until <paramref name="now"/>.</summary>
    public double HoursOnHold(DateTimeOffset now)
    {
        double hours = 0;
        DateTimeOffset? since = null;
        foreach (var step in History.OrderBy(h => h.At))
        {
            if (step.To == WorkOrderStatus.OnHold) since ??= step.At;
            else if (since is { } start) { hours += (step.At - start).TotalHours; since = null; }
        }

        if (since is { } open) hours += (now - open).TotalHours;
        return hours;
    }

    public int TimesOnHold => History.Count(h => h.To == WorkOrderStatus.OnHold);
    public string? HoldReason { get; private set; }
    public string? CancelReason { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    public string? CompletedByName { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }

    public int LabourMinutes => Labour.Sum(l => l.Minutes);

    public static readonly WorkOrderStatus[] OpenStatuses =
        [WorkOrderStatus.Requested, WorkOrderStatus.Approved, WorkOrderStatus.Assigned, WorkOrderStatus.InProgress, WorkOrderStatus.OnHold];

    public bool IsOpen => OpenStatuses.Contains(Status);

    public bool IsOverdue(DateOnly today) => IsOpen && DueOn is { } due && due < today;

    public static WorkOrder Raise(Guid tenantId, string number, Guid assetId, Guid? siteId, string title, string description, Priority priority,
        DateOnly? dueOn, PersonRef? requester, string requesterName, IEnumerable<(string Text, string? Unit)> checklist, Guid? scheduleId,
        bool approved, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(now),
        TenantId = tenantId,
        Number = number,
        AssetId = assetId,
        SiteId = siteId,
        Title = title.Trim(),
        Description = description.Trim(),
        Priority = priority,
        DueOn = dueOn,
        Status = approved ? WorkOrderStatus.Approved : WorkOrderStatus.Requested,
        RequesterId = requester?.UserId,
        RequesterName = requesterName,
        ScheduleId = scheduleId,
        Checklist = checklist.Select(c => new ChecklistItem { Id = Guid.CreateVersion7(now), Text = c.Text.Trim(), Unit = string.IsNullOrWhiteSpace(c.Unit) ? null : c.Unit.Trim() }).ToList(),
        CreatedAt = now,
        UpdatedAt = now,
    };

    private string Label => $"{Number} is {StatusText(Status)}";

    public static string StatusText(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.InProgress => "in progress",
        WorkOrderStatus.OnHold => "on hold",
        _ => s.ToString().ToLowerInvariant(),
    };

    public string? CannotEditReason() => IsOpen ? null : $"{Label}, so it can't be changed. Reopen it first if work is still needed.";

    public string? CannotApproveReason() => Status == WorkOrderStatus.Requested ? null : $"{Label}. Only a requested work order can be approved.";

    public string? CannotAssignReason() => Status is WorkOrderStatus.Approved or WorkOrderStatus.Assigned or WorkOrderStatus.InProgress or WorkOrderStatus.OnHold
        ? null
        : Status == WorkOrderStatus.Requested ? $"{Number} hasn't been approved yet. Approve it before assigning someone." : $"{Label}, so it can't be assigned.";

    public string? CannotStartReason() => Status == WorkOrderStatus.Assigned ? null
        : Status is WorkOrderStatus.Requested or WorkOrderStatus.Approved ? $"{Number} has no one assigned yet. Assign it first."
        : $"{Label}, so it can't be started.";

    public string? CannotHoldReason() => Status == WorkOrderStatus.InProgress ? null : $"{Label}. Only work in progress can be put on hold.";

    public string? CannotResumeReason() => Status == WorkOrderStatus.OnHold ? null : $"{Label}. Only work on hold can be resumed.";

    public string? CannotCompleteReason()
    {
        if (Status != WorkOrderStatus.InProgress) return $"{Label}. Start the work before completing it.";
        var open = Checklist.Where(c => !c.Done).ToList();
        if (open.Count > 0) return $"{open.Count} checklist item(s) aren't done yet, starting with \"{open[0].Text}\". Tick them off first.";
        return null;
    }

    public string? CannotCloseReason() => Status == WorkOrderStatus.Completed ? null : $"{Label}. Only completed work can be closed.";

    public string? CannotCancelReason() => Status is WorkOrderStatus.Requested or WorkOrderStatus.Approved or WorkOrderStatus.Assigned
        ? null
        : $"{Label}, so it can't be cancelled." + (Status is WorkOrderStatus.InProgress or WorkOrderStatus.OnHold ? " Put it on hold, or complete it." : "");

    public string? CannotReopenReason() => Status == WorkOrderStatus.Completed ? null : $"{Label}. Only completed work that isn't closed yet can be reopened.";

    public void Approve(DateTimeOffset now) => Move(WorkOrderStatus.Approved, now);

    public void Assign(PersonRef assignee, DateTimeOffset now)
    {
        AssigneeId = assignee.UserId;
        AssigneeName = assignee.Name;
        if (Status == WorkOrderStatus.Approved) Status = WorkOrderStatus.Assigned;
        UpdatedAt = now;
    }

    public void Start(DateTimeOffset now) => Move(WorkOrderStatus.InProgress, now);

    public void Hold(string reason, DateTimeOffset now)
    {
        HoldReason = reason.Trim();
        Move(WorkOrderStatus.OnHold, now);
    }

    public void Resume(DateTimeOffset now)
    {
        HoldReason = null;
        Move(WorkOrderStatus.InProgress, now);
    }

    public void Complete(string byName, DateTimeOffset now)
    {
        CompletedAt = now;
        CompletedByName = byName;
        Move(WorkOrderStatus.Completed, now);
    }

    public void Close(DateTimeOffset now)
    {
        ClosedAt = now;
        Move(WorkOrderStatus.Closed, now);
    }

    public void Cancel(string reason, DateTimeOffset now)
    {
        CancelReason = reason.Trim();
        Move(WorkOrderStatus.Cancelled, now);
    }

    public void Reopen(DateTimeOffset now)
    {
        CompletedAt = null;
        CompletedByName = null;
        Move(WorkOrderStatus.InProgress, now);
    }

    public void Edit(string title, string description, Priority priority, DateOnly? dueOn, DateTimeOffset now)
    {
        Title = title.Trim();
        Description = description.Trim();
        Priority = priority;
        DueOn = dueOn;
        UpdatedAt = now;
    }

    public ChecklistItem AddChecklistItem(string text, string? unit, DateTimeOffset now)
    {
        var item = new ChecklistItem { Id = Guid.CreateVersion7(now), Text = text.Trim(), Unit = string.IsNullOrWhiteSpace(unit) ? null : unit.Trim() };
        Checklist = [.. Checklist, item];
        UpdatedAt = now;
        return item;
    }

    /// <summary>Why this checklist line can't be ticked this way, or null.</summary>
    public static string? CannotTickReason(ChecklistItem item, bool done, decimal? reading) =>
        done && item.NeedsReading && reading is null ? $"\"{item.Text}\" needs a reading in {item.Unit} before it can be ticked." : null;

    public void SetChecklistItem(Guid itemId, bool done, decimal? reading, string byName, DateTimeOffset now)
    {
        Checklist = Checklist.Select(c => c.Id != itemId ? c : new ChecklistItem
        {
            Id = c.Id, Text = c.Text, Unit = c.Unit, Done = done, Reading = c.NeedsReading ? reading : null,
            DoneByName = done ? byName : null, DoneAt = done ? now : null,
        }).ToList();
        UpdatedAt = now;
    }

    public WorkNote AddNote(string text, string byName, DateTimeOffset now)
    {
        var note = new WorkNote { Id = Guid.CreateVersion7(now), Text = text.Trim(), AuthorName = byName, At = now };
        Notes = [.. Notes, note];
        UpdatedAt = now;
        return note;
    }

    public void AddLabour(int minutes, string? note, string byName, DateTimeOffset now)
    {
        Labour = [.. Labour, new LabourEntry { Id = Guid.CreateVersion7(now), Minutes = minutes, Note = note?.Trim(), ByName = byName, At = now }];
        UpdatedAt = now;
    }

    public void MoveToSite(Guid? siteId) => SiteId = siteId;

    private void Move(WorkOrderStatus to, DateTimeOffset now)
    {
        if (to != Status) History = [.. History, new StatusStep(Status, to, now)];
        Status = to;
        UpdatedAt = now;
    }
}

/// <summary>Work Orders' copy of an asset, kept in step by Assets' AssetChanged events.</summary>
public sealed class AssetCopy
{
    private AssetCopy() { }

    public Guid AssetId { get; private set; }
    public Guid TenantId { get; private set; }
    public string Tag { get; private set; } = "";
    public string Name { get; private set; } = "";
    public Guid TypeId { get; private set; }

    /// <summary>The asset type's name (from milestone 06; empty for copies made before).</summary>
    public string TypeName { get; private set; } = "";
    public Guid? SiteId { get; private set; }
    public bool Retired { get; private set; }
    public DateTimeOffset ChangedAt { get; private set; }

    public static AssetCopy Create(Guid tenantId, Guid assetId) => new() { TenantId = tenantId, AssetId = assetId, ChangedAt = DateTimeOffset.MinValue };

    public bool TryApply(string tag, string name, Guid typeId, Guid? siteId, bool retired, DateTimeOffset at)
    {
        if (at < ChangedAt) return false;
        (Tag, Name, TypeId, SiteId, Retired, ChangedAt) = (tag, name, typeId, siteId, retired, at);
        return true;
    }
}

/// <summary>Per-client state: when Work Orders asked Assets for its assets (a one-off backfill).</summary>
public sealed class ClientState
{
    private ClientState() { }

    public Guid TenantId { get; private set; }
    public DateTimeOffset? AssetsRequestedAt { get; private set; }

    public static ClientState Create(Guid tenantId) => new() { TenantId = tenantId };

    public void AssetsRequested(DateTimeOffset at) => AssetsRequestedAt = at;
}
