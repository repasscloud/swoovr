using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D494 (issue 735, CONFIRMED) on real PostgreSQL: a request to an official bot is accepted, and the bot's welcome (when an
/// Admin set one) is the first message of a new chat, sent by the bot and unread for the member; a bot with no welcome just
/// accepts; no second welcome into a chat already open; the start-up pass accepts requests that were already pending once
/// (idempotent, and once only when two hosts run it together); a blocked pair stays pending; a changed welcome reaches only
/// new chats; a bot still never sends a request or writes first.
/// </summary>
static class BotWelcomePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        // Its own disposable database, so no other fixture's pending requests to bots are answered here.
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_welcome_" + Guid.NewGuid().ToString("N");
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
        const string friends = ConnectionModeIds.Friends, dating = ConnectionModeIds.Dating;
        const string hello = "Hi! I'm the fictional Swoovr guide.\nAsk me anything about getting started.";
        Guid guide = Guid.NewGuid(), quiet = Guid.NewGuid(), human = Guid.NewGuid();
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid(), cal = Guid.NewGuid(), dee = Guid.NewGuid(), eve = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            var n = 0;
            foreach (var id in new[] { guide, quiet, human, ana, ben, cal, dee, eve })
            {
                var bot = id == guide || id == quiet;
                db.Accounts.Add(new Account
                {
                    Id = id, Issuer = bot ? BotProfiles.Issuer : "https://issuer.example.test/realms/members", Subject = bot ? BotProfiles.Subject(id) : "bot-welcome-" + id,
                    Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now,
                });
                db.MemberProfiles.Add(new MemberProfile
                {
                    AccountId = id, Bot = bot, BotWelcome = id == guide ? hello : null, DisplayName = "Fictional bot welcome person " + n++,
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1),
                });
            }
            await db.SaveChangesAsync();
        }

        async Task<Guid> Pending(Guid from, Guid to, string mode, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(from, to);
            var request = new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = from, ToAccountId = to, PairLow = low, PairHigh = high, ModeId = mode, Status = ConnectionRequestStatus.Pending, CreatedAt = at };
            db.ConnectionRequests.Add(request);
            await db.SaveChangesAsync();
            return request.Id;
        }
        async Task<BotAnswers.Accepted?> Accept(Guid id)
        {
            await using var db = new SwoovrDbContext(options);
            return await BotAnswers.AcceptAsync(db, id, now, default);
        }
        async Task<ConnectionRequestStatus> Status(Guid id)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.ConnectionRequests.Where(r => r.Id == id).Select(r => r.Status).SingleAsync();
        }
        async Task<List<Message>> Chat(Guid member, Guid bot)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(member, bot);
            return await db.Messages.Where(m => db.Conversations.Any(c => c.Id == m.ConversationId && c.PairLow == low && c.PairHigh == high)).OrderBy(m => m.SentAt).ToListAsync();
        }

        // A request to a bot with a welcome: accepted at once, and the welcome opens a new chat in the request's mode.
        var first = await Pending(ana, guide, friends, now);
        var accepted = await Accept(first);
        check("D494 a request to a bot is accepted", accepted is { Request.Status: ConnectionRequestStatus.Accepted } && await Status(first) == ConnectionRequestStatus.Accepted);
        var chat = await Chat(ana, guide);
        check("D494 the welcome is the chat's one message, sent by the bot", chat.Count == 1 && chat[0].SenderAccountId == guide && chat[0].Kind == MessageKind.Text
            && chat[0].Body == hello && accepted!.Welcome?.Id == chat[0].Id);
        await using (var db = new SwoovrDbContext(options))
        {
            var conversation = await db.Conversations.SingleAsync(c => c.Id == chat[0].ConversationId);
            check("D494 the chat is open, starts in the request's mode and is listed first by the welcome", conversation.ClosedAt is null && conversation.OriginModeId == friends
                && conversation.LastMessageAt == chat[0].SentAt);
            check("D494 the welcome is unread for the member, like any message", (await MessagingEndpoints.UnreadAsync(db, ana, [conversation.Id], default)).GetValueOrDefault(conversation.Id) == 1);
            check("D494 the member can now write to the bot", await MessagingEndpoints.ConnectedAsync(db, ana, guide, default));
            check("D494 the audit holds ids and the mode, never the welcome text",
                await db.AuditEntries.AnyAsync(a => a.Action == "request.accepted" && a.ActorAccountId == guide && a.TargetId == first.ToString() && a.Detail == friends)
                && await db.AuditEntries.AnyAsync(a => a.Action == "message.bot-welcome" && a.TargetId == conversation.Id.ToString())
                && !await db.AuditEntries.AnyAsync(a => a.Detail != null && a.Detail.Contains("Swoovr guide")));
            // D108 unchanged: the welcome doesn't count as the member writing, so the bot still can't write again through the send route.
            var memberWrote = await db.Messages.AnyAsync(m => m.ConversationId == conversation.Id && m.SenderAccountId == ana);
            check("D494 a bot still may only reply after its welcome", MessagingPolicy.CanSend(new SendFacts(SenderIsBot: true, Connected: true, RecipientParticipates: true,
                OtherHasWritten: memberWrote, TravellerBeforeArrival: false, SentLastMinute: 0), "Another message") == SendRefusal.BotMayOnlyReply);
        }
        check("D494 answering again changes nothing", await Accept(first) is null && (await Chat(ana, guide)).Count == 1);

        // Another mode with the same bot: accepted, but the chat is already open, so no second welcome.
        var second = await Pending(ana, guide, dating, now.AddSeconds(1));
        var again = await Accept(second);
        check("D494 a second mode is accepted without a second welcome", again is { Welcome: null } && await Status(second) == ConnectionRequestStatus.Accepted
            && (await Chat(ana, guide)).Count == 1);

        // A bot with no welcome just accepts: no chat is opened for it.
        var silent = await Pending(ana, quiet, friends, now);
        var plain = await Accept(silent);
        check("D494 a bot with no welcome just accepts", plain is { Welcome: null } && await Status(silent) == ConnectionRequestStatus.Accepted);
        await using (var db = new SwoovrDbContext(options))
        {
            var (low, high) = ConnectionRequest.Pair(ana, quiet);
            check("D494 no chat or message without a welcome", !await db.Conversations.AnyAsync(c => c.PairLow == low && c.PairHigh == high));
        }

        // A request to a person is never answered by this path.
        var person = await Pending(ana, human, friends, now);
        check("D494 a request to a person stays pending", await Accept(person) is null && await Status(person) == ConnectionRequestStatus.Pending);

        // A blocked pair stays pending (the block cancels it in practice; this path never connects across one).
        var blocked = await Pending(eve, guide, friends, now);
        await using (var db = new SwoovrDbContext(options))
        {
            db.Blocks.Add(new Block { BlockerAccountId = eve, BlockedAccountId = guide, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        check("D494 never across a block", await Accept(blocked) is null && await Status(blocked) == ConnectionRequestStatus.Pending && (await Chat(eve, guide)).Count == 0);
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Blocks.Where(b => b.BlockerAccountId == eve).ExecuteDeleteAsync();
            await db.ConnectionRequests.Where(r => r.Id == blocked).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ConnectionRequestStatus.Cancelled));
        }

        // Requests already pending before this change (the start-up pass): accepted and welcomed once, oldest first.
        var older = await Pending(ben, guide, friends, now.AddDays(-3));
        var olderQuiet = await Pending(ben, quiet, dating, now.AddDays(-2));
        int firstRun, secondRun;
        await using (var db = new SwoovrDbContext(options)) firstRun = await BotAnswers.AcceptPendingAsync(db, now, default);
        check("D494 the start-up pass accepts pending requests to bots", firstRun == 2 && await Status(older) == ConnectionRequestStatus.Accepted
            && await Status(olderQuiet) == ConnectionRequestStatus.Accepted);
        check("D494 the start-up pass sends the welcome", (await Chat(ben, guide)) is [{ Body: hello } m] && m.SenderAccountId == guide && (await Chat(ben, quiet)).Count == 0);
        check("D494 the start-up pass leaves requests to people pending", await Status(person) == ConnectionRequestStatus.Pending);
        await using (var db = new SwoovrDbContext(options)) secondRun = await BotAnswers.AcceptPendingAsync(db, now, default);
        check("D494 the start-up pass is idempotent", secondRun == 0 && (await Chat(ben, guide)).Count == 1);

        // Two hosts starting together: each pending request is accepted, and welcomed, once.
        var racing = await Pending(cal, guide, friends, now.AddDays(-1));
        var runs = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
        {
            await using var db = new SwoovrDbContext(options);
            return await BotAnswers.AcceptPendingAsync(db, now, default);
        }));
        check("D494 two hosts accept a pending request once", runs.Sum() == 1 && await Status(racing) == ConnectionRequestStatus.Accepted && (await Chat(cal, guide)).Count == 1);

        // A changed welcome reaches only new chats; one sent earlier stays as it was.
        const string updated = "Welcome to Swoovr, from the fictional guide.";
        await using (var db = new SwoovrDbContext(options))
            await db.MemberProfiles.Where(p => p.AccountId == guide).ExecuteUpdateAsync(u => u.SetProperty(p => p.BotWelcome, updated));
        await Accept(await Pending(dee, guide, friends, now));
        check("D494 a changed welcome reaches new chats only", (await Chat(dee, guide)) is [{ Body: updated }] && (await Chat(ana, guide)) is [{ Body: hello }]);

        // D108, D124: none of this sends a request from a bot.
        await using (var db = new SwoovrDbContext(options))
            check("D494 bots never send requests", !await db.ConnectionRequests.AnyAsync(r => r.FromAccountId == guide || r.FromAccountId == quiet));
    }
}
