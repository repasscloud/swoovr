using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Bots;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D508 (#766) on real PostgreSQL.
///
/// Seeding:
/// - seeds the four starter flows once and again changes nothing;
/// - an improved seed reaches untouched flows only (never one an Admin published or is drafting).
///
/// Versions:
/// - a published version can't be changed, even with plain SQL (trigger), and can only be retired, never made a draft again.
///
/// Welcome and menu:
/// - an accepted request with a welcome sends the welcome and then the menu card, once, even when two accepts race;
/// - a blank welcome sends nothing.
///
/// Answering:
/// - the responder answers from the flow, so a keyword reaches its topic and a typed number picks the open card's option;
/// - a chat from before flows existed gets the menu with no greeting replay;
/// - a chat stays on its version until it goes back to the menu.
/// </summary>
static class BotFlowPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_flows_" + Guid.NewGuid().ToString("N");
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
        // Seeding: four flows, version 1 published; a second run changes nothing.
        await using (var db = new SwoovrDbContext(options))
        {
            check("D508 the seed publishes four starter flows", await BotFlowSeeder.SeedAsync(db, now, default) == 4);
            check("D508 seeding again changes nothing", await BotFlowSeeder.SeedAsync(db, now, default) == 0);
            var versions = await db.BotFlowVersions.ToListAsync();
            check("D508 each starter is version 1, published, marked as seeded", versions.Count == 4 && versions.All(v => v is { Number: 1, Status: BotFlowStatus.Published, SeedHash.Length: 64 }));
            check("D508 the seed is audited with ids and keys only", await db.AuditEntries.CountAsync(a => a.Action == "bot.flow-seeded" && a.Detail!.EndsWith(":v1")) == 4);
        }
        // Published versions are immutable, even with SQL.
        await using (var db = new SwoovrDbContext(options))
        {
            var refused = false;
            try { await db.Database.ExecuteSqlRawAsync("UPDATE bot_flow_versions SET graph = '{{}}'::jsonb WHERE status = 'Published'"); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation) { refused = true; }
            check("D508 a published graph can't be changed, even with SQL", refused);
            refused = false;
            try { await db.Database.ExecuteSqlRawAsync("UPDATE bot_flow_versions SET status = 'Draft' WHERE status = 'Published'"); }
            catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.CheckViolation) { refused = true; }
            check("D508 a published version never becomes a draft again", refused);
        }
        // An improved seed reaches untouched flows only.
        Guid friendsFlow, activitiesFlow, datingFlow;
        await using (var db = new SwoovrDbContext(options))
        {
            var flows = await db.BotFlows.ToDictionaryAsync(f => f.ModeId, f => f.Id);
            (friendsFlow, activitiesFlow, datingFlow) = (flows[ConnectionModeIds.Friends], flows[ConnectionModeIds.Activities], flows[ConnectionModeIds.Dating]);
            // Friends: an Admin published their own version. Activities: an Admin has a draft.
            var friendsV1 = await db.BotFlowVersions.SingleAsync(v => v.FlowId == friendsFlow);
            friendsV1.Status = BotFlowStatus.Retired;
            await db.SaveChangesAsync();
            db.BotFlowVersions.Add(new BotFlowVersion { Id = Guid.NewGuid(), FlowId = friendsFlow, Number = 2, Status = BotFlowStatus.Published, Graph = friendsV1.Graph, CreatedAt = now, PublishedAt = now });
            db.BotFlowVersions.Add(new BotFlowVersion { Id = Guid.NewGuid(), FlowId = activitiesFlow, Number = 2, Status = BotFlowStatus.Draft, Graph = "{}", CreatedAt = now });
            await db.SaveChangesAsync();
        }
        var improved = BotFlowSeeder.Seeds().Select(s => (s.Mode, s.Json.Replace("Skip \\\"hey\\\".", "Skip a plain \\\"hey\\\"."))).ToList();
        check("the improved seed differs for Dating only", improved.Count(i => !BotFlowSeeder.Seeds().Contains(i)) == 1);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D508 an improved seed publishes for untouched flows only", await BotFlowSeeder.SeedAsync(db, now, default, improved) == 1);
            check("D508 Dating moves to seed version 2, retiring version 1", await db.BotFlowVersions.Where(v => v.FlowId == datingFlow).OrderBy(v => v.Number).Select(v => v.Status).ToListAsync()
                is [BotFlowStatus.Retired, BotFlowStatus.Published]);
            check("D508 an Admin's published version is never overwritten", await db.BotFlowVersions.CountAsync(v => v.FlowId == friendsFlow) == 2
                && await db.BotFlowVersions.AnyAsync(v => v.FlowId == friendsFlow && v.Status == BotFlowStatus.Published && v.SeedHash == null));
            check("D508 an Admin's draft is never overwritten", await db.BotFlowVersions.CountAsync(v => v.FlowId == activitiesFlow) == 2);
        }

        // Accounts: a bot with a welcome, a bot without, and members.
        const string welcome = "Hey! I'm Swoovr's fictional dating companion. So, what brings you to Swoovr?";
        Guid guide = Guid.NewGuid(), quiet = Guid.NewGuid(), ana = Guid.NewGuid(), ben = Guid.NewGuid(), cal = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { guide, quiet, ana, ben, cal })
            {
                var bot = id == guide || id == quiet;
                db.Accounts.Add(new Account { Id = id, Issuer = bot ? BotProfiles.Issuer : "https://issuer.example.test/realms/members", Subject = bot ? BotProfiles.Subject(id) : "bot-flows-" + id,
                    Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, Bot = bot, BotWelcome = id == guide ? welcome : null, DisplayName = "Fictional bot flows person",
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1) });
            }
            await db.SaveChangesAsync();
        }
        async Task<Guid> Request(Guid from, Guid to)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(from, to);
            var request = new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = from, ToAccountId = to, PairLow = low, PairHigh = high, ModeId = ConnectionModeIds.Dating,
                Status = ConnectionRequestStatus.Pending, CreatedAt = now };
            db.ConnectionRequests.Add(request);
            await db.SaveChangesAsync();
            return request.Id;
        }
        async Task<List<Message>> Thread(Guid member, Guid bot)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(member, bot);
            return await db.Messages.Where(m => db.Conversations.Any(c => c.Id == m.ConversationId && c.PairLow == low && c.PairHigh == high)).OrderBy(m => m.SentAt).ThenBy(m => m.Id).ToListAsync();
        }

        // Welcome, then the menu, once, even when two accepts race.
        var anaRequest = await Request(ana, guide);
        var raced = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ => { await using var db = new SwoovrDbContext(options); return await BotAnswers.AcceptAsync(db, anaRequest, now, default); }));
        var anaThread = await Thread(ana, guide);
        check("D508 the welcome, then the menu card, once", raced.Count(r => r is not null) == 1 && anaThread.Count == 2 && anaThread[0].Body == welcome
            && anaThread[1].Kind == MessageKind.BotCard && anaThread[1].SentAt > anaThread[0].SentAt && raced.Single(r => r is not null)!.Menu?.Id == anaThread[1].Id);
        await using (var db = new SwoovrDbContext(options))
        {
            var state = await db.BotConversationStates.SingleAsync(s => s.ConversationId == anaThread[0].ConversationId);
            var dating = await BotFlowStore.CurrentAsync(db, guide, ConnectionModeIds.Dating, default);
            check("D508 the chat starts at the menu of the current Dating flow", state.NodeId == "menu" && state.FlowVersionId == dating!.VersionId
                && (await db.BotCards.SingleAsync(c => c.MessageId == anaThread[1].Id)).Prompt == dating.Graph.Node("menu")!.Text);
        }
        var quietRequest = await Request(ana, quiet);
        await using (var db = new SwoovrDbContext(options)) await BotAnswers.AcceptAsync(db, quietRequest, now, default);
        check("D494 a blank welcome still sends nothing, menu included", (await Thread(ana, quiet)).Count == 0);

        // Answering from the flow.
        var config = new ConfigurationBuilder().AddInMemoryCollection([new("Bots:Handoff:Enabled", "true")]).Build();
        var services = new ServiceCollection().BuildServiceProvider();
        async Task Say(Guid conversation, Guid member, Guid bot, string text)
        {
            await using var db = new SwoovrDbContext(options);
            var latest = await db.Messages.Where(m => m.ConversationId == conversation).MaxAsync(m => m.SentAt);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = member, Kind = MessageKind.Text, Body = text, SentAt = latest.AddMilliseconds(1) };
            db.Messages.Add(message);
            await BotTurns.EnqueueAsync(db, message, member, bot, message.SentAt, default);
            await db.SaveChangesAsync();
            await using var answering = new SwoovrDbContext(options);
            await new BotResponder(answering, services, new BotProviderRouter([new StructuredFlowProvider(answering, config)], config), TimeProvider.System, NullLogger<BotResponder>.Instance)
                .AnswerAsync(conversation, default);
        }
        async Task<BotCard?> NewestCard(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.BotCards.Where(c => c.ConversationId == conversation).OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(); }
        var chat = anaThread[0].ConversationId;
        await Say(chat, ana, guide, "Any tips on a first message?");
        check("D508 a keyword reaches its topic", (await NewestCard(chat)) is { NodeId: "icebreakers" });
        await Say(chat, ana, guide, "1");
        var first = await NewestCard(chat);
        check("D508 a typed number picks the open card's option", first is { NodeId: "first-message" } && first.Prompt.StartsWith("Skip a plain"));

        // Version pinning: an Admin publishes a new Dating version; the chat keeps its version until the menu.
        await using (var db = new SwoovrDbContext(options))
        {
            var current = await db.BotFlowVersions.SingleAsync(v => v.FlowId == datingFlow && v.Status == BotFlowStatus.Published);
            var graph = BotFlowGraph.Parse(current.Graph)!;
            var edited = graph with { Nodes = [.. graph.Nodes.Select(n => n.Id == "keep-going" ? n with { Text = "Fictional edited answer about keeping a chat going." } : n)] };
            current.Status = BotFlowStatus.Retired;
            await db.SaveChangesAsync();
            db.BotFlowVersions.Add(new BotFlowVersion { Id = Guid.NewGuid(), FlowId = datingFlow, Number = current.Number + 1, Status = BotFlowStatus.Published, Graph = edited.Write(), CreatedAt = now, PublishedAt = now });
            await db.SaveChangesAsync();
        }
        await Say(chat, ana, guide, "back");
        await Say(chat, ana, guide, "2");
        check("D508 a chat stays on its version (the old answer)", (await NewestCard(chat))?.Prompt.StartsWith("Ask questions that can't") == true);
        await Say(chat, ana, guide, "menu");
        await Say(chat, ana, guide, "1");
        await Say(chat, ana, guide, "2");
        check("D508 after the main menu it moves to the newest version", (await NewestCard(chat))?.Prompt == "Fictional edited answer about keeping a chat going.");

        // A chat from before flows existed: the menu on the next message, no greeting replay.
        Guid old;
        await using (var db = new SwoovrDbContext(options))
        {
            var (low, high) = ConnectionRequest.Pair(ben, guide);
            var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Dating, CreatedAt = now.AddDays(-2), LastMessageAt = now.AddDays(-2) };
            db.Conversations.Add(conversation);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = ben, ToAccountId = guide, PairLow = low, PairHigh = high, ModeId = ConnectionModeIds.Dating,
                Status = ConnectionRequestStatus.Accepted, CreatedAt = now.AddDays(-2), AnsweredAt = now.AddDays(-2) });
            db.Messages.Add(new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = guide, Kind = MessageKind.Text, Body = welcome, SentAt = now.AddDays(-2) });
            await db.SaveChangesAsync();
            old = conversation.Id;
        }
        await Say(old, ben, guide, "hello?");
        var oldThread = await Thread(ben, guide);
        check("D508 an existing chat gets the lead line and the menu, without replaying the welcome", oldThread.Count == 4 && oldThread.Count(m => m.Body == welcome) == 1
            && oldThread[2].Body == BotCopy.MenuLead && oldThread[3].Kind == MessageKind.BotCard);

        // A question the flow doesn't know gets the fallback. PR 784 review: the person option stays hidden until handoff can complete (#768).
        await Say(old, ben, guide, "What's the capital of Peru?");
        var fallback = await NewestCard(old);
        check("D508 unknown text gets the fallback", fallback is { NodeId: "fallback" }
            && BotCardPolicy.Read(fallback.Options).Any(o => o.Action == BotCardAction.HandoffOffer) == StructuredFlowProvider.HandoffConnected);

        // PR 784 review: a choice is read against the card it was made on, even when typed text queued before it moved the chat.
        await Say(old, ben, guide, "menu");
        var menuCard = await NewestCard(old);
        await using (var db = new SwoovrDbContext(options))
        {
            var latest = await db.Messages.Where(m => m.ConversationId == old).MaxAsync(m => m.SentAt);
            var typed = new Message { Id = Guid.NewGuid(), ConversationId = old, SenderAccountId = ben, Kind = MessageKind.Text, Body = "profile", SentAt = latest.AddMilliseconds(1) };
            var picked = new Message { Id = Guid.NewGuid(), ConversationId = old, SenderAccountId = ben, Kind = MessageKind.BotChoice, Body = "Icebreakers", SentAt = latest.AddMilliseconds(2) };
            var card = await db.BotCards.SingleAsync(c => c.MessageId == menuCard!.MessageId);
            (card.ChosenOptionId, card.ChosenAt) = ("icebreakers", picked.SentAt);
            db.Messages.AddRange(typed, picked);
            await BotTurns.EnqueueAsync(db, typed, ben, guide, typed.SentAt, default);
            await BotTurns.EnqueueAsync(db, picked, ben, guide, picked.SentAt, default, card, "icebreakers");
            await db.SaveChangesAsync();
        }
        await using (var answering = new SwoovrDbContext(options))
            await new BotResponder(answering, services, new BotProviderRouter([new StructuredFlowProvider(answering, config)], config), TimeProvider.System, NullLogger<BotResponder>.Instance)
                .AnswerAsync(old, default);
        await using (var db = new SwoovrDbContext(options))
        {
            var lastTwo = await db.BotCards.Where(c => c.ConversationId == old).OrderByDescending(c => c.CreatedAt).Take(2).Select(c => c.NodeId).ToListAsync();
            check("PR 784 a queued choice follows the card it was made on", lastTwo is ["icebreakers", "profile"]);
        }

        // PR 785 review: a bot under a NoMessages restriction (its account still Active) doesn't answer; the turn is cancelled.
        await using (var db = new SwoovrDbContext(options))
        {
            db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = guide, Kind = SanctionKind.Restriction, NoMessages = true, Reason = "Fictional restriction", StartsAt = now.AddMinutes(-1),
                CreatedBy = ana, CreatedByRole = AccountRole.Admin });
            await db.SaveChangesAsync();
        }
        var beforeRestricted = (await Thread(ben, guide)).Count;
        await Say(old, ben, guide, "menu");
        await using (var db = new SwoovrDbContext(options))
        {
            var last = await db.BotTurns.Where(t => t.ConversationId == old).OrderByDescending(t => t.CreatedAt).FirstAsync();
            check("PR 785 a restricted bot's pending turn is cancelled, not answered", last.Status == BotTurnStatus.Cancelled && last.Outcome == BotTurnCancel.Unavailable
                && (await Thread(ben, guide)).Count == beforeRestricted + 1);
        }
    }
}
