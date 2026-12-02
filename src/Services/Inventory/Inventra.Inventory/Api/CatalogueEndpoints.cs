using Inventra.BuildingBlocks.Clients;
using Inventra.BuildingBlocks.Data;
using Inventra.BuildingBlocks.Http;
using Inventra.Contracts.Inventory;
using Inventra.Inventory.Data;
using Inventra.Inventory.Domain;
using Microsoft.EntityFrameworkCore;
using Wolverine.EntityFrameworkCore;
using static Inventra.Inventory.Api.Rules;

namespace Inventra.Inventory.Api;

/// <summary>
/// The parts catalogue (company-wide: anyone with inventory.read can see it, inventory.manage at any site
/// edits it) and the stores (each at a site; people see only stores at their sites).
/// </summary>
public static class CatalogueEndpoints
{
    public static RouteGroupBuilder MapCatalogueEndpoints(this RouteGroupBuilder app)
    {
        var parts = app.MapGroup("/parts").WithTags("Parts");
        parts.MapGet("/", ListParts).RequirePermission(Read, Manage).Produces<PartPage>()
            .WithSummary("The parts catalogue, by number. Filter by search (number or name), category, assetTypeId (fits that type) and active (default true; false for archived).");
        parts.MapGet("/{id:guid}", GetPart).RequirePermission(Read, Manage).Produces<PartResponse>().ProducesProblem(404);
        parts.MapPost("/", CreatePart).RequirePermission(Manage).Produces<PartResponse>(201).ProducesValidationProblem().ProducesProblem(409);
        parts.MapPut("/{id:guid}", UpdatePart).RequirePermission(Manage).Produces<PartResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        parts.MapPost("/{id:guid}/archive", ArchivePart).RequirePermission(Manage).Produces<PartResponse>().ProducesProblem(404).ProducesProblem(409);
        parts.MapPost("/{id:guid}/restore", RestorePart).RequirePermission(Manage).Produces<PartResponse>().ProducesProblem(404).ProducesProblem(409);

        var stores = app.MapGroup("/stores").WithTags("Stores");
        stores.MapGet("/", ListStores).RequirePermission(Read, Manage).Produces<List<StoreResponse>>()
            .WithSummary("Stores at the caller's sites. Filter by siteId.");
        stores.MapGet("/{id:guid}", GetStore).RequirePermission(Read, Manage).Produces<StoreResponse>().ProducesProblem(404);
        stores.MapPost("/", CreateStore).RequirePermission(Manage).Produces<StoreResponse>(201).ProducesValidationProblem().ProducesProblem(409);
        stores.MapPut("/{id:guid}", UpdateStore).RequirePermission(Manage).Produces<StoreResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409);
        return app;
    }

    // ---- parts ----------------------------------------------------------------------------------

    internal static PartChanged Changed(Part p, DateTimeOffset at) => new(p.TenantId, p.Id, p.Number, p.Name, p.Category, p.Unit, p.Active, at);

    private static async Task<PartResponse> PartAsync(Part p, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var storeIds = await VisibleStores(db, caller).Select(s => s.Id).ToListAsync(ct);
        var totals = await db.StockLevels.Where(l => l.PartId == p.Id && storeIds.Contains(l.StoreId))
            .GroupBy(l => l.PartId).Select(g => new { OnHand = g.Sum(l => l.OnHand), Reserved = g.Sum(l => l.Reserved) }).FirstOrDefaultAsync(ct);
        var all = await db.StockLevels.Where(l => l.PartId == p.Id)
            .GroupBy(l => l.PartId).Select(g => new { OnHand = g.Sum(l => l.OnHand), Reserved = g.Sum(l => l.Reserved) }).FirstOrDefaultAsync(ct);
        var onHand = totals?.OnHand ?? 0;
        var reserved = totals?.Reserved ?? 0;
        return new PartResponse(p.Id, p.Number, p.Name, p.Description, p.Unit, p.Category, p.CompatibleTypeIds, p.UnitCost, p.Active,
            onHand, reserved, onHand - reserved, p.UpdatedAt, p.Version, p.CannotArchiveReason(all?.OnHand ?? 0, all?.Reserved ?? 0));
    }

    internal static async Task<IResult> ListParts(string? search, string? category, Guid? assetTypeId, bool? active, int? page, int? pageSize,
        ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var query = db.Parts.AsNoTracking().Where(p => p.Active == (active ?? true));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = $"%{search.Trim()}%";
            query = query.Where(p => EF.Functions.ILike(p.Number, term) || EF.Functions.ILike(p.Name, term));
        }

        if (!string.IsNullOrWhiteSpace(category)) query = query.Where(p => p.Category == category.Trim());
        if (assetTypeId is { } type) query = query.Where(p => p.CompatibleTypeIds.Count == 0 || p.CompatibleTypeIds.Contains(type));
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var number = Math.Max(page ?? 1, 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderBy(p => p.NormalizedNumber).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        var items = new List<PartResponse>();
        foreach (var p in rows) items.Add(await PartAsync(p, caller, db, ct));
        return TypedResults.Ok(new PartPage(items, total, number, size));
    }

    internal static async Task<IResult> GetPart(Guid id, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var p = await db.Parts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return p is null ? NoSuchPart() : TypedResults.Ok(await PartAsync(p, caller, db, ct));
    }

    private static (string Number, string Name, string Description, string Unit, string Category, List<Guid> Types, decimal Cost)? CheckPart(PartRequest r, FieldErrors errors)
    {
        if (string.IsNullOrWhiteSpace(r.Number) || r.Number.Trim().Length > Part.NumberMax)
            errors.Add("number", $"Enter the part number (up to {Part.NumberMax} characters), e.g. BRG-6204-2RS.");
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > Part.NameMax)
            errors.Add("name", $"Enter the part's name (up to {Part.NameMax} characters), e.g. Deep groove ball bearing 6204.");
        if (r.Description?.Length > Part.DescriptionMax) errors.Add("description", $"Use {Part.DescriptionMax} characters or fewer.");
        if (string.IsNullOrWhiteSpace(r.Unit) || r.Unit.Trim().Length > Part.UnitMax)
            errors.Add("unit", "Enter the unit it's counted in (up to 16 characters): each, m, l, kg…");
        if (r.Category?.Trim().Length > Part.CategoryMax) errors.Add("category", $"Use {Part.CategoryMax} characters or fewer.");
        if (r.UnitCost is < 0 or > 10_000_000m) errors.Add("unitCost", "Enter the cost of one unit, from 0 to 10,000,000.");
        else if (r.UnitCost is { } c && decimal.Round(c, 4) != c) errors.Add("unitCost", "Use at most 4 decimals.");
        if (r.CompatibleTypeIds?.Count > 50) errors.Add("compatibleTypeIds", "Choose up to 50 asset types.");
        if (errors.Any) return null;
        return (r.Number!, r.Name!, r.Description ?? "", r.Unit!, r.Category ?? "", r.CompatibleTypeIds?.ToList() ?? [], r.UnitCost ?? 0);
    }

    private static IResult NumberTaken(string number) =>
        new FieldErrors().Add("number", $"Part number {number.Trim()} is already in your catalogue. Use another number, or edit that part.").ToResult();

    internal static async Task<IResult> CreatePart(PartRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (CheckPart(request, errors) is not { } v) return errors.ToResult();
        var normalized = Part.Normalize(v.Number);
        if (await db.Parts.AnyAsync(p => p.NormalizedNumber == normalized, ct)) return NumberTaken(v.Number);
        var now = clock.GetUtcNow();
        var part = Part.Create(caller.TenantId, v.Number, v.Name, v.Description, v.Unit, v.Category, v.Types, v.Cost, now);
        db.Parts.Add(part);
        await outbox.PublishAsync(caller.Activity(Service, "part.created", "part", part.Id, $"Added part {part.Number} {part.Name} ({part.Unit}).", now));
        await outbox.PublishAsync(Changed(part, now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(InventoryDbContext.PartNumberIndex))
        {
            return NumberTaken(v.Number);
        }

        return TypedResults.Created($"/parts/{part.Id}", await PartAsync(part, caller, db, ct));
    }

    internal static async Task<IResult> UpdatePart(Guid id, PartRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (part is null) return NoSuchPart();
        var errors = new FieldErrors();
        if (CheckPart(request, errors) is not { } v) return errors.ToResult();
        var normalized = Part.Normalize(v.Number);
        if (normalized != part.NormalizedNumber && await db.Parts.AnyAsync(p => p.NormalizedNumber == normalized, ct)) return NumberTaken(v.Number);
        if (!v.Unit.Trim().Equals(part.Unit, StringComparison.OrdinalIgnoreCase) && await db.StockLevels.AnyAsync(l => l.PartId == id && (l.OnHand != 0 || l.Reserved != 0), ct))
            return Problems.Conflict($"{part.Number} has stock in {part.Unit}, so its unit can't change. Bring its stock to zero first, or add a new part.");
        var now = clock.GetUtcNow();
        part.Update(v.Number, v.Name, v.Description, v.Unit, v.Category, v.Types, v.Cost, now);
        await outbox.PublishAsync(caller.Activity(Service, "part.updated", "part", part.Id, $"Changed part {part.Number} {part.Name}.", now));
        await outbox.PublishAsync(Changed(part, now));
        try
        {
            if (await SaveAsync(outbox, ct, $"Someone else changed {part.Number} at the same moment. Reload it and try again.") is { } clash) return clash;
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(InventoryDbContext.PartNumberIndex))
        {
            return NumberTaken(v.Number);
        }

        return TypedResults.Ok(await PartAsync(part, caller, db, ct));
    }

    internal static async Task<IResult> ArchivePart(Guid id, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (part is null) return NoSuchPart();
        var levels = await db.StockLevels.Where(l => l.PartId == id).ToListAsync(ct);
        if (part.CannotArchiveReason(levels.Sum(l => l.OnHand), levels.Sum(l => l.Reserved)) is { } why) return Problems.Conflict(why);
        var now = clock.GetUtcNow();
        part.Archive(now);
        await outbox.PublishAsync(caller.Activity(Service, "part.archived", "part", part.Id, $"Archived part {part.Number} {part.Name}.", now));
        await outbox.PublishAsync(Changed(part, now));
        return await SaveAsync(outbox, ct) ?? TypedResults.Ok(await PartAsync(part, caller, db, ct));
    }

    internal static async Task<IResult> RestorePart(Guid id, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var part = await db.Parts.FirstOrDefaultAsync(p => p.Id == id, ct);
        if (part is null) return NoSuchPart();
        if (part.Active) return Problems.Conflict($"{part.Number} isn't archived.");
        var now = clock.GetUtcNow();
        part.Restore(now);
        await outbox.PublishAsync(caller.Activity(Service, "part.restored", "part", part.Id, $"Restored part {part.Number} {part.Name}.", now));
        await outbox.PublishAsync(Changed(part, now));
        return await SaveAsync(outbox, ct) ?? TypedResults.Ok(await PartAsync(part, caller, db, ct));
    }

    // ---- stores ---------------------------------------------------------------------------------

    private static async Task<StoreResponse> StoreAsync(Store s, InventoryDbContext db, CancellationToken ct)
    {
        var site = await db.Sites.AsNoTracking().Where(x => x.SiteId == s.SiteId).Select(x => x.Name).FirstOrDefaultAsync(ct);
        var levels = await db.StockLevels.AsNoTracking().Where(l => l.StoreId == s.Id).ToListAsync(ct);
        return new StoreResponse(s.Id, s.SiteId, site ?? "", s.Name, s.Active, levels.Count(l => l.OnHand != 0 || l.Reserved != 0 || l.MinLevel != 0),
            levels.Count(l => l.IsLow));
    }

    internal static async Task<IResult> ListStores(Guid? siteId, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var query = VisibleStores(db, caller).AsNoTracking();
        if (siteId is { } site) query = query.Where(s => s.SiteId == site);
        var items = new List<StoreResponse>();
        foreach (var s in await query.OrderBy(s => s.NormalizedName).ToListAsync(ct)) items.Add(await StoreAsync(s, db, ct));
        return TypedResults.Ok(items);
    }

    internal static async Task<IResult> GetStore(Guid id, ClientCaller caller, InventoryDbContext db, CancellationToken ct)
    {
        var s = await db.Stores.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return s is null || !CanSee(caller, s) ? NoSuchStore() : TypedResults.Ok(await StoreAsync(s, db, ct));
    }

    /// <summary>The site, or the problem to answer. A client from before Inventory existed gets its sites from Access once.</summary>
    private static async Task<IResult?> SiteProblemAsync(Guid siteId, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var site = await db.Sites.AsNoTracking().FirstOrDefaultAsync(s => s.SiteId == siteId, ct);
        if (site is not null) return site.CannotHostStoresReason() is { } why ? new FieldErrors().Add("siteId", why).ToResult() : null;
        var state = await db.Clients.SingleOrDefaultAsync(ct);
        if (state?.SitesRequestedAt is not null)
            return new FieldErrors().Add("siteId", "That site doesn't exist in your company. Reload the page and choose another.").ToResult();
        var now = clock.GetUtcNow();
        if (state is null) db.Clients.Add(state = ClientState.Create(caller.TenantId));
        state.SitesRequested(now);
        await outbox.PublishAsync(new InventorySitesRequested(caller.TenantId, now));
        await outbox.SaveChangesAndFlushMessagesAsync(ct);
        return Problems.Conflict("Your company's sites are still being loaded into inventory. Try again in a few seconds.");
    }

    private static IResult NameTaken(string name) =>
        new FieldErrors().Add("name", $"This site already has a store called {name.Trim()}. Choose another name.").ToResult();

    internal static async Task<IResult> CreateStore(StoreRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var errors = new FieldErrors();
        if (request.SiteId is null) errors.Add("siteId", "Choose the site the store is at.");
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > Store.NameMax)
            errors.Add("name", $"Enter the store's name (up to {Store.NameMax} characters), e.g. Main workshop store.");
        if (errors.Any) return errors.ToResult();
        if (!caller.HasAt(Manage, request.SiteId)) return Problems.Forbidden(NeedManage("add a store there"));
        if (await SiteProblemAsync(request.SiteId!.Value, caller, db, outbox, clock, ct) is { } problem) return problem;
        var normalized = request.Name!.Trim().ToLowerInvariant();
        if (await db.Stores.AnyAsync(s => s.SiteId == request.SiteId && s.NormalizedName == normalized, ct)) return NameTaken(request.Name);

        var now = clock.GetUtcNow();
        var store = Store.Create(caller.TenantId, request.SiteId.Value, request.Name, now);
        db.Stores.Add(store);
        await outbox.PublishAsync(caller.Activity(Service, "store.created", "store", store.Id, $"Added the store {store.Name}.", now));
        try
        {
            await outbox.SaveChangesAndFlushMessagesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(InventoryDbContext.StoreNameIndex))
        {
            return NameTaken(request.Name);
        }

        return TypedResults.Created($"/stores/{store.Id}", await StoreAsync(store, db, ct));
    }

    internal static async Task<IResult> UpdateStore(Guid id, StoreRequest request, ClientCaller caller, InventoryDbContext db, IDbContextOutbox<InventoryDbContext> outbox,
        TimeProvider clock, CancellationToken ct)
    {
        var store = await db.Stores.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (store is null || !CanSee(caller, store)) return NoSuchStore();
        if (!caller.HasAt(Manage, store.SiteId)) return Problems.Forbidden(NeedManage("change this store"));
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > Store.NameMax)
            return new FieldErrors().Add("name", $"Enter the store's name (up to {Store.NameMax} characters).").ToResult();
        if (request.SiteId is { } site && site != store.SiteId)
            return new FieldErrors().Add("siteId", "A store can't move to another site. Add a store there and transfer the stock.").ToResult();
        var normalized = request.Name.Trim().ToLowerInvariant();
        if (normalized != store.NormalizedName && await db.Stores.AnyAsync(s => s.SiteId == store.SiteId && s.NormalizedName == normalized, ct)) return NameTaken(request.Name);
        if (request.Active == false && store.Active && await db.StockLevels.AnyAsync(l => l.StoreId == id && l.Reserved > 0, ct))
            return Problems.Conflict($"{store.Name} has stock reserved for work orders. Release or use it before closing the store.");

        var now = clock.GetUtcNow();
        store.Rename(request.Name);
        store.SetActive(request.Active ?? store.Active);
        await outbox.PublishAsync(caller.Activity(Service, "store.updated", "store", store.Id, $"Changed the store {store.Name}{(store.Active ? "" : " (closed)")}.", now));
        try
        {
            if (await SaveAsync(outbox, ct) is { } clash) return clash;
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation(InventoryDbContext.StoreNameIndex))
        {
            return NameTaken(request.Name);
        }

        return TypedResults.Ok(await StoreAsync(store, db, ct));
    }
}
