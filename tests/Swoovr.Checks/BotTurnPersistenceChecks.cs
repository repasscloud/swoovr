using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Swoovr.Api.Bots;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D506 (#764) on real PostgreSQL. Covers:
/// - a member's message to an official bot leaves exactly one turn, and a message to a person leaves none;
/// - the responder answers it once, after the member's message, as the bot;
/// - answering again, or from two responders at once, never duplicates or reorders;
/// - a failing provider leaves the turn waiting (later turns wait behind it) and gives up after the last attempt;
/// - a refused answer is never written;
/// - a block cancels every pending turn;
/// - a chat that existed before (with its welcome) answers on the next message with no greeting replay;
/// - a photo gets the can't-read reply;
/// - turns go with the member's messages.
/// </summary>
static class BotTurnPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_turns_" + Guid.NewGuid().ToString("N");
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

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>A provider that fails while <see cref="Failing"/> is set, or returns nothing when <see cref="Empty"/> is set.</summary>
    private sealed class Flaky : IBotResponseProvider
    {
        public bool Failing { get; set; }
        public bool Empty { get; set; }
        public int Calls { get; private set; }
        private readonly BotStructuredProvider inner = new();
        public string Key => BotProviders.Structured;
        public Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken)
        {
            Calls++;
            if (Failing) throw new TimeoutException("fictional provider outage");
            return Empty ? Task.FromResult(new BotTurnResult([], BotOutcomes.Answered)) : inner.RespondAsync(context, cancellationToken);
        }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var start = DateTimeOffset.UtcNow;
        var clock = new Clock(start);
        var provider = new Flaky();
        var router = new BotProviderRouter([provider], new ConfigurationBuilder().Build());
        var services = new ServiceCollection().BuildServiceProvider();
        Guid guide = Guid.NewGuid(), human = Guid.NewGuid(), ana = Guid.NewGuid(), ben = Guid.NewGuid(), cal = Guid.NewGuid();
        const string welcome = "Hi! I'm the fictional Swoovr friendship companion.";
        await using (var db = new SwoovrDbContext(options))
        {
            var n = 0;
            foreach (var id in new[] { guide, human, ana, ben, cal })
            {
                var bot = id == guide;
                db.Accounts.Add(new Account
                {
                    Id = id, Issuer = bot ? BotProfiles.Issuer : "https://issuer.example.test/realms/members", Subject = bot ? BotProfiles.Subject(id) : "bot-turns-" + id,
                    Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = start, LastSeenAt = start,
                });
                db.MemberProfiles.Add(new MemberProfile
                {
                    AccountId = id, Bot = bot, BotWelcome = bot ? welcome : null, DisplayName = "Fictional bot turns person " + n++,
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1),
                });
            }
            await db.SaveChangesAsync();
        }

        async Task<Guid> Chat(Guid member, Guid other, string mode)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(member, other);
            var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, OriginModeId = mode, CreatedAt = clock.Now, LastMessageAt = clock.Now };
            db.Conversations.Add(conversation);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = member, ToAccountId = other, PairLow = low, PairHigh = high, ModeId = mode,
                Status = ConnectionRequestStatus.Accepted, CreatedAt = clock.Now, AnsweredAt = clock.Now });
            await db.SaveChangesAsync();
            return conversation.Id;
        }
        async Task<(Message Message, bool Turn)> Send(Guid conversation, Guid from, Guid to, string text, MessageKind kind = MessageKind.Text)
        {
            clock.Now = clock.Now.AddMilliseconds(5);
            await using var db = new SwoovrDbContext(options);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = from, Kind = kind, Body = text, SentAt = clock.Now };
            db.Messages.Add(message);
            var turn = await BotTurns.EnqueueAsync(db, message, from, to, clock.Now, default);
            await db.SaveChangesAsync();
            return (message, turn);
        }
        async Task<int> Answer(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await new BotResponder(db, services, router, clock, NullLogger<BotResponder>.Instance).AnswerAsync(conversation, default);
        }
        async Task<List<Message>> Thread(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.Messages.Where(m => m.ConversationId == conversation).OrderBy(m => m.SentAt).ThenBy(m => m.Id).ToListAsync();
        }
        async Task<List<BotTurn>> Turns(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.BotTurns.Where(t => t.ConversationId == conversation).OrderBy(t => t.CreatedAt).ToListAsync();
        }

        // One message, one turn, one answer.
        var anaChat = await Chat(ana, guide, ConnectionModeIds.Friends);
        var (hello, queued) = await Send(anaChat, ana, guide, "Hello there");
        check("D506 a message to a bot leaves one turn", queued && (await Turns(anaChat)) is [{ Status: BotTurnStatus.Pending, InputKind: BotInputKind.Text } t0] && t0.TriggerMessageId == hello.Id);
        check("D506 the responder writes one answer", await Answer(anaChat) == 1);
        var thread = await Thread(anaChat);
        check("D506 the answer is the bot's, after the member's message, in the mode's voice", thread.Count == 2 && thread[1].SenderAccountId == guide
            && thread[1].SentAt > hello.SentAt && thread[1].Kind == MessageKind.Text && thread[1].Body == BotCopy.Holding(ConnectionModeIds.Friends));
        var turns = await Turns(anaChat);
        check("D506 the turn is done with its outcome", turns is [{ Status: BotTurnStatus.Done, Outcome: BotOutcomes.Fallback, Attempts: 1 }]);
        await using (var db = new SwoovrDbContext(options))
        {
            var state = await db.BotConversationStates.SingleOrDefaultAsync(s => s.ConversationId == anaChat);
            check("D506 the conversation state is kept in the chat's mode", state is { ModeId: ConnectionModeIds.Friends, Revision: 1 } && state.BotAccountId == guide);
            var conversation = await db.Conversations.SingleAsync(c => c.Id == anaChat);
            check("D506 the answer lists the chat first", conversation.LastMessageAt == thread[1].SentAt);
        }
        check("D506 answering again writes nothing", await Answer(anaChat) == 0 && (await Thread(anaChat)).Count == 2);

        // A message to a person never leaves a turn; nor does a farewell to a bot.
        var humanChat = await Chat(ben, human, ConnectionModeIds.Dating);
        check("D506 a message to a person leaves no turn", !(await Send(humanChat, ben, human, "Hi")).Turn && (await Turns(humanChat)).Count == 0);
        check("D506 a farewell to a bot leaves no turn", !(await Send(anaChat, ana, guide, "Bye", MessageKind.Farewell)).Turn);

        // Two quick messages, answered by two responders at once: two answers, in order, never duplicated.
        var (first, _) = await Send(anaChat, ana, guide, "First question");
        var (second, _) = await Send(anaChat, ana, guide, "Second question");
        var both = await Task.WhenAll(Answer(anaChat), Answer(anaChat));
        thread = await Thread(anaChat);
        var replies = thread.Where(m => m.SenderAccountId == guide && m.SentAt > second.SentAt).ToList();
        check("D506 two responders at once write each answer once", both.Sum() == 2 && replies.Count == 2);
        turns = await Turns(anaChat);
        check("D506 both turns are done, in order", turns.Count(t => t.Status == BotTurnStatus.Done) == 3 && turns.All(t => t.Status == BotTurnStatus.Done));

        // A provider outage: the turn waits with a back-off, a later turn waits behind it, and nothing is written.
        provider.Failing = true;
        var (outage, _) = await Send(anaChat, ana, guide, "Are you there?");
        var (behind, _) = await Send(anaChat, ana, guide, "Hello?");
        var before = (await Thread(anaChat)).Count;
        check("D506 a failed attempt writes nothing", await Answer(anaChat) == 0 && (await Thread(anaChat)).Count == before);
        turns = await Turns(anaChat);
        var waiting = turns.Single(t => t.TriggerMessageId == outage.Id);
        check("D506 the failed turn waits with a back-off and a code", waiting is { Status: BotTurnStatus.Pending, Attempts: 1, FailureCode: "TimeoutException" }
            && waiting.NextAttemptAt > clock.Now);
        check("D506 a later turn waits behind it", turns.Single(t => t.TriggerMessageId == behind.Id) is { Status: BotTurnStatus.Pending, Attempts: 0 });
        await using (var db = new SwoovrDbContext(options))
        {
            var due = await BotResponder.DueAsync(db, clock.Now, 50, default);
            check("PR 780 a chat whose oldest turn is backing off isn't due, though a later turn is", !due.Contains(anaChat));
            check("PR 780 it is due once the back-off ends", (await BotResponder.DueAsync(db, waiting.NextAttemptAt.AddSeconds(1), 50, default)).Contains(anaChat));
        }
        var calls = provider.Calls;
        check("D506 nothing is retried before the back-off", await Answer(anaChat) == 0 && provider.Calls == calls);
        provider.Failing = false;
        clock.Now = waiting.NextAttemptAt.AddSeconds(1);
        check("D506 after the back-off both are answered in order", await Answer(anaChat) == 2);
        thread = await Thread(anaChat);
        var last = thread.TakeLast(2).ToList();
        check("D506 the answers follow both messages", last.All(m => m.SenderAccountId == guide && m.SentAt > behind.SentAt) && last[0].SentAt < last[1].SentAt);

        // A provider that keeps failing: given up after the last attempt, and the chat moves on.
        provider.Failing = true;
        var (doomed, _) = await Send(anaChat, ana, guide, "Still there?");
        for (var i = 0; i < BotTurnPolicy.MaxAttempts; i++)
        {
            await Answer(anaChat);
            clock.Now = clock.Now.AddMinutes(10);
        }
        provider.Failing = false;
        check("D506 a turn is cancelled after the last attempt", (await Turns(anaChat)).Single(t => t.TriggerMessageId == doomed.Id)
            is { Status: BotTurnStatus.Cancelled, Outcome: BotTurnCancel.Failed, Attempts: BotTurnPolicy.MaxAttempts });

        // PR 782 review: a failure recorded by one responder never overwrites another's progress. Two responders fail the same
        // turn at once: the attempt count rises by one per real attempt, and an answered turn is never marked failed afterwards.
        provider.Failing = true;
        var (raced, _) = await Send(anaChat, ana, guide, "Race me");
        await Task.WhenAll(Answer(anaChat), Answer(anaChat));
        check("PR 782 concurrent failures count each real attempt once", (await Turns(anaChat)).Single(t => t.TriggerMessageId == raced.Id) is { Status: BotTurnStatus.Pending, Attempts: 1 });
        provider.Failing = false;
        clock.Now = clock.Now.AddMinutes(10);
        await Answer(anaChat);
        check("PR 782 it is answered after the back-off", (await Turns(anaChat)).Single(t => t.TriggerMessageId == raced.Id) is { Status: BotTurnStatus.Done, Attempts: 2 });

        // A refused answer (no output) is never written.
        provider.Empty = true;
        var (refused, _) = await Send(anaChat, ana, guide, "Anything?");
        before = (await Thread(anaChat)).Count;
        check("D506 an answer with no output is refused", await Answer(anaChat) == 0 && (await Thread(anaChat)).Count == before
            && (await Turns(anaChat)).Single(t => t.TriggerMessageId == refused.Id) is { Status: BotTurnStatus.Pending, FailureCode: nameof(BotAnswerRefusedException) });
        provider.Empty = false;
        await using (var db = new SwoovrDbContext(options))
            await db.BotTurns.Where(t => t.TriggerMessageId == refused.Id).ExecuteUpdateAsync(u => u.SetProperty(t => t.NextAttemptAt, clock.Now));
        check("D506 it is answered once the provider behaves", await Answer(anaChat) == 1);

        // A photo gets the can't-read reply.
        await Send(anaChat, ana, guide, "", MessageKind.Photo);
        await Answer(anaChat);
        check("D506 a photo gets the can't-read reply", (await Thread(anaChat))[^1] is { Body: BotCopy.CantRead } reply && reply.SenderAccountId == guide);

        // A chat from before this change, opened by the welcome: answered on the next message, the welcome not replayed.
        var calChat = await Chat(cal, guide, ConnectionModeIds.Friends);
        await using (var db = new SwoovrDbContext(options))
        {
            db.Messages.Add(new Message { Id = Guid.NewGuid(), ConversationId = calChat, SenderAccountId = guide, Kind = MessageKind.Text, Body = welcome, SentAt = clock.Now });
            await db.SaveChangesAsync();
        }
        await Send(calChat, cal, guide, "Hi, what can you do?");
        await Answer(calChat);
        thread = await Thread(calChat);
        check("D506 an existing chat answers its next message, without replaying the welcome", thread.Count == 3 && thread.Count(m => m.Body == welcome) == 1
            && thread[2].SenderAccountId == guide && thread[2].Body != welcome);

        // A block cancels every pending turn, and nothing is written.
        await Send(calChat, cal, guide, "One more");
        await using (var db = new SwoovrDbContext(options))
        {
            db.Blocks.Add(new Block { BlockerAccountId = cal, BlockedAccountId = guide, CreatedAt = clock.Now });
            await db.SaveChangesAsync();
        }
        before = (await Thread(calChat)).Count;
        check("D506 a block cancels pending turns", await Answer(calChat) == 0 && (await Thread(calChat)).Count == before
            && (await Turns(calChat)).Last() is { Status: BotTurnStatus.Cancelled, Outcome: BotTurnCancel.Closed });

        // PR 780 review: a bot under a NoMessages restriction (its account still Active) doesn't answer; its turns are cancelled.
        var deeChat = await Chat(ben, guide, ConnectionModeIds.Friends);
        await using (var db = new SwoovrDbContext(options))
        {
            db.Sanctions.Add(new Sanction { Id = Guid.NewGuid(), AccountId = guide, Kind = SanctionKind.Restriction, NoMessages = true, Reason = "Fictional restriction",
                StartsAt = clock.Now.AddMinutes(-1), CreatedBy = ben, CreatedByRole = AccountRole.Admin });
            await db.SaveChangesAsync();
        }
        await Send(deeChat, ben, guide, "Hello?");
        check("PR 780 a restricted bot doesn't answer; the turn is cancelled", await Answer(deeChat) == 0
            && (await Turns(deeChat)) is [{ Status: BotTurnStatus.Cancelled, Outcome: BotTurnCancel.Unavailable }]);
        await using (var db = new SwoovrDbContext(options)) await db.Sanctions.Where(x => x.AccountId == guide).ExecuteDeleteAsync();
        await using (var db = new SwoovrDbContext(options))
            await db.Conversations.Where(c => c.Id == deeChat).ExecuteUpdateAsync(u => u.SetProperty(c => c.ClosedAt, clock.Now).SetProperty(c => c.ClosedReason, ClosedReasons.Disconnected));

        // A bot that stops being a bot isn't answered for.
        var benChat = await Chat(ben, guide, ConnectionModeIds.Business);
        await Send(benChat, ben, guide, "Hello");
        await using (var db = new SwoovrDbContext(options)) await db.MemberProfiles.Where(p => p.AccountId == guide).ExecuteUpdateAsync(u => u.SetProperty(p => p.Bot, false));
        check("D506 no answer once the account is no longer a bot", await Answer(benChat) == 0 && (await Turns(benChat)) is [{ Status: BotTurnStatus.Cancelled, Outcome: BotTurnCancel.NotABot }]);
        await using (var db = new SwoovrDbContext(options)) await db.MemberProfiles.Where(p => p.AccountId == guide).ExecuteUpdateAsync(u => u.SetProperty(p => p.Bot, true));

        // Turns go with the member's messages (account deletion removes their messages).
        await using (var db = new SwoovrDbContext(options))
        {
            await db.Messages.Where(m => m.SenderAccountId == ana).ExecuteDeleteAsync();
            check("D506 turns go with the member's messages", !await db.BotTurns.AnyAsync(t => t.MemberAccountId == ana));
            check("D506 turns hold no text", typeof(BotTurn).GetProperties().All(p => p.Name is not ("Body" or "Text")));
        }
    }
}
