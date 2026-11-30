using Inventra.WorkOrders.Domain;

namespace Inventra.WorkOrders.Api;

// Requests take strings for choices (priority, unit) so a wrong value gets a plain field error.
// Responses use enums, serialised in snake_case (e.g. "in_progress", "on_hold").

public sealed record ChecklistItemRequest(string? Text, string? Unit);

/// <summary>Raises a work order on an asset. Priority: low, normal (default), high or urgent. DueOn: YYYY-MM-DD.</summary>
public sealed record RaiseWorkOrderRequest(
    Guid? AssetId, string? Title, string? Description, string? Priority, DateOnly? DueOn, IReadOnlyList<ChecklistItemRequest>? Checklist);

public sealed record EditWorkOrderRequest(string? Title, string? Description, string? Priority, DateOnly? DueOn);

public sealed record AssignRequest(Guid? AssigneeId);

public sealed record ReasonRequest(string? Reason);

public sealed record CompleteRequest(string? Note);

/// <summary>Ticks or unticks a checklist line. Lines with a unit need a reading to be ticked.</summary>
public sealed record TickRequest(bool Done, decimal? Reading);

public sealed record NoteRequest(string? Text);

public sealed record LabourRequest(int? Minutes, string? Note);

public sealed record AssetSummaryRef(Guid Id, string Tag, string Name);

public sealed record PersonResponse(Guid UserId, string Name);

/// <summary>
/// A life-cycle move as the caller sees it: CannotReason is null when they can do it now, or says why not
/// (wrong status, missing permission, not assigned to them). The UI shows it on the disabled button.
/// Action: approve, assign, start, hold, resume, complete, close, cancel, reopen.
/// </summary>
public sealed record ActionOption(string Action, string? CannotReason);

public sealed record WorkOrderSummary(
    Guid Id, string Number, string Title, WorkOrderStatus Status, Priority Priority, AssetSummaryRef Asset, Guid? SiteId,
    DateOnly? DueOn, bool Overdue, PersonResponse? Assignee, string RequesterName, Guid? ScheduleId, DateTimeOffset UpdatedAt);

public sealed record WorkOrderPage(IReadOnlyList<WorkOrderSummary> Items, int Total, int Page, int PageSize);

public sealed record WorkOrderResponse(
    Guid Id,
    string Number,
    string Title,
    string Description,
    WorkOrderStatus Status,
    Priority Priority,
    AssetSummaryRef Asset,
    Guid? SiteId,
    DateOnly? DueOn,
    bool Overdue,
    PersonResponse? Requester,
    string RequesterName,
    PersonResponse? Assignee,
    Guid? ScheduleId,
    IReadOnlyList<ChecklistItem> Checklist,
    IReadOnlyList<WorkNote> Notes,
    IReadOnlyList<LabourEntry> Labour,
    int LabourMinutes,
    string? HoldReason,
    string? CancelReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    string? CompletedByName,
    DateTimeOffset? ClosedAt,
    string? CannotEditReason,
    IReadOnlyList<ActionOption> Actions);

/// <summary>
/// A PM schedule. Target either one asset (AssetId) or every asset of a type at a site (AssetTypeId +
/// SiteId). Unit: days, weeks, months or meter (then MeterUnit, e.g. "h"). FirstDueOn starts calendar
/// schedules. AutoApprove raises work orders as Approved instead of Requested.
/// </summary>
public sealed record ScheduleRequest(
    string? Title, string? Description, Guid? AssetId, Guid? AssetTypeId, Guid? SiteId, int? Every, string? Unit, string? MeterUnit,
    int? LeadDays, string? Priority, bool? AutoApprove, IReadOnlyList<ChecklistItemRequest>? Checklist, DateOnly? FirstDueOn, bool? Active);

public sealed record ScheduleResponse(
    Guid Id, string Title, string Description, Guid? AssetId, Guid? AssetTypeId, Guid? SiteId, int Every, IntervalUnit Unit, string? MeterUnit,
    int LeadDays, Priority Priority, bool AutoApprove, IReadOnlyList<ChecklistTemplateItem> Checklist, DateOnly? NextDueOn, bool Active,
    int OpenWorkOrders)
{
    public static ScheduleResponse From(PmSchedule s, int open) => new(s.Id, s.Title, s.Description, s.AssetId, s.AssetTypeId, s.SiteId,
        s.Every, s.Unit, s.MeterUnit, s.LeadDays, s.Priority, s.AutoApprove, s.Checklist, s.NextDueOn, s.Active, open);
}

/// <summary>Records a meter reading on an asset, e.g. { unit: "h", value: 1250 }.</summary>
public sealed record ReadingRequest(string? Unit, decimal? Value);

public sealed record ReadingResponse(Guid Id, Guid AssetId, string Unit, decimal Value, DateTimeOffset At, string Source)
{
    public static ReadingResponse From(MeterReading r) => new(r.Id, r.AssetId, r.Unit, r.Value, r.At, r.Source);
}

/// <summary>What a run of the PM generator did for the company.</summary>
public sealed record PmRunResponse(int Raised, int SkippedOpen, IReadOnlyList<string> Numbers);
