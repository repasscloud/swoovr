using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Bots;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D509 (#767) on real PostgreSQL, with the flow routes in an in-process host (only token validation is replaced; the MFA
/// middleware runs as in the API).
///
/// Access: members and Support are refused; an Admin whose sign-in isn't recent (D481) can read but not change anything.
/// Drafts: one per flow; saved with the revision read (409 revision-conflict otherwise); an invalid draft saves but can't publish
/// (400 with the errors); JSON that isn't a flow is refused.
/// Publishing retires the previous version; a chat pinned to it keeps it until the main menu. Rollback is a draft copied from an
/// older version, then published. Discard removes the draft (and a flow that never published).
/// Preview writes nothing: no message, notification, turn, chat state, audit or version change.
/// Assignments: the flow's mode must match, the bot must be authorised there and the flow published.
/// The audit holds ids and machine values only, never the flow's copy.
/// </summary>
static class BotFlowEditorPersistenceChecks
{
    const string Scheme = "bot-flow-editor-checks";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_flow_editor_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var keycloak = new KeycloakOptions { BaseUrl = "https://bot-flow-editor.example.test" };
        Account A(AccountRealm realm, bool bot = false) => new()
        {
            Id = Guid.NewGuid(), Realm = realm, Issuer = bot ? BotProfiles.Issuer : keycloak.Issuer(realm == AccountRealm.Staff ? keycloak.StaffRealm : keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now,
            Email = bot ? null : "fictional.flow.editor." + Guid.NewGuid().ToString("N")[..8] + "@example.test", EmailAcceptedAt = bot ? null : now.AddDays(-3),
        };
        Account adminA = A(AccountRealm.Staff), support = A(AccountRealm.Staff), ana = A(AccountRealm.Members), guide = A(AccountRealm.Members, bot: true);
        guide.Subject = BotProfiles.Subject(guide.Id);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D509 the starter flows are seeded", await BotFlowSeeder.SeedAsync(db, now, default) == 4);
            db.Accounts.AddRange(adminA, support, ana, guide);
            db.RoleGrants.AddRange(new RoleGrant { Id = Guid.NewGuid(), AccountId = adminA.Id, Role = AccountRole.Admin, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = support.Id, Role = AccountRole.Support, GrantedAt = now });
            foreach (var m in new[] { ana, guide })
                db.MemberProfiles.Add(new MemberProfile { AccountId = m.Id, PublicId = Guid.NewGuid(), Bot = m == guide, DisplayName = m == guide ? "Fictional Flow Guide" : "Fictional Flow Member",
                    AgeStatus = m == guide ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = m == guide ? null : new DateOnly(1990, 1, 1), OnboardingCompletedAt = now });
            db.BotModeAuthorisations.AddRange(new BotModeAuthorisation { AccountId = guide.Id, ModeId = ConnectionModeIds.Dating, AuthorisedAt = now },
                new BotModeAuthorisation { AccountId = guide.Id, ModeId = ConnectionModeIds.Friends, AuthorisedAt = now });
            await db.SaveChangesAsync();
        }
        ClaimsPrincipal User(Account a, DateTimeOffset signedIn, bool otp) => new(new ClaimsIdentity(
            new[] { new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email", a.Email!), new Claim("email_verified", "true"),
                new Claim("auth_time", signedIn.ToUnixTimeSeconds().ToString()), new Claim("iat", now.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"),
                new Claim("azp", a.Realm == AccountRealm.Staff ? "swoovr-admin-web" : "swoovr-web"), new Claim("sid", "flow-editor-" + a.Id) }
            .Concat(otp ? [new Claim("amr", "otp")] : []), Scheme));
        var principals = new Dictionary<string, ClaimsPrincipal>
        {
            ["admin"] = User(adminA, now.AddMinutes(-5), true),
            // Signed in three hours ago: past an Admin's recent sign-in window (D481, 2 hours), and so past MFA elevation too.
            ["admin-stale"] = User(adminA, now.AddHours(-3), true),
            ["support"] = User(support, now.AddMinutes(-5), true),
            ["ana"] = User(ana, now.AddMinutes(-5), false),
        };
        await using var host = await Host.StartAsync(options, keycloak, principals);
        async Task<(HttpStatusCode Status, JsonElement Body)> Send(HttpMethod method, string path, string? who, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (who is not null) request.Headers.Add("X-Flow-Editor-User", who);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await host.Http.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, raw.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(raw).RootElement.Clone() : default);
        }
        static string? Code(JsonElement body) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out var c) ? c.GetString() : null;
        static long Revision(JsonElement body) => body.GetProperty("revision").GetInt64();
        static Guid Id(JsonElement body) => body.GetProperty("id").GetGuid();

        Guid dating;
        BotFlowVersion v1;
        await using (var db = new SwoovrDbContext(options))
        {
            dating = (await db.BotFlows.SingleAsync(f => f.Key == "starter-dating")).Id;
            v1 = await db.BotFlowVersions.AsNoTracking().SingleAsync(v => v.FlowId == dating);
        }
        var graphV1 = BotFlowGraph.Parse(v1.Graph)!;

        // Access.
        check("D509 a member can't list flows", (await Send(HttpMethod.Get, "/api/admin/bot-flows", "ana")).Status == HttpStatusCode.Forbidden);
        check("D509 Support can't list flows", (await Send(HttpMethod.Get, "/api/admin/bot-flows", "support")).Status == HttpStatusCode.Forbidden);
        check("D509 Support can't start a draft", (await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "support", new BotFlowDraftRequest())).Status == HttpStatusCode.Forbidden);
        check("D509 a signed-out caller is refused", (await Send(HttpMethod.Get, "/api/admin/bot-flows", null)).Status == HttpStatusCode.Unauthorized);
        var list = await Send(HttpMethod.Get, "/api/admin/bot-flows", "admin-stale");
        check("D509 an Admin with an older sign-in can still read", list.Status == HttpStatusCode.OK && list.Body.GetProperty("flows").GetArrayLength() == 4);
        var datingRow = list.Body.GetProperty("flows").EnumerateArray().Single(f => f.GetProperty("key").GetString() == "starter-dating");
        check("D509 the dependency view lists the bot using the starter", datingRow.GetProperty("usedBy") is { } used && used.GetArrayLength() == 1
            && used[0].GetProperty("botId").GetGuid() == guide.Id && used[0].GetProperty("starter").GetBoolean() && datingRow.GetProperty("publishedNumber").GetInt32() == 1);
        check("D509 the bot's two authorised modes are listed as slots", list.Body.GetProperty("slots").GetArrayLength() == 2);
        var stale = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin-stale", new BotFlowDraftRequest());
        check("D509 a stale sign-in can't start a draft", stale.Status == HttpStatusCode.Forbidden && Code(stale.Body) is ProblemCodes.StaleSession or "mfa-elevation-required");
        check("D509 a stale sign-in can't create a flow", (await Send(HttpMethod.Post, "/api/admin/bot-flows", "admin-stale", new BotFlowCreateRequest("friends", "Stale"))).Status == HttpStatusCode.Forbidden);

        // A draft, with optimistic concurrency.
        var started = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest());
        check("D509 a draft starts as a copy of the published version", started.Status == HttpStatusCode.Created && started.Body.GetProperty("number").GetInt32() == 2
            && started.Body.GetProperty("status").GetString() == "draft" && BotFlowGraph.Parse(started.Body.GetProperty("graph").GetString()!)!.Write() == graphV1.Write());
        var again = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest());
        check("D509 a flow has one draft at a time", again.Status == HttpStatusCode.Conflict && Code(again.Body) == BotFlowCodes.DraftExists);
        check("D509 a stale sign-in can't save", (await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin-stale", new BotFlowSaveRequest(graphV1.Write(), Guid.Empty, 0))).Status == HttpStatusCode.Forbidden);
        const string edited = "Fictional edited icebreakers prompt from the flow editor.";
        var target = graphV1.Node("menu")!.Options![0].Target!;
        var editedGraph = graphV1 with { Nodes = [.. graphV1.Nodes.Select(n => n.Id == target ? n with { Text = edited } : n)] };
        var invalidGraph = editedGraph with { Entry = "nowhere" };
        var saved = await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(invalidGraph.Write(), Id(started.Body), Revision(started.Body)));
        check("D509 an invalid draft saves, with its errors", saved.Status == HttpStatusCode.OK && Revision(saved.Body) == Revision(started.Body) + 1
            && saved.Body.GetProperty("errors").EnumerateArray().Any(e => e.GetString() == "entry: missing"));
        var conflict = await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(editedGraph.Write(), Id(started.Body), Revision(started.Body)));
        check("D509 saving over someone else's save is a revision conflict", conflict.Status == HttpStatusCode.Conflict && Code(conflict.Body) == BotFlowCodes.RevisionConflict);
        var notJson = await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest("{\"nodes\": \"menu\"}", Id(saved.Body), Revision(saved.Body)));
        check("D509 JSON that isn't a flow is refused", notJson.Status == HttpStatusCode.BadRequest && Code(notJson.Body) == BotFlowCodes.InvalidFlowJson);
        var validate = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/validate", "admin");
        check("D509 validate lists the problems", validate.Status == HttpStatusCode.OK && validate.Body.GetProperty("errors").GetArrayLength() > 0);
        var refused = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/publish", "admin", new BotFlowPublishRequest(Id(saved.Body), Revision(saved.Body)));
        check("D509 an invalid draft can't publish (400 with the errors)", refused.Status == HttpStatusCode.BadRequest && Code(refused.Body) == BotFlowCodes.InvalidFlow
            && refused.Body.GetProperty("errors").GetArrayLength() > 0);
        check("D509 preview refuses an invalid draft", (await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/preview", "admin",
            new BotFlowPreviewRequest("start", null, null, null, null))).Status == HttpStatusCode.BadRequest);
        var fixedDraft = await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(editedGraph.Write(), Id(saved.Body), Revision(saved.Body)));
        check("D509 the fixed draft is valid", fixedDraft.Status == HttpStatusCode.OK && fixedDraft.Body.GetProperty("errors").GetArrayLength() == 0);

        // Preview writes nothing.
        async Task<long[]> Counts()
        {
            await using var db = new SwoovrDbContext(options);
            return [await db.Messages.LongCountAsync(), await db.Notifications.LongCountAsync(), await db.BotTurns.LongCountAsync(), await db.BotConversationStates.LongCountAsync(),
                await db.AuditEntries.LongCountAsync(), await db.BotFlowVersions.SumAsync(v => v.Revision), await db.BotCards.LongCountAsync()];
        }
        var before = await Counts();
        var preview = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/preview", "admin", new BotFlowPreviewRequest("choice", "menu", null, graphV1.Node("menu")!.Options![0].Id, null));
        check("D509 preview runs the draft", preview.Status == HttpStatusCode.OK && preview.Body.GetProperty("outputs")[0].GetProperty("text").GetString() == edited
            && preview.Body.GetProperty("outputs")[0].GetProperty("kind").GetString() == "card" && preview.Body.GetProperty("nodeId").GetString() == target);
        var typed = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/preview", "admin", new BotFlowPreviewRequest("text", "menu", "What's the capital of Peru?", null, "friends"));
        check("D509 preview answers typed text as the chosen mode", typed.Status == HttpStatusCode.OK && typed.Body.GetProperty("outcome").GetString() == BotOutcomes.Fallback);
        var published1 = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/versions/{v1.Id}/preview", "admin", new BotFlowPreviewRequest("start", target, null, null, null));
        check("D509 the published version can be previewed too", published1.Status == HttpStatusCode.OK && published1.Body.GetProperty("outputs")[0].GetProperty("text").GetString() != edited);
        check("D509 a forged preview option is refused", (await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/preview", "admin",
            new BotFlowPreviewRequest("choice", "menu", null, "../x", null))).Status == HttpStatusCode.BadRequest);
        check("D509 preview is Admin only", (await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/preview", "support",
            new BotFlowPreviewRequest("start", null, null, null, null))).Status == HttpStatusCode.Forbidden);
        check("D509 preview writes no message, notification, turn, state, audit, card or version change", (await Counts()).SequenceEqual(before));

        // Publish: stale revision refused; then the draft publishes and v1 retires.
        var stalePublish = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/publish", "admin", new BotFlowPublishRequest(Id(saved.Body), Revision(saved.Body)));
        check("D509 publishing a stale draft is a revision conflict", stalePublish.Status == HttpStatusCode.Conflict && Code(stalePublish.Body) == BotFlowCodes.RevisionConflict);
        var publish = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/publish", "admin", new BotFlowPublishRequest(Id(fixedDraft.Body), Revision(fixedDraft.Body)));
        check("D509 a valid draft publishes", publish.Status == HttpStatusCode.OK && publish.Body.GetProperty("status").GetString() == "published");
        Guid v2;
        await using (var db = new SwoovrDbContext(options))
        {
            var versions = await db.BotFlowVersions.Where(v => v.FlowId == dating).OrderBy(v => v.Number).ToListAsync();
            check("D509 publishing retires the previous version", versions is [{ Status: BotFlowStatus.Retired }, { Status: BotFlowStatus.Published } p] && p.PublishedBy == adminA.Id && p.PublishedAt is not null);
            v2 = versions[1].Id;
            var refusedSql = false;
            try { await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE bot_flow_versions SET graph = '{{}}'::jsonb WHERE id = {v2}"); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation) { refusedSql = true; }
            check("D509 the published version can't be edited", refusedSql);
        }
        check("D509 there is no draft to save after publishing", Code((await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(editedGraph.Write(), Guid.Empty, 0))).Body) == BotFlowCodes.NoDraft);

        // A live chat pinned to version 1 keeps it until the main menu.
        var config = new ConfigurationBuilder().AddInMemoryCollection([new("Bots:Handoff:Enabled", "true")]).Build();
        async Task<BotTurnResult> Turn(Guid? version, string? node, BotTurnInput input)
        {
            await using var db = new SwoovrDbContext(options);
            return await new StructuredFlowProvider(db, config).RespondAsync(new BotTurnContext(Guid.NewGuid(), guide.Id, Guid.NewGuid(), ConnectionModeIds.Dating, version, node, input), default);
        }
        var optionId = graphV1.Node("menu")!.Options![0].Id;
        var pinned = await Turn(v1.Id, "menu", new BotTurnInput(BotInputKind.Choice, null, optionId));
        check("D509 a chat pinned to the old version keeps its copy", pinned.FlowVersionId == v1.Id && pinned.Outputs[0] is BotCardOutput { Prompt: var old } && old != edited);
        var menu = await Turn(v1.Id, target, new BotTurnInput(BotInputKind.Text, "menu"));
        check("D509 at the main menu the chat moves to the new version", menu.FlowVersionId == v2 && menu.NodeId == "menu");
        var moved = await Turn(v2, "menu", new BotTurnInput(BotInputKind.Choice, null, optionId));
        check("D509 and then gets the new copy", moved.Outputs[0] is BotCardOutput { Prompt: edited });

        // Rollback: a draft from version 1, published.
        var rollback = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest(v1.Id));
        check("D509 a draft can start from an older version", rollback.Status == HttpStatusCode.Created && rollback.Body.GetProperty("number").GetInt32() == 3);
        var rolledBack = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/publish", "admin", new BotFlowPublishRequest(Id(rollback.Body), Revision(rollback.Body)));
        await using (var db = new SwoovrDbContext(options))
        {
            var versions = await db.BotFlowVersions.Where(v => v.FlowId == dating).OrderBy(v => v.Number).ToListAsync();
            check("D509 rollback publishes version 1's content as version 3", rolledBack.Status == HttpStatusCode.OK
                && versions is [{ Status: BotFlowStatus.Retired }, { Status: BotFlowStatus.Retired }, { Status: BotFlowStatus.Published } v3] && BotFlowGraph.Parse(v3.Graph)!.Write() == graphV1.Write());
            check("D509 the bots answer with the rolled-back version", (await BotFlowStore.CurrentAsync(db, guide.Id, ConnectionModeIds.Dating, default))?.VersionId == versions[2].Id);
        }
        var detail = await Send(HttpMethod.Get, $"/api/admin/bot-flows/{dating}", "admin");
        check("D509 the flow lists its versions, newest first", detail.Body.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("status").GetString())
            .SequenceEqual(["published", "retired", "retired"]));

        // A page drawn from a draft that was discarded and replaced (both at revision 0) can't save, publish or discard the new one.
        var replaced = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest());
        await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft?draftId={Id(replaced.Body)}", "admin");
        var replacement = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest(v1.Id));
        check("D509 the replacement draft has the same revision as the discarded one", Revision(replacement.Body) == Revision(replaced.Body) && Id(replacement.Body) != Id(replaced.Body));
        var oldSave = await Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(editedGraph.Write(), Id(replaced.Body), Revision(replaced.Body)));
        var oldPublish = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft/publish", "admin", new BotFlowPublishRequest(Id(replaced.Body), Revision(replaced.Body)));
        var oldDiscard = await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft?draftId={Id(replaced.Body)}", "admin");
        check("D509 a replaced draft's save, publish and discard are revision conflicts", new[] { oldSave, oldPublish, oldDiscard }
            .All(r => r.Status == HttpStatusCode.Conflict && Code(r.Body) == BotFlowCodes.RevisionConflict));
        var replacementId = Id(replacement.Body);
        // PR 786 review: a discard from a page that saw an older revision of the same draft is a conflict, and the draft survives.
        var staleDiscard = await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft?draftId={replacementId}&expectedRevision={Revision(replacement.Body) + 7}", "admin");
        check("PR 786 a stale discard is a revision conflict and keeps the draft", staleDiscard.Status == HttpStatusCode.Conflict && Code(staleDiscard.Body) == BotFlowCodes.RevisionConflict);
        await using (var db = new SwoovrDbContext(options))
            check("D509 the replacement draft is untouched", await db.BotFlowVersions.SingleAsync(v => v.Id == replacementId) is { Status: BotFlowStatus.Draft, Revision: 0 } kept
                && kept.Graph == (await db.BotFlowVersions.SingleAsync(v => v.Id == v1.Id)).Graph);

        // Discard (the replacement draft above).
        check("D509 a stale sign-in can't discard", (await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft", "admin-stale")).Status == HttpStatusCode.Forbidden);
        check("D509 discard removes the draft", (await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft", "admin")).Status == HttpStatusCode.NoContent
            && (await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{dating}/draft", "admin")).Status == HttpStatusCode.NotFound);
        await using (var db = new SwoovrDbContext(options))
            check("D509 discarding leaves the published versions alone", await db.BotFlowVersions.CountAsync(v => v.FlowId == dating) == 3);

        // A save that arrives while a publish holds the flow lock waits, then finds the draft published (409), never changing it.
        var raceDraft = await Send(HttpMethod.Post, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowDraftRequest());
        var raceId = raceDraft.Body.GetProperty("id").GetGuid();
        Task<(HttpStatusCode Status, JsonElement Body)> racingSave;
        await using (var publisher = new SwoovrDbContext(options))
        {
            await using var transaction = await publisher.Database.BeginTransactionAsync();
            await publisher.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM bot_flows WHERE id = {dating} FOR UPDATE");
            racingSave = Send(HttpMethod.Put, $"/api/admin/bot-flows/{dating}/draft", "admin", new BotFlowSaveRequest(editedGraph.Write(), Id(raceDraft.Body), Revision(raceDraft.Body)));
            await Task.Delay(1500);
            check("D509 a save waits while a publish holds the flow", !racingSave.IsCompleted);
            await publisher.Database.ExecuteSqlInterpolatedAsync($"UPDATE bot_flow_versions SET status = 'Retired' WHERE flow_id = {dating} AND status = 'Published'");
            await publisher.Database.ExecuteSqlInterpolatedAsync($"UPDATE bot_flow_versions SET status = 'Published', published_at = now(), revision = revision + 1 WHERE id = {raceId}");
            await transaction.CommitAsync();
        }
        var raced = await racingSave;
        await using (var db = new SwoovrDbContext(options))
            check("D509 the save then conflicts and the published graph is the one validated", raced.Status == HttpStatusCode.Conflict && Code(raced.Body) == BotFlowCodes.RevisionConflict
                && BotFlowGraph.Parse((await db.BotFlowVersions.SingleAsync(v => v.Id == raceId)).Graph)!.Write() == graphV1.Write());

        // New flows and assignments.
        var badName = await Send(HttpMethod.Post, "/api/admin/bot-flows", "admin", new BotFlowCreateRequest("friends", "  "));
        check("D509 a flow needs a name and a known mode", badName.Status == HttpStatusCode.BadRequest
            && (await Send(HttpMethod.Post, "/api/admin/bot-flows", "admin", new BotFlowCreateRequest("travel", "Trips"))).Status == HttpStatusCode.BadRequest);
        var created = await Send(HttpMethod.Post, "/api/admin/bot-flows", "admin", new BotFlowCreateRequest("friends", "Fictional friends helper"));
        var friendsFlow = created.Body.GetProperty("flowId").GetGuid();
        check("D509 a new flow starts as a valid draft version 1", created.Status == HttpStatusCode.Created && created.Body.GetProperty("number").GetInt32() == 1
            && created.Body.GetProperty("errors").GetArrayLength() == 0);
        var copy = await Send(HttpMethod.Post, "/api/admin/bot-flows", "admin", new BotFlowCreateRequest("dating", "Fictional dating copy", dating));
        check("D509 a new flow can copy a published flow", copy.Status == HttpStatusCode.Created && BotFlowGraph.Parse(copy.Body.GetProperty("graph").GetString()!)!.Write() == graphV1.Write());
        var copyFlow = copy.Body.GetProperty("flowId").GetGuid();
        await using (var db = new SwoovrDbContext(options))
            check("D509 an Admin's flow never takes a starter key", !(await db.BotFlows.SingleAsync(f => f.Id == friendsFlow)).Key.StartsWith(BotFlowEditing.StarterPrefix));
        string Path(Guid bot) => $"/api/admin/accounts/{bot}/bot-flow-assignments";
        var unpublished = await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("friends", friendsFlow));
        check("D509 an unpublished flow can't be assigned", unpublished.Status == HttpStatusCode.Conflict && Code(unpublished.Body) == BotFlowCodes.FlowNotPublished);
        check("D509 publishing the new flow works", (await Send(HttpMethod.Post, $"/api/admin/bot-flows/{friendsFlow}/draft/publish", "admin",
            new BotFlowPublishRequest(Id(created.Body), Revision(created.Body)))).Status == HttpStatusCode.OK);
        var mismatch = await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("dating", friendsFlow));
        check("D509 a flow for another mode is refused", mismatch.Status == HttpStatusCode.BadRequest && Code(mismatch.Body) == BotFlowCodes.FlowModeMismatch);
        var notAuthorised = await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("business", null));
        check("D509 a mode the bot isn't authorised in is refused", notAuthorised.Status == HttpStatusCode.Conflict && Code(notAuthorised.Body) == ProblemCodes.BotModeNotAuthorised);
        check("D509 a member account isn't a bot", Code((await Send(HttpMethod.Put, Path(ana.Id), "admin", new BotFlowAssignmentRequest("friends", friendsFlow))).Body) == ProblemCodes.NotABot);
        check("D509 an unknown mode is refused", (await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("travel", null))).Status == HttpStatusCode.BadRequest);
        check("D509 a stale sign-in can't assign", (await Send(HttpMethod.Put, Path(guide.Id), "admin-stale", new BotFlowAssignmentRequest("friends", friendsFlow))).Status == HttpStatusCode.Forbidden);
        check("D509 Support can't assign", (await Send(HttpMethod.Put, Path(guide.Id), "support", new BotFlowAssignmentRequest("friends", friendsFlow))).Status == HttpStatusCode.Forbidden);
        check("D509 a published flow for the mode is assigned", (await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("friends", friendsFlow))).Status == HttpStatusCode.OK);
        await using (var db = new SwoovrDbContext(options))
            check("D509 the bot now answers Friends with the assigned flow", (await BotFlowStore.CurrentAsync(db, guide.Id, ConnectionModeIds.Friends, default))?.Graph.Write() == BotFlowEditing.Starter().Write());
        var afterAssign = (await Send(HttpMethod.Get, "/api/admin/bot-flows", "admin")).Body.GetProperty("flows").EnumerateArray().ToList();
        check("D509 the dependency view moves the bot from the starter to the assigned flow",
            afterAssign.Single(f => f.GetProperty("id").GetGuid() == friendsFlow).GetProperty("usedBy").EnumerateArray().Single().GetProperty("starter").GetBoolean() == false
            && afterAssign.Single(f => f.GetProperty("key").GetString() == "starter-friends").GetProperty("usedBy").GetArrayLength() == 0);
        check("D509 clearing goes back to the starter", (await Send(HttpMethod.Put, Path(guide.Id), "admin", new BotFlowAssignmentRequest("friends", null))).Status == HttpStatusCode.OK);
        await using (var db = new SwoovrDbContext(options)) check("D509 the assignment is gone", !await db.BotFlowAssignments.AnyAsync());
        check("D509 discarding a never-published flow removes it", (await Send(HttpMethod.Delete, $"/api/admin/bot-flows/{copyFlow}/draft", "admin")).Status == HttpStatusCode.NoContent
            && (await Send(HttpMethod.Get, $"/api/admin/bot-flows/{copyFlow}", "admin")).Status == HttpStatusCode.NotFound);

        // The audit: who and when, with ids and machine values only.
        await using (var db = new SwoovrDbContext(options))
        {
            var entries = await db.AuditEntries.Where(a => a.Action.StartsWith("bot.flow") && a.Action != "bot.flow-seeded").ToListAsync();
            var actions = entries.Select(e => e.Action).ToHashSet();
            check("D509 every kind of change is audited", new[] { "bot.flow-created", "bot.flow-draft-started", "bot.flow-draft-saved", "bot.flow-published", "bot.flow-draft-discarded",
                "bot.flow-assigned", "bot.flow-unassigned" }.All(actions.Contains));
            check("D509 the audit names the Admin", entries.All(e => e.ActorAccountId == adminA.Id));
            check("D509 the audit holds ids and machine values only", entries.All(e => e.Detail is null || Regex.IsMatch(e.Detail, "^[a-z0-9:-]+$")) && !entries.Any(e => e.Detail?.Contains("icebreakers") == true));
        }
    }

    sealed class Host : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }

        public static async Task<Host> StartAsync(DbContextOptions<SwoovrDbContext> options, KeycloakOptions keycloak, IReadOnlyDictionary<string, ClaimsPrincipal> principals)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Staff:LocalPasswords"] = "true", ["Phone:Required"] = "false", ["Media:Screening:Worker"] = "false",
                ["Bots:Handoff:Enabled"] = "true" });
            using (var probe = new SwoovrDbContext(options)) builder.Configuration["ConnectionStrings:Swoovr"] = probe.Database.GetConnectionString();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton(keycloak);
            builder.Services.AddSingleton(new SessionEvidencePolicy(new SessionEvidenceOptions(keycloak.AppleAlias, keycloak.GoogleAlias, keycloak.StaffSsoAlias)));
            builder.Services.AddSwoovrPersistence(builder.Configuration.GetConnectionString("Swoovr"));
            builder.Services.AddScoped<AccountResolver>();
            builder.Services.AddScoped<Swoovr.Api.Ticketing.TicketingActorFactory>();
            builder.Services.AddSingleton<Swoovr.Api.Ticketing.TicketingStaffSignal>();
            builder.Services.AddScoped<Swoovr.Api.Ticketing.TicketingStaffSync>();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<Founders>();
            builder.Services.AddSwoovrProviders(builder.Configuration);
            builder.Services.AddSwoovrApplicationEmail(builder.Configuration, true, builder.Environment.EnvironmentName);
            Swoovr.Api.Media.MediaSetup.AddSwoovrMedia(builder.Services, builder.Configuration, builder.Environment, true);
            Swoovr.Api.Ticketing.AttachmentScanningSetup.AddSwoovrAttachmentScanning(builder.Services, builder.Configuration, builder.Environment, true);
            builder.Services.AddSingleton(principals);
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>(Scheme, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<MemberMutationAuthority>();
            app.UseMiddleware<MfaPrivilegedMiddleware>();
            BotFlowEndpoints.Map(app);
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new Host { App = app, Http = new HttpClient { BaseAddress = new Uri(address) } };
        }

        public async ValueTask DisposeAsync() { Http.Dispose(); await App.StopAsync(); await App.DisposeAsync(); }
    }

    sealed class FixtureAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
        IReadOnlyDictionary<string, ClaimsPrincipal> principals) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers["X-Flow-Editor-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }
}
