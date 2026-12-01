using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;
using static Swoovr.Api.Accounts.AdminEndpoints;

namespace Swoovr.Api.Bots;

/// <summary>
/// D509 (#767, DEFAULT): Admin → Bots → Conversation flows. Admin only; every change needs a recent sign-in (D481: 2 hours for an Admin) and MFA
/// through <see cref="MfaPrivilegedMiddleware"/>, like every /api/admin write). Bots a conflict of interest keeps an Admin away
/// from are left out of the dependency view, and their flow can't be assigned by that Admin. Audit entries hold ids and machine
/// values only, never the flow's copy.
///
/// Versions (D508): each flow has at most one draft. A draft can be saved while invalid, with a revision for concurrent edits
/// (409 revision-conflict). Publishing needs a valid draft; it retires the current published version and publishes the draft in
/// one transaction with the flow row locked. A published version never changes (a database trigger backs that up). Rollback is a
/// new draft copied from an older version, then published. Preview runs the engine in memory and writes nothing.
///
/// Flows are Swoovr's own authored copy, not member content, so these routes aren't in the sensitive-access log
/// (<see cref="StaffAccessPolicy.Classify"/>); their changes are in the audit log.
/// </summary>
public static class BotFlowEndpoints
{
    public static void Map(WebApplication app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization();

        // Every flow with its dependency view, and every bot's authorised modes with the flow each uses.
        admin.MapGet("/bot-flows", async (ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var flows = await db.BotFlows.AsNoTracking().OrderBy(f => f.ModeId).ThenBy(f => f.Name).ToListAsync(token);
            var versions = await db.BotFlowVersions.Where(v => v.Status != BotFlowStatus.Retired).Select(v => new { v.FlowId, v.Number, v.Status }).ToListAsync(token);
            var slots = await SlotsAsync(db, current!.Account!.Id, token);
            return Results.Ok(new BotFlowListView(flows.Select(f => new BotFlowSummaryView(f.Id, f.Key, f.ModeId, f.Name,
                versions.FirstOrDefault(v => v.FlowId == f.Id && v.Status == BotFlowStatus.Published)?.Number,
                versions.Any(v => v.FlowId == f.Id && v.Status == BotFlowStatus.Draft), UsedBy(f, flows, slots))).ToList(), slots));
        });

        admin.MapGet("/bot-flows/{id:guid}", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var flows = await db.BotFlows.AsNoTracking().ToListAsync(token);
            if (flows.FirstOrDefault(f => f.Id == id) is not { } flow) return UnknownFlow();
            var versions = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == id).OrderByDescending(v => v.Number).ToListAsync(token);
            var slots = await SlotsAsync(db, current!.Account!.Id, token);
            return Results.Ok(new BotFlowDetailView(flow.Id, flow.Key, flow.ModeId, flow.Name,
                versions.Select(v => new BotFlowVersionSummaryView(v.Id, v.Number, Status(v.Status), v.CreatedAt, v.CreatedBy, v.PublishedAt, v.PublishedBy, v.Revision, v.SeedHash is not null)).ToList(),
                UsedBy(flow, flows, slots)));
        });

        admin.MapGet("/bot-flows/{id:guid}/versions/{versionId:guid}", async (Guid id, Guid versionId, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var version = await accounts.Db!.BotFlowVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == versionId && v.FlowId == id, token);
            return version is null ? Problem(StatusCodes.Status404NotFound, BotFlowCodes.UnknownVersion, "That version doesn't exist.") : Results.Ok(View(version));
        });

        // Create a flow for a mode: the smallest valid flow, or a copy of another flow's published graph, as draft version 1.
        admin.MapPost("/bot-flows", async (BotFlowCreateRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await ChangeAsync(user, accounts, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (request.ModeId is not { } mode || !ConnectionModeIds.All.Contains(mode))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Choose one of the four connection modes.");
            if (BotFlowEditing.CleanName(request.Name) is not { } name)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest, $"Give the flow a name of up to {BotFlowEditing.NameMax} characters.");
            var graph = BotFlowEditing.Starter();
            if (request.CopyFrom is { } source)
            {
                var copied = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == source && v.Status == BotFlowStatus.Published).Select(v => v.Graph).SingleOrDefaultAsync(token);
                if (copied is null || BotFlowGraph.Parse(copied) is not { } parsed) return Problem(StatusCodes.Status404NotFound, BotFlowCodes.UnknownFlow, "Copy a flow that has a published version.");
                graph = parsed;
            }
            var now = clock.GetUtcNow();
            var actor = current!.Account!.Id;
            var flow = new BotFlow { Id = Guid.NewGuid(), ModeId = mode, Name = name, CreatedAt = now };
            flow.Key = BotFlowEditing.NewKey(mode, flow.Id);
            var draft = new BotFlowVersion { Id = Guid.NewGuid(), FlowId = flow.Id, Number = 1, Status = BotFlowStatus.Draft, Graph = graph.Write(), CreatedAt = now, CreatedBy = actor };
            db.BotFlows.Add(flow);
            db.BotFlowVersions.Add(draft);
            Audit.Record(db, now, actor, "account", "bot.flow-created", "bot-flow", flow.Id.ToString(), request.CopyFrom is { } from ? $"{mode}:copy:{from}" : mode);
            await db.SaveChangesAsync(token);
            return Results.Created($"/api/admin/bot-flows/{flow.Id}", View(draft));
        });

        // Start the flow's one draft: a copy of the published version, or of a chosen older version (rollback).
        admin.MapPost("/bot-flows/{id:guid}/draft", async (Guid id, BotFlowDraftRequest? request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await ChangeAsync(user, accounts, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (!await db.BotFlows.AnyAsync(f => f.Id == id, token)) return UnknownFlow();
            var source = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == id && v.Status != BotFlowStatus.Draft
                && (request == null || request.FromVersionId == null ? v.Status == BotFlowStatus.Published : v.Id == request.FromVersionId)).SingleOrDefaultAsync(token);
            if (source is null) return Problem(StatusCodes.Status404NotFound, BotFlowCodes.UnknownVersion, "Start a draft from a published or retired version of this flow.");
            var now = clock.GetUtcNow();
            var actor = current!.Account!.Id;
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                await LockAsync(db, id, token);
                if (await db.BotFlowVersions.AnyAsync(v => v.FlowId == id && v.Status == BotFlowStatus.Draft, token)) return DraftExists();
                var number = await db.BotFlowVersions.Where(v => v.FlowId == id).MaxAsync(v => v.Number, token) + 1;
                var draft = new BotFlowVersion { Id = Guid.NewGuid(), FlowId = id, Number = number, Status = BotFlowStatus.Draft, Graph = source.Graph, CreatedAt = now, CreatedBy = actor };
                db.BotFlowVersions.Add(draft);
                Audit.Record(db, now, actor, "account", "bot.flow-draft-started", "bot-flow", id.ToString(), $"v{number}:from:v{source.Number}");
                await db.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
                return Results.Created($"/api/admin/bot-flows/{id}/versions/{draft.Id}", View(draft));
            }
            catch (DbUpdateException error) when (error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }) { return DraftExists(); }
        });

        // Save the draft. It may be invalid; only JSON that is too large or isn't a flow is refused.
        admin.MapPut("/bot-flows/{id:guid}/draft", async (Guid id, BotFlowSaveRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await ChangeAsync(user, accounts, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var (graph, error) = BotFlowEditing.Read(request.Graph);
            if (graph is null) return InvalidJson(error);
            var draft = await db.BotFlowVersions.AsNoTracking().SingleOrDefaultAsync(v => v.FlowId == id && v.Status == BotFlowStatus.Draft, token);
            if (draft is null) return NoDraft();
            // A page drawn from a draft that was discarded and replaced must not write over the new one.
            if (draft.Id != request.DraftId) return RevisionConflict();
            var json = graph.Write();
            // Under the flow lock publishing takes, so a save can never slip in between publish's check and its commit; and
            // conditional on the revision the editor read, so two Admins can't overwrite each other unseen.
            await using (var transaction = await db.Database.BeginTransactionAsync(token))
            {
                await LockAsync(db, id, token);
                var changed = await db.BotFlowVersions.Where(v => v.Id == draft.Id && v.Status == BotFlowStatus.Draft && v.Revision == request.ExpectedRevision)
                    .ExecuteUpdateAsync(set => set.SetProperty(v => v.Graph, json).SetProperty(v => v.Revision, v => v.Revision + 1), token);
                if (changed != 1) return RevisionConflict();
                Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", "bot.flow-draft-saved", "bot-flow", id.ToString(), $"v{draft.Number}:r{request.ExpectedRevision + 1}");
                await db.SaveChangesAsync(token);
                await transaction.CommitAsync(token);
            }
            return Results.Ok(View(await db.BotFlowVersions.AsNoTracking().SingleAsync(v => v.Id == draft.Id, token)));
        });

        admin.MapPost("/bot-flows/{id:guid}/draft/validate", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken token) =>
        {
            var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
            if (denied is not null) return denied;
            var draft = await accounts.Db!.BotFlowVersions.AsNoTracking().SingleOrDefaultAsync(v => v.FlowId == id && v.Status == BotFlowStatus.Draft, token);
            return draft is null ? NoDraft() : Results.Ok(new BotFlowErrorsView(Errors(draft.Graph)));
        });

        // Preview: the engine on the draft (or a published or retired version) in memory. It writes nothing at all.
        admin.MapPost("/bot-flows/{id:guid}/draft/preview", (Guid id, BotFlowPreviewRequest request, ClaimsPrincipal user, AccountResolver accounts, IConfiguration configuration,
            CancellationToken token) => PreviewAsync(id, null, request, user, accounts, configuration, token));
        admin.MapPost("/bot-flows/{id:guid}/versions/{versionId:guid}/preview", (Guid id, Guid versionId, BotFlowPreviewRequest request, ClaimsPrincipal user, AccountResolver accounts,
            IConfiguration configuration, CancellationToken token) => PreviewAsync(id, versionId, request, user, accounts, configuration, token));

        // Publish the draft: valid, and still at the revision the Admin saw. Retires the current published version.
        admin.MapPost("/bot-flows/{id:guid}/draft/publish", async (Guid id, BotFlowPublishRequest request, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock,
            CancellationToken token) =>
        {
            var (current, denied) = await ChangeAsync(user, accounts, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var now = clock.GetUtcNow();
            var actor = current!.Account!.Id;
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            if (!await db.BotFlows.AnyAsync(f => f.Id == id, token)) return UnknownFlow();
            await LockAsync(db, id, token);
            var draft = await db.BotFlowVersions.SingleOrDefaultAsync(v => v.FlowId == id && v.Status == BotFlowStatus.Draft, token);
            if (draft is null) return NoDraft();
            if (draft.Id != request.DraftId || draft.Revision != request.ExpectedRevision) return RevisionConflict();
            if (Errors(draft.Graph) is { Count: > 0 } errors)
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Fix the problems listed before publishing.",
                    extensions: new Dictionary<string, object?> { ["code"] = BotFlowCodes.InvalidFlow, ["errors"] = errors });
            var published = await db.BotFlowVersions.SingleOrDefaultAsync(v => v.FlowId == id && v.Status == BotFlowStatus.Published, token);
            if (published is not null)
            {
                published.Status = BotFlowStatus.Retired;
                // The one-published index is checked per statement, so the old version is retired before the draft publishes.
                await db.SaveChangesAsync(token);
            }
            // Saves take the same lock, so the draft validated above is the draft published.
            (draft.Status, draft.PublishedAt, draft.PublishedBy, draft.Revision) = (BotFlowStatus.Published, now, actor, draft.Revision + 1);
            Audit.Record(db, now, actor, "account", "bot.flow-published", "bot-flow", id.ToString(), published is null ? $"v{draft.Number}" : $"v{draft.Number}:retired:v{published.Number}");
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return Results.Ok(View(draft));
        });

        // draftId and expectedRevision (optional) name the draft and the revision the Admin saw, so a stale page can't discard a newer
        // draft or another Admin's unseen changes (PR 786 review).
        admin.MapDelete("/bot-flows/{id:guid}/draft", async (Guid id, Guid? draftId, long? expectedRevision, ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await ChangeAsync(user, accounts, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var draft = await db.BotFlowVersions.AsNoTracking().Where(v => v.FlowId == id && v.Status == BotFlowStatus.Draft).Select(v => new { v.Id, v.Number }).SingleOrDefaultAsync(token);
            if (draft is not null && draftId is { } expected && draft.Id != expected) return RevisionConflict();
            if (draft is null) return NoDraft();
            if (await db.BotFlowVersions.Where(v => v.Id == draft.Id && v.Status == BotFlowStatus.Draft && (expectedRevision == null || v.Revision == expectedRevision))
                    .ExecuteDeleteAsync(token) != 1)
                return await db.BotFlowVersions.AnyAsync(v => v.Id == draft.Id && v.Status == BotFlowStatus.Draft, token) ? RevisionConflict() : NoDraft();
            // A flow that never published anything is removed with its only draft.
            var empty = !await db.BotFlowVersions.AnyAsync(v => v.FlowId == id, token);
            if (empty) await db.BotFlows.Where(f => f.Id == id && !db.BotFlowAssignments.Any(a => a.FlowId == id)).ExecuteDeleteAsync(token);
            Audit.Record(db, clock.GetUtcNow(), current!.Account!.Id, "account", "bot.flow-draft-discarded", "bot-flow", id.ToString(), empty ? $"v{draft.Number}:flow-removed" : $"v{draft.Number}");
            await db.SaveChangesAsync(token);
            return Results.NoContent();
        });

        // The flow a bot answers with in one mode; null goes back to the mode's starter.
        admin.MapPut("/accounts/{id:guid}/bot-flow-assignments", async (Guid id, BotFlowAssignmentRequest request, ClaimsPrincipal user, AccountResolver accounts,
            TimeProvider clock, CancellationToken token) =>
        {
            var (current, denied) = await BotEndpoints.GateAsync(user, accounts, id, true, clock, token);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            if (await db.MemberProfiles.FindAsync([id], token) is not { Bot: true }) return Problem(StatusCodes.Status404NotFound, ProblemCodes.NotABot, "That account isn't an official bot.");
            if (request.ModeId is not { } mode || !ConnectionModeIds.All.Contains(mode))
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Choose one of the four connection modes.");
            if (!await db.BotModeAuthorisations.AnyAsync(b => b.AccountId == id && b.ModeId == mode, token))
                return Problem(StatusCodes.Status409Conflict, ProblemCodes.BotModeNotAuthorised, "Authorise the bot in this mode first.");
            var now = clock.GetUtcNow();
            var existing = await db.BotFlowAssignments.SingleOrDefaultAsync(a => a.BotAccountId == id && a.ModeId == mode, token);
            if (request.FlowId is { } flowId)
            {
                if (await db.BotFlows.AsNoTracking().SingleOrDefaultAsync(f => f.Id == flowId, token) is not { } flow) return UnknownFlow();
                if (flow.ModeId != mode) return Problem(StatusCodes.Status400BadRequest, BotFlowCodes.FlowModeMismatch, "Choose a flow written for this mode.");
                if (!await db.BotFlowVersions.AnyAsync(v => v.FlowId == flowId && v.Status == BotFlowStatus.Published, token))
                    return Problem(StatusCodes.Status409Conflict, BotFlowCodes.FlowNotPublished, "Publish the flow before a bot uses it.");
                // The starter is what the bot uses anyway, so choosing it clears the assignment.
                if (BotFlowStore.StarterKey(mode) == flow.Key) request = request with { FlowId = null };
            }
            if (existing?.FlowId == request.FlowId) return Results.Ok(new BotFlowSlotView(id, null, mode, request.FlowId));
            if (existing is not null) db.BotFlowAssignments.Remove(existing);
            if (request.FlowId is { } assigned) db.BotFlowAssignments.Add(new BotFlowAssignment { BotAccountId = id, ModeId = mode, FlowId = assigned, AssignedAt = now, AssignedBy = current!.Account!.Id });
            Audit.Record(db, now, current!.Account!.Id, "account", request.FlowId is null ? "bot.flow-unassigned" : "bot.flow-assigned", "account", id.ToString(),
                request.FlowId is { } f ? $"{mode}:{f}" : mode);
            await db.SaveChangesAsync(token);
            return Results.Ok(new BotFlowSlotView(id, null, mode, request.FlowId));
        });
    }

    private static async Task<IResult> PreviewAsync(Guid id, Guid? versionId, BotFlowPreviewRequest request, ClaimsPrincipal user, AccountResolver accounts,
        IConfiguration configuration, CancellationToken token)
    {
        var (_, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
        if (denied is not null) return denied;
        var db = accounts.Db!;
        var flow = await db.BotFlows.AsNoTracking().SingleOrDefaultAsync(f => f.Id == id, token);
        if (flow is null) return UnknownFlow();
        var version = await db.BotFlowVersions.AsNoTracking()
            .SingleOrDefaultAsync(v => v.FlowId == id && (versionId == null ? v.Status == BotFlowStatus.Draft : v.Id == versionId), token);
        if (version is null) return versionId is null ? NoDraft() : Problem(StatusCodes.Status404NotFound, BotFlowCodes.UnknownVersion, "That version doesn't exist.");
        // The engine only runs graphs that validate, as live chats do.
        if (BotFlowGraph.Parse(version.Graph) is not { } graph || graph.Validate() is { Count: > 0 })
            return Problem(StatusCodes.Status400BadRequest, BotFlowCodes.InvalidFlow, "Fix the problems Validate lists before previewing.");
        var mode = string.IsNullOrEmpty(request.Mode) ? flow.ModeId : request.Mode;
        if (!ConnectionModeIds.All.Contains(mode)) return Problem(StatusCodes.Status400BadRequest, ProblemCodes.UnknownMode, "Preview as one of the four connection modes.");
        if (request.NodeId is { } node && graph.Node(node) is null) return Problem(StatusCodes.Status400BadRequest, BotFlowCodes.InvalidPreview, "That step isn't in the flow.");
        var step = BotFlowEditing.Preview(graph, mode, request.Kind ?? "", request.NodeId, request.Text, request.OptionId, StructuredFlowProvider.HandoffEnabled(configuration) && StructuredFlowProvider.HandoffConnected);
        if (step is null) return Problem(StatusCodes.Status400BadRequest, BotFlowCodes.InvalidPreview, "Type a message or choose an option.");
        return Results.Ok(new BotFlowPreviewView(step.Outputs.Select(o => o switch
        {
            BotCardOutput card => new BotFlowPreviewOutputView("card", card.Prompt, card.Options.Select(x => new BotFlowPreviewOptionView(x.Id, x.Label, BotCardPolicy.ActionWire(x.Action), x.Target)).ToList()),
            BotTextOutput text => new BotFlowPreviewOutputView("text", text.Text, []),
            _ => new BotFlowPreviewOutputView("text", "", []),
        }).ToList(), step.NodeId, step.Outcome, step.Topic, step.HandoffRequested));
    }

    /// <summary>Admin, and a recent sign-in (the same check as <see cref="BotEndpoints.GateAsync"/>; D481 sets the window).</summary>
    private static async Task<(CurrentAccount? Current, IResult? Denied)> ChangeAsync(ClaimsPrincipal user, AccountResolver accounts, TimeProvider clock, CancellationToken token)
    {
        var (current, denied) = await StaffAsync(user, accounts, AccountRole.Admin, token);
        if (denied is not null) return (null, denied);
        return current!.RecentlyAuthenticated(clock.GetUtcNow()) ? (current, null)
            : (null, Problem(StatusCodes.Status403Forbidden, ProblemCodes.StaleSession, "Sign in again to do this."));
    }

    /// <summary>Every bot's authorised modes and the flow assigned there (null: the starter), without bots the Admin is excluded from.</summary>
    private static async Task<List<BotFlowSlotView>> SlotsAsync(SwoovrDbContext db, Guid staff, CancellationToken token)
    {
        var excluded = StaffAccessEndpoints.ExcludedSubjects(db, staff);
        var rows = await (from m in db.BotModeAuthorisations
                          join p in db.MemberProfiles on m.AccountId equals p.AccountId
                          join a in db.Accounts on m.AccountId equals a.Id
                          where p.Bot && a.Status != AccountStatus.Deleted && !excluded.Contains(a.Id)
                          orderby p.DisplayName, m.AccountId, m.ModeId
                          select new { m.AccountId, p.DisplayName, m.ModeId }).Take(BotEndpoints.ListLimit * 4).ToListAsync(token);
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var assigned = await db.BotFlowAssignments.Where(x => ids.Contains(x.BotAccountId)).ToListAsync(token);
        return rows.Select(r => new BotFlowSlotView(r.AccountId, r.DisplayName, r.ModeId,
            assigned.FirstOrDefault(x => x.BotAccountId == r.AccountId && x.ModeId == r.ModeId)?.FlowId)).ToList();
    }

    /// <summary>Who answers with a flow: bots assigned it, and (for a mode's starter) every bot in that mode with nothing assigned.</summary>
    private static List<BotFlowUseView> UsedBy(BotFlow flow, IReadOnlyList<BotFlow> flows, IReadOnlyList<BotFlowSlotView> slots) =>
        slots.Where(s => s.FlowId == flow.Id || s.FlowId is null && s.ModeId == flow.ModeId && flow.Key == BotFlowStore.StarterKey(flow.ModeId))
            .Select(s => new BotFlowUseView(s.BotId, s.DisplayName, s.ModeId, s.FlowId is null)).ToList();

    private static IReadOnlyList<string> Errors(string json) => BotFlowEditing.Read(json).Graph?.Validate() ?? ["graph: not a flow"];

    /// <summary>A version for the editor: the graph written out readably (the database keeps jsonb's own key order).</summary>
    private static BotFlowVersionView View(BotFlowVersion v) => new(v.Id, v.FlowId, v.Number, Status(v.Status), v.Revision, BotFlowEditing.Read(v.Graph).Graph?.Write() ?? v.Graph, Errors(v.Graph));

    private static string Status(BotFlowStatus status) => status.ToString().ToLowerInvariant();

    private static Task LockAsync(SwoovrDbContext db, Guid id, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_flows WHERE id = {id} FOR UPDATE", token);

    private static IResult UnknownFlow() => Problem(StatusCodes.Status404NotFound, BotFlowCodes.UnknownFlow, "That conversation flow doesn't exist.");
    private static IResult NoDraft() => Problem(StatusCodes.Status404NotFound, BotFlowCodes.NoDraft, "This flow has no draft. Start one first.");
    private static IResult DraftExists() => Problem(StatusCodes.Status409Conflict, BotFlowCodes.DraftExists, "This flow already has a draft. Edit or discard it first.");
    private static IResult RevisionConflict() => Problem(StatusCodes.Status409Conflict, BotFlowCodes.RevisionConflict, "Someone changed this draft since you opened it. Reload and try again.");

    private static IResult InvalidJson(BotFlowShapeError error) => Problem(StatusCodes.Status400BadRequest, BotFlowCodes.InvalidFlowJson, error == BotFlowShapeError.TooLarge
        ? $"The flow is larger than {BotFlowEditing.JsonMax / 1024} KB."
        : "That isn't a conversation flow's JSON (an object with schema, entry, fallback and a list of nodes, each with an id).");
}
