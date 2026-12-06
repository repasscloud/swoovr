using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Bots;

/// <summary>D508 (#766): reading the flow a bot answers with.</summary>
public static class BotFlowStore
{
    public static string StarterKey(string mode) => "starter-" + mode;

    /// <summary>
    /// The newest published version a bot uses in a mode: the Admin's assigned flow if there is one, otherwise the mode's starter
    /// flow. Null when neither has a published version (the bot then sends its holding reply).
    /// </summary>
    public static async Task<BotFlowRef?> CurrentAsync(SwoovrDbContext db, Guid bot, string? mode, CancellationToken cancellationToken)
    {
        if (mode is null) return null;
        var assigned = await db.BotFlowAssignments.Where(a => a.BotAccountId == bot && a.ModeId == mode).Select(a => (Guid?)a.FlowId).SingleOrDefaultAsync(cancellationToken);
        var key = StarterKey(mode);
        var flow = assigned ?? await db.BotFlows.Where(f => f.Key == key).Select(f => (Guid?)f.Id).SingleOrDefaultAsync(cancellationToken);
        if (flow is null) return null;
        var version = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == flow && v.Status == BotFlowStatus.Published).SingleOrDefaultAsync(cancellationToken);
        return Ref(version);
    }

    /// <summary>A version by id, whatever its status now (a chat pinned to a retired version keeps it until it moves on).</summary>
    public static async Task<BotFlowRef?> VersionAsync(SwoovrDbContext db, Guid? id, CancellationToken cancellationToken) =>
        id is null ? null : Ref(await db.BotFlowVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == id && v.Status != BotFlowStatus.Draft, cancellationToken));

    private static BotFlowRef? Ref(BotFlowVersion? version) =>
        version is not null && BotFlowGraph.Parse(version.Graph) is { } graph && graph.Validate().Count == 0 ? new BotFlowRef(version.Id, graph) : null;
}

/// <summary>
/// D506, D508: the "structured" provider. It answers from the bot's conversation flow (<see cref="BotFlowEngine"/>): authored
/// and deterministic, with no model and no network (D503). Without a published flow for the mode it sends the mode's holding
/// reply (<see cref="BotStructuredProvider"/>). Handoff options show only while <c>Bots:Handoff:Enabled</c> is on (D510).
/// </summary>
public sealed class StructuredFlowProvider(SwoovrDbContext db, IConfiguration configuration) : IBotResponseProvider
{
    public string Key => BotProviders.Structured;

    public async Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken)
    {
        var latest = await BotFlowStore.CurrentAsync(db, context.BotAccountId, context.ModeId, cancellationToken);
        if (latest is null) return await new BotStructuredProvider().RespondAsync(context, cancellationToken);
        var pinned = await BotFlowStore.VersionAsync(db, context.FlowVersionId, cancellationToken);
        var step = BotFlowEngine.Run(context, pinned, latest, context.HandoffPending, HandoffEnabled(configuration) && HandoffConnected);
        return new BotTurnResult(step.Outputs, step.Outcome, step.VersionId, step.NodeId, step.HandoffCancelled, step.Topic,
            step.HandoffDeclined ? BotMetrics.HandoffDeclined : null, step.Unanswered);
    }

    /// <summary>
    /// PR 784 review: the person option is offered only once handoff can complete. D510 (#768) connects it (BotHandoffSteps), so
    /// from here only <c>Bots:Handoff:Enabled</c> decides.
    /// </summary>
    public const bool HandoffConnected = true;

    /// <summary>D510: on locally and in UAT (D321), off in production until Q214 is answered.</summary>
    public static bool HandoffEnabled(IConfiguration configuration) => configuration.GetValue("Bots:Handoff:Enabled", false);

    /// <summary>
    /// D527 (#860): while a request is open, the member's typed messages go to the team as one conversation. Needs handoff on
    /// too. On locally and in UAT (D321); production refuses to start with it on until a Privacy Notice that covers it is in
    /// force (Q220, HostingPolicy). Off: D510 as before (only the question is shared).
    /// </summary>
    public const string ConversationSwitch = "Bots:Handoff:Conversation:Enabled";
    public static bool ConversationEnabled(IConfiguration? configuration) =>
        configuration is not null && HandoffEnabled(configuration) && configuration.GetValue(ConversationSwitch, false);

    /// <summary>
    /// D556 (#893, Q224.1 A): photos a member sends while a request is open go to the team (<see cref="HandoffPhotoPolicy"/>).
    /// Needs the conversation switch too, and only for a request whose accepted consent shares follow-ups (D527). On locally and
    /// in UAT (D321); production refuses to start with it on until notice 0.27 is in force (HostingPolicy).
    /// </summary>
    public const string PhotosSwitch = "Bots:Handoff:Photos:Enabled";
    public static bool PhotosEnabled(IConfiguration? configuration) =>
        ConversationEnabled(configuration) && configuration!.GetValue(PhotosSwitch, false);
}

/// <summary>
/// D508: the starter flows for the four modes, from the JSON files built into the API (<c>Bots/Seed</c>).
/// - The seed is idempotent and never overwrites an Admin's work.
/// - A missing flow is created with its seed published as version 1.
/// - A flow whose published version is still an earlier seed, with no draft or version after it, gets the new seed published as the
///   next version (so improved starter content reaches untouched flows).
/// - Anything an Admin edited or published is left alone.
///
/// Runs once at start (<see cref="BotFlowSeedStartup"/>); safe on two hosts at once (the unique key and version numbers decide).
/// </summary>
public static class BotFlowSeeder
{
    public static IReadOnlyList<(string Mode, string Json)> Seeds()
    {
        var assembly = typeof(BotFlowSeeder).Assembly;
        return ConnectionModeIds.All.Select(mode =>
        {
            using var stream = assembly.GetManifestResourceStream($"Swoovr.Api.Bots.Seed.{mode}.json") ?? throw new InvalidOperationException("Missing seed flow " + mode);
            using var reader = new StreamReader(stream);
            return (mode, reader.ReadToEnd());
        }).ToList();
    }

    public static string Hash(string json) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    /// <summary>Returns how many seed versions were published.</summary>
    public static async Task<int> SeedAsync(SwoovrDbContext db, DateTimeOffset now, CancellationToken cancellationToken, IReadOnlyList<(string Mode, string Json)>? seeds = null)
    {
        var published = 0;
        foreach (var (mode, json) in seeds ?? Seeds())
        {
            var graph = BotFlowGraph.Parse(json) ?? throw new InvalidOperationException($"Seed flow {mode} is not valid JSON.");
            if (graph.Validate() is { Count: > 0 } errors) throw new InvalidOperationException($"Seed flow {mode} is invalid: {string.Join("; ", errors)}");
            var hash = Hash(json);
            var key = BotFlowStore.StarterKey(mode);
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                var flow = await db.BotFlows.SingleOrDefaultAsync(f => f.Key == key, cancellationToken);
                if (flow is null)
                {
                    flow = new BotFlow { Id = Guid.NewGuid(), Key = key, ModeId = mode, Name = "Starter: " + mode, CreatedAt = now };
                    db.BotFlows.Add(flow);
                }
                else
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_flows WHERE id = {flow.Id} FOR UPDATE", cancellationToken);
                    var versions = await db.BotFlowVersions.Where(v => v.FlowId == flow.Id).OrderBy(v => v.Number).ToListAsync(cancellationToken);
                    var newest = versions.LastOrDefault();
                    // Admin work (a draft, or a published version that isn't a seed) is never overwritten; nor is the same seed twice.
                    if (newest is null || newest.SeedHash is null || newest.SeedHash == hash || newest.Status != BotFlowStatus.Published) continue;
                    newest.Status = BotFlowStatus.Retired;
                    await db.SaveChangesAsync(cancellationToken);
                }
                var number = await db.BotFlowVersions.Where(v => v.FlowId == flow.Id).MaxAsync(v => (int?)v.Number, cancellationToken) ?? 0;
                db.BotFlowVersions.Add(new BotFlowVersion
                {
                    Id = Guid.NewGuid(), FlowId = flow.Id, Number = number + 1, Status = BotFlowStatus.Published, Graph = graph.Write(), CreatedAt = now, PublishedAt = now,
                    SeedHash = hash,
                });
                Audit.Record(db, now, null, "system", "bot.flow-seeded", "bot-flow", flow.Id.ToString(), $"{key}:v{number + 1}");
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                published++;
            }
            catch (DbUpdateException)
            {
                // Another host seeded it at the same moment.
                db.ChangeTracker.Clear();
            }
        }
        return published;
    }
}

/// <summary>D508: seeds the starter flows once when the API starts. Logs a count only; a failure is logged and the next start tries again.</summary>
public sealed class BotFlowSeedStartup(IServiceScopeFactory scopes, TimeProvider clock, ILogger<BotFlowSeedStartup> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var count = await BotFlowSeeder.SeedAsync(scope.ServiceProvider.GetRequiredService<SwoovrDbContext>(), clock.GetUtcNow(), stoppingToken);
            if (count > 0) log.LogInformation("Bot flows: {Count} starter versions published.", count);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested)
        { log.LogError("Bot flows: seeding failed ({ErrorType}); the next start tries again.", error.GetType().Name); }
    }
}
