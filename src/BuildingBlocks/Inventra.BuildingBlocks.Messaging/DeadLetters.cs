using Inventra.BuildingBlocks.Auth;
using Inventra.BuildingBlocks.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Inventra.BuildingBlocks.Messaging;

/// <summary>A message that failed every retry and was set aside in wolverine_dead_letters.</summary>
/// <param name="MessageType">Wolverine's name for the message, e.g. "Inventra.Contracts.Assets.AssetChanged".</param>
/// <param name="QueuedForReplay">True after a replay was asked for and before Wolverine has picked it up (a few seconds).</param>
public sealed record DeadLetter(
    Guid Id, string MessageType, string? ExceptionType, string? ExceptionMessage, string? Source, string? ReceivedAt,
    DateTimeOffset? FailedAt, int ReplayCount, bool QueuedForReplay);

public sealed record DeadLetterList(string Service, int Total, IReadOnlyList<DeadLetter> Items);

public sealed record DeadLetterCount(string Service, int Total);

/// <summary>The message that was replayed or discarded.</summary>
public sealed record DeadLetterChanged(Guid Id, string MessageType);

/// <summary>Reads and changes this service's dead letters with plain SQL on its own database.</summary>
public sealed class DeadLetterStore(string service, string connectionString)
{
    public string Service => service;

    private const string Table = MessagingExtensions.Schema + ".wolverine_dead_letters";

    public async Task<int> CountAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new NpgsqlCommand($"SELECT count(*) FROM {Table} WHERE archived_at IS NULL", connection);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    public async Task<DeadLetterList> ListAsync(int limit, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        var items = new List<DeadLetter>();
        await using (var command = new NpgsqlCommand($"""
            SELECT id, message_type, exception_type, exception_message, source, received_at,
                   coalesce(failed_at, sent_at, execution_time), coalesce(replay_count, 0), coalesce(replayable, false)
            FROM {Table} WHERE archived_at IS NULL
            ORDER BY coalesce(failed_at, sent_at, execution_time) DESC NULLS LAST, id
            LIMIT @limit
            """, connection))
        {
            command.Parameters.AddWithValue("limit", limit);
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(new DeadLetter(reader.GetGuid(0), reader.GetString(1), Text(reader, 2), Text(reader, 3), Text(reader, 4), Text(reader, 5),
                    reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6), reader.GetInt32(7), reader.GetBoolean(8)));
            }
        }

        await using var count = new NpgsqlCommand($"SELECT count(*) FROM {Table} WHERE archived_at IS NULL", connection);
        return new DeadLetterList(service, Convert.ToInt32(await count.ExecuteScalarAsync(ct)), items);
    }

    /// <summary>Marks the message replayable; Wolverine's durability agent moves it back to its queue within seconds.</summary>
    /// <returns>The message type, null when there is no such message, or "" when it was already waiting for a replay.</returns>
    public async Task<string?> ReplayAsync(Guid id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new NpgsqlCommand($"""
            WITH target AS (SELECT id, message_type, coalesce(replayable, false) AS queued FROM {Table} WHERE id = @id AND archived_at IS NULL),
                 changed AS (UPDATE {Table} d SET replayable = true FROM target WHERE d.id = target.id AND NOT target.queued RETURNING d.id)
            SELECT target.message_type, target.queued FROM target
            """, connection);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return reader.GetBoolean(1) ? "" : reader.GetString(0);
    }

    /// <returns>The message type of the deleted message, or null when there was none.</returns>
    public async Task<string?> DiscardAsync(Guid id, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var command = new NpgsqlCommand($"DELETE FROM {Table} WHERE id = @id RETURNING message_type", connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(ct) as string;
    }

    private async Task<NpgsqlConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    private static string? Text(NpgsqlDataReader reader, int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
}

/// <summary>
/// /platform/dead-letters on every service: failed messages, for the platform owner and support (PlatformPolicies.Operate).
/// The platform console reaches them through Tenancy (/platform/services/{service}/dead-letters), which writes the
/// platform audit; the gateway doesn't route these paths, so every change is audited.
/// </summary>
public static class DeadLetterEndpoints
{
    public const string Path = "/platform/dead-letters";

    public static IEndpointRouteBuilder MapDeadLetterEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Path).RequireAuthorization(PlatformPolicies.Operate).WithTags("Dead letters");
        group.MapGet("/", async (DeadLetterStore store, int? limit, CancellationToken ct) =>
                TypedResults.Ok(await store.ListAsync(Math.Clamp(limit ?? 100, 1, 500), ct)))
            .Produces<DeadLetterList>().WithSummary("Messages that failed every retry, newest first.");
        group.MapGet("/count", async (DeadLetterStore store, CancellationToken ct) => TypedResults.Ok(new DeadLetterCount(store.Service, await store.CountAsync(ct))))
            .Produces<DeadLetterCount>();
        group.MapPost("/{id:guid}/replay", async Task<IResult> (Guid id, DeadLetterStore store, ICurrentUser user, ILoggerFactory logs, CancellationToken ct) =>
            {
                var type = await store.ReplayAsync(id, ct);
                if (type is null) return NotFound();
                if (type == "") return Problems.Conflict("This message is already waiting to be tried again. Reload the list in a few seconds.");
                logs.CreateLogger(typeof(DeadLetterEndpoints)).LogWarning("{Actor} replayed dead letter {Id} ({Type}).", user.Name, id, type);
                return TypedResults.Ok(new DeadLetterChanged(id, type));
            })
            .Produces<DeadLetterChanged>().ProducesProblem(404).ProducesProblem(409)
            .WithSummary("Puts the message back on its queue; it's handled again within a few seconds.");
        group.MapDelete("/{id:guid}", async Task<IResult> (Guid id, DeadLetterStore store, ICurrentUser user, ILoggerFactory logs, CancellationToken ct) =>
            {
                var type = await store.DiscardAsync(id, ct);
                if (type is null) return NotFound();
                logs.CreateLogger(typeof(DeadLetterEndpoints)).LogWarning("{Actor} discarded dead letter {Id} ({Type}).", user.Name, id, type);
                return TypedResults.Ok(new DeadLetterChanged(id, type));
            })
            .Produces<DeadLetterChanged>().ProducesProblem(404).WithSummary("Throws the message away for good.");
        return app;
    }

    private static IResult NotFound() => Problems.NotFound("This failed message isn't there any more: it was replayed or discarded. Reload the list.");

    internal static void Register(IServiceCollection services, string service, string connectionString) =>
        services.AddSingleton(new DeadLetterStore(service, connectionString));
}
