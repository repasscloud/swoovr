using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Swoovr.Api;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Bots;
using Swoovr.Api.Connections;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Email;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D510 (#768) on real PostgreSQL, with the staff routes in an in-process host (only token validation is replaced).
///
/// The member:
/// - unanswered text becomes the question a handoff would share; declining shares nothing;
/// - "yes, pass it on" creates one handoff holding that one question only, audited without its text;
/// - more unanswered text while it waits gets the waiting card, never a second handoff;
/// - without a question, the bot asks for one first;
/// - the member can cancel.
///
/// Staff:
/// - members can't read the queue, and the list carries no question text;
/// - claims race on the revision, and only the assignee (or an Admin taking over) replies;
/// - a stale sign-in can't change anything;
/// - a reply lands in the chat as "staffReply" from the bot's side, never as a bot text message, and can resolve the handoff;
/// - a block cancels open handoffs when the queue is read.
///
/// Retention erases the question 90 days after the handoff closes.
/// </summary>
static class BotHandoffPersistenceChecks
{
    const string Scheme = "bot-handoff-checks";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_handoffs_" + Guid.NewGuid().ToString("N");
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
        var keycloak = new KeycloakOptions { BaseUrl = "https://bot-handoffs.example.test" };
        Account A(AccountRealm realm, bool bot = false) => new()
        {
            Id = Guid.NewGuid(), Realm = realm, Issuer = bot ? BotProfiles.Issuer : keycloak.Issuer(realm == AccountRealm.Staff ? keycloak.StaffRealm : keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now,
            Email = bot ? null : "fictional.handoff." + Guid.NewGuid().ToString("N")[..8] + "@example.test", EmailAcceptedAt = bot ? null : now.AddDays(-3),
            RegisteredFirstName = bot ? null : "Fictional", RegisteredLastName = bot ? null : "Handoff", RegisteredNamesConfirmedAt = bot ? null : now.AddDays(-3),
        };
        Account ana = A(AccountRealm.Members), ben = A(AccountRealm.Members), guide = A(AccountRealm.Members, bot: true);
        guide.Subject = BotProfiles.Subject(guide.Id);
        Account support = A(AccountRealm.Staff), support2 = A(AccountRealm.Staff), staffAdmin = A(AccountRealm.Staff);
        const string welcome = "Hey! I'm Swoovr's fictional dating companion.";
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.AddRange(ana, ben, guide, support, support2, staffAdmin);
            foreach (var a in new[] { ana, ben, guide })
            {
                var bot = a == guide;
                db.MemberProfiles.Add(new MemberProfile { AccountId = a.Id, PublicId = Guid.NewGuid(), Bot = bot, BotWelcome = bot ? welcome : null, DisplayName = bot ? "Fictional Guide" : "Fictional Member",
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1), OnboardingCompletedAt = now });
                if (!bot) db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = a.Email!, AccountId = a.Id, CreatedAt = now, ActivatedAt = now });
            }
            db.RoleGrants.AddRange(new RoleGrant { Id = Guid.NewGuid(), AccountId = support.Id, Role = AccountRole.Support, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = support2.Id, Role = AccountRole.Support, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = staffAdmin.Id, Role = AccountRole.Admin, GrantedAt = now });
            await db.SaveChangesAsync();
            await BotFlowSeeder.SeedAsync(db, now, default);
        }
        async Task<Guid> Connect(Account member)
        {
            Guid request;
            await using (var db = new SwoovrDbContext(options))
            {
                var (low, high) = ConnectionRequest.Pair(member.Id, guide.Id);
                request = Guid.NewGuid();
                db.ConnectionRequests.Add(new ConnectionRequest { Id = request, FromAccountId = member.Id, ToAccountId = guide.Id, PairLow = low, PairHigh = high, ModeId = ConnectionModeIds.Dating,
                    Status = ConnectionRequestStatus.Pending, CreatedAt = now });
                await db.SaveChangesAsync();
            }
            await using var accept = new SwoovrDbContext(options);
            return (await BotAnswers.AcceptAsync(accept, request, now, default))!.Welcome!.ConversationId;
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection([new("Bots:Handoff:Enabled", "true")]).Build();
        var none = new ServiceCollection().BuildServiceProvider();
        async Task Answer(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            await new BotResponder(db, none, new BotProviderRouter([new StructuredFlowProvider(db, config)], config), TimeProvider.System, NullLogger<BotResponder>.Instance)
                .AnswerAsync(conversation, default);
        }
        async Task<DateTimeOffset> Latest(SwoovrDbContext db, Guid conversation) => (await db.Messages.Where(m => m.ConversationId == conversation).MaxAsync(m => m.SentAt)).AddMilliseconds(1);
        async Task<Message> Say(Guid conversation, Account member, string text)
        {
            Message message;
            await using (var db = new SwoovrDbContext(options))
            {
                message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = member.Id, Kind = MessageKind.Text, Body = text, SentAt = await Latest(db, conversation) };
                db.Messages.Add(message);
                await BotTurns.EnqueueAsync(db, message, member.Id, guide.Id, message.SentAt, default);
                await db.SaveChangesAsync();
            }
            await Answer(conversation);
            return message;
        }
        // Choosing an option exactly as the select route records it (the route itself is checked in BotCardPersistenceChecks).
        async Task Choose(Guid conversation, Account member, string option)
        {
            await using (var db = new SwoovrDbContext(options))
            {
                var card = await db.BotCards.Where(c => c.ConversationId == conversation && c.SupersededAt == null && c.ChosenAt == null).OrderByDescending(c => c.CreatedAt).FirstAsync();
                var label = BotCardPolicy.Read(card.Options).Single(o => o.Id == option).Label;
                var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = member.Id, Kind = MessageKind.BotChoice, Body = label, SentAt = await Latest(db, conversation) };
                (card.ChosenOptionId, card.ChosenAt) = (option, message.SentAt);
                db.Messages.Add(message);
                await BotTurns.EnqueueAsync(db, message, member.Id, guide.Id, message.SentAt, default, card, option);
                await db.SaveChangesAsync();
            }
            await Answer(conversation);
        }
        async Task<BotCard> Card(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.BotCards.Where(c => c.ConversationId == conversation).OrderByDescending(c => c.CreatedAt).FirstAsync(); }
        async Task<List<BotHandoff>> Handoffs(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.BotHandoffs.Where(h => h.ConversationId == conversation).OrderBy(h => h.CreatedAt).ToListAsync(); }
        async Task<Message> Last(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.Messages.Where(m => m.ConversationId == conversation).OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id).FirstAsync(); }

        var chat = await Connect(ana);
        // Unknown text, then "Ask the Swoovr team", then "No thanks": nothing is shared.
        var first = await Say(chat, ana, "Can you recommend a restaurant in Glenelg?");
        check("D510 unknown text gets the fallback with the person option", (await Card(chat)) is { NodeId: "fallback" } fb && BotCardPolicy.Read(fb.Options).Any(o => o.Action == BotCardAction.HandoffOffer));
        await using (var db = new SwoovrDbContext(options))
            check("D510 that message is remembered as the question to share", (await db.BotConversationStates.SingleAsync(s => s.ConversationId == chat)).PendingQuestionMessageId == first.Id);
        await Choose(chat, ana, "ask-team");
        var offer = await Card(chat);
        check("D510 the offer says exactly what is shared", offer.NodeId == "escalation" && offer.Prompt.Contains("only that question, your display name and which bot") && offer.Prompt.Contains("not the rest of this chat"));
        await Choose(chat, ana, "decline");
        check("D510 declining shares nothing", (await Handoffs(chat)).Count == 0);

        // Again, and this time yes: one handoff with that one question.
        var question = await Say(chat, ana, "Is there a way to change my username to something private?");
        await Choose(chat, ana, "ask-team");
        await Choose(chat, ana, "share");
        var handoffs = await Handoffs(chat);
        check("D510 yes creates one handoff with that question only", handoffs is [{ Status: BotHandoffStatus.Pending, Reason: BotHandoffPolicy.ReasonFallback }] h0 && h0[0].Question == question.Body
            && h0[0].QuestionMessageId == question.Id && h0[0].MemberAccountId == ana.Id && h0[0].BotAccountId == guide.Id && h0[0].ModeId == ConnectionModeIds.Dating);
        var handoff = handoffs[0];
        check("D510 the member is told and sees the waiting card", (await Card(chat)) is { NodeId: BotCopy.PendingNodeId } waiting && waiting.Prompt == BotCopy.HandoffPendingPrompt);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D510 the chat points at its open handoff", (await db.BotConversationStates.SingleAsync(s => s.ConversationId == chat)) is { HandoffId: var hid, PendingQuestionMessageId: null } && hid == handoff.Id);
            check("D510 the audit is the member's consent, with ids and the mode, never the question", await db.AuditEntries.AnyAsync(a => a.Action == "bot.handoff-created" && a.ActorAccountId == ana.Id
                && a.TargetId == handoff.Id.ToString() && a.Detail == ConnectionModeIds.Dating) && !await db.AuditEntries.AnyAsync(a => a.Detail != null && a.Detail.Contains("username")));
        }
        await Say(chat, ana, "Also what's the weather like?");
        check("D510 more unanswered text while it waits gets the waiting card, never a second handoff", (await Card(chat)).NodeId == BotCopy.PendingNodeId
            && (await Handoffs(chat)) is [{ Question: var q }] && q == question.Body);
        // PR 785 review: a photo while the question waits never brings back the offer (or a false "nothing has been shared").
        await using (var db = new SwoovrDbContext(options))
        {
            var photo = new Message { Id = Guid.NewGuid(), ConversationId = chat, SenderAccountId = ana.Id, Kind = MessageKind.Photo, Body = "", SentAt = await Latest(db, chat) };
            db.Messages.Add(photo);
            await BotTurns.EnqueueAsync(db, photo, ana.Id, guide.Id, photo.SentAt, default);
            await db.SaveChangesAsync();
        }
        await Answer(chat);
        check("PR 785 a photo while waiting gets the waiting card, not the offer", (await Card(chat)).NodeId == BotCopy.PendingNodeId && (await Handoffs(chat)).Count(h => h.Status == BotHandoffStatus.Pending) == 1);
        await Say(chat, ana, "No");
        check("PR 785 'No' while waiting never says nothing was shared", (await Last(chat)).Body != BotCopy.HandoffDeclined && (await Handoffs(chat)).Count(h => h.Status == BotHandoffStatus.Pending) == 1);
        await Say(chat, ana, "icebreakers");
        check("D510 the flow still answers while a question waits", (await Card(chat)).NodeId == "icebreakers");

        // Staff routes.
        await using var host = await Host.StartAsync(options, keycloak, new Dictionary<string, ClaimsPrincipal>
        {
            ["ana"] = User(ana, now, Scheme, staff: false), ["support"] = User(support, now, Scheme), ["support2"] = User(support2, now, Scheme), ["admin"] = User(staffAdmin, now, Scheme),
            ["support-stale"] = User(support, now.AddHours(-6), Scheme),
        });
        async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> Send(HttpMethod method, string path, string who, object? body = null)
        {
            using var request = new HttpRequestMessage(method, path);
            request.Headers.Add("X-Bot-Handoff-User", who);
            if (body is not null) request.Content = JsonContent.Create(body);
            using var response = await host.Http.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, raw.TrimStart() is ['{' or '[', ..] ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
        }
        check("D510 members can't read the queue", (await Send(HttpMethod.Get, "/api/admin/bot-handoffs", "ana")).Status == HttpStatusCode.Forbidden);
        var list = await Send(HttpMethod.Get, "/api/admin/bot-handoffs", "support");
        check("D510 Support sees the waiting handoff without its question", list.Status == HttpStatusCode.OK && list.Body.GetArrayLength() == 1
            && list.Body[0].GetProperty("status").GetString() == "pending" && !list.Raw.Contains("username") && list.Body[0].GetProperty("memberName").GetString() == "Fictional Member");
        check("PR 787 a stale sign-in can't read a question", (await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}", "support-stale")).Status == HttpStatusCode.Forbidden);
        var read = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}", "support");
        check("D510 opening one shows its question", read.Status == HttpStatusCode.OK && read.Body.GetProperty("question").GetString() == question.Body);
        long Rev(JsonElement e) => e.TryGetProperty("handoff", out var inner) ? inner.GetProperty("revision").GetInt64() : e.GetProperty("revision").GetInt64();
        var revision = Rev(read.Body);
        check("D510 a stale sign-in can't claim", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/claim", "support-stale", new BotHandoffAction(revision))).Status == HttpStatusCode.Forbidden);
        check("D510 a stale revision is refused", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/claim", "support", new BotHandoffAction(revision + 5))).Raw.Contains(BotHandoffCodes.Changed));
        var claimed = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/claim", "support", new BotHandoffAction(revision));
        check("D510 Support claims it", claimed.Status == HttpStatusCode.OK && claimed.Body.GetProperty("status").GetString() == "assigned" && claimed.Body.GetProperty("mine").GetBoolean());
        revision = Rev(claimed.Body);
        check("D510 another Support member can't take it", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/claim", "support2", new BotHandoffAction(revision))).Raw.Contains(BotHandoffCodes.NotAssignee));
        check("D510 only the assignee replies", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support2", new BotHandoffReply("Hello", revision))).Raw.Contains(BotHandoffCodes.NotAssignee));
        check("D510 an empty reply is refused", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply("  ", revision))).Status == HttpStatusCode.BadRequest);
        // PR 785 review: a staff reply follows the same standing rules as the bot's replies; a bot restricted from messages can't send one.
        var restriction = new Sanction { Id = Guid.NewGuid(), AccountId = guide.Id, Kind = SanctionKind.Restriction, NoMessages = true, Reason = "Fictional restriction",
            StartsAt = DateTimeOffset.UtcNow.AddMinutes(-1), CreatedBy = staffAdmin.Id, CreatedByRole = AccountRole.Admin };
        await using (var db = new SwoovrDbContext(options)) { db.Sanctions.Add(restriction); await db.SaveChangesAsync(); }
        var sanctioned = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply("Hello", revision));
        await using (var db = new SwoovrDbContext(options))
        {
            check("PR 785 a restricted bot's chat refuses a staff reply, and nothing is written", sanctioned.Raw.Contains(BotHandoffCodes.ChatClosed)
                && !await db.Messages.AnyAsync(m => m.ConversationId == chat && m.Kind == MessageKind.StaffReply));
            await db.Sanctions.Where(x => x.Id == restriction.Id).ExecuteDeleteAsync();
        }
        const string replyText = "Hi! Usernames can't be changed yet, but you can edit your display name in Me → Profile.";
        var replied = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply(replyText, revision, Resolve: true));
        check("D510 the assignee replies and resolves", replied.Status == HttpStatusCode.OK && replied.Body.GetProperty("status").GetString() == "resolved");
        var reply = await Last(chat);
        check("D510 the reply is a staffReply in the chat, from the bot's side, never a bot text message", reply is { Kind: MessageKind.StaffReply, Body: replyText } && reply.SenderAccountId == guide.Id
            && MessagingEndpoints.View(reply, ana.Id, now) is { Kind: "staffReply", Mine: false, Text: replyText });
        await using (var db = new SwoovrDbContext(options))
        {
            check("PR 787 a staff reply resets the member's unanswered run", await MessagingEndpoints.UnansweredCountAsync(db, chat, ana.Id, guide.Id, 10, default) == 0);
            check("PR 787 the reply's notification has no actor, so it reads as the Swoovr team", !await db.Notifications.AnyAsync(n => n.AccountId == ana.Id && n.Kind == NotificationKind.Message && n.ActorAccountId == guide.Id && n.CreatedAt >= reply.SentAt));
            check("D510 resolving clears the chat's waiting state", (await db.BotConversationStates.SingleAsync(s => s.ConversationId == chat)).HandoffId is null);
            check("D510 the audit names the staff member, never the reply", await db.AuditEntries.AnyAsync(a => a.Action == "bot.handoff-replied" && a.ActorAccountId == support.Id)
                && !await db.AuditEntries.AnyAsync(a => a.Detail != null && a.Detail.Contains("Usernames")));
        }
        check("D510 a resolved handoff can't be changed", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/cancel", "admin", new BotHandoffAction(Rev(replied.Body)))).Raw.Contains(BotHandoffCodes.Closed));

        // The member cancels a second question.
        await Say(chat, ana, "Can someone check my verification status?");
        await Choose(chat, ana, "ask-team");
        await Choose(chat, ana, "share");
        await Say(chat, ana, "2");
        check("D510 the member cancels a waiting question (typing 2 picks Cancel my request on the waiting card)", (await Handoffs(chat)).Last() is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelMember }
            && (await Last(chat)).Kind == MessageKind.BotCard);

        // An Admin takes over another's claim.
        await Say(chat, ana, "Can I pause my account for a month?");
        await Choose(chat, ana, "ask-team");
        await Choose(chat, ana, "share");
        var third = (await Handoffs(chat)).Last();
        var c3 = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{third.Id}/claim", "support", new BotHandoffAction(third.Revision));
        var takeover = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{third.Id}/claim", "admin", new BotHandoffAction(Rev(c3.Body)));
        check("D510 an Admin can take over a claim", takeover.Status == HttpStatusCode.OK && takeover.Body.GetProperty("mine").GetBoolean());
        // PR 785 review: when staff close it, the waiting card closes too, so Cancel my request can't be chosen afterwards.
        Guid waitingCard;
        await using (var db = new SwoovrDbContext(options))
            waitingCard = (await db.BotCards.SingleAsync(c => c.ConversationId == chat && c.NodeId == BotCopy.PendingNodeId && c.SupersededAt == null && c.ChosenAt == null)).MessageId;
        var staffResolved = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{third.Id}/resolve", "admin", new BotHandoffAction(Rev(takeover.Body)));
        await using (var db = new SwoovrDbContext(options))
            check("PR 785 resolving closes the open waiting card", staffResolved.Status == HttpStatusCode.OK
                && BotCardPolicy.CanChoose(await db.BotCards.SingleAsync(c => c.MessageId == waitingCard), "cancel-request") == BotChoiceRefusal.Stale);
        // Another open question, for the block below.
        await Say(chat, ana, "Can I pause my account for two months?");
        await Choose(chat, ana, "ask-team");
        await Choose(chat, ana, "share");
        // PR 785 review: a staff reply (no actor) still honours the member's mode mutes: with every mode connecting them to the
        // bot muted, it is not pushed, as the bot's own messages aren't. The reply doesn't resolve, so the block below still has it open.
        var fourth = (await Handoffs(chat)).Last();
        await using (var db = new SwoovrDbContext(options))
        {
            db.NotificationModeMutes.Add(new NotificationModeMute { AccountId = ana.Id, ModeId = ConnectionModeIds.Dating });
            await db.Notifications.Where(n => n.AccountId == ana.Id && n.ReadAt == null).ExecuteUpdateAsync(u => u.SetProperty(n => n.ReadAt, now));
            await db.SaveChangesAsync();
        }
        var c4 = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{fourth.Id}/claim", "admin", new BotHandoffAction(fourth.Revision));
        var mutedReply = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{fourth.Id}/reply", "admin", new BotHandoffReply("A fictional muted reply.", Rev(c4.Body)));
        await using (var db = new SwoovrDbContext(options))
        {
            var pushes = await db.NotificationDeliveries.Where(d => d.Channel == "push" && db.Notifications.Any(n => n.Id == d.NotificationId && n.AccountId == ana.Id && n.Kind == NotificationKind.Message
                && n.SubjectId == chat && n.ActorAccountId == null && n.ReadAt == null)).Select(d => d.Status).ToListAsync();
            check("PR 785 a staff reply respects the member's mode mutes (not pushed)", mutedReply.Status == HttpStatusCode.OK && pushes.Count > 0 && pushes.All(p => p == NotificationPolicy.Off));
            await db.NotificationModeMutes.Where(m => m.AccountId == ana.Id).ExecuteDeleteAsync();
        }

        // Without a question there's nothing to share.
        var benChat = await Connect(ben);
        await using (var db = new SwoovrDbContext(options))
        {
            var fallbackCardId = Guid.NewGuid();
            var latest = await Latest(db, benChat);
            db.Messages.Add(new Message { Id = fallbackCardId, ConversationId = benChat, SenderAccountId = guide.Id, Kind = MessageKind.BotCard, Body = "Escalation", SentAt = latest });
            var flow = await BotFlowStore.CurrentAsync(db, guide.Id, ConnectionModeIds.Dating, default);
            db.BotCards.Add(new BotCard { MessageId = fallbackCardId, ConversationId = benChat, FlowVersionId = flow!.VersionId, NodeId = "escalation", Prompt = "Share it?", CreatedAt = latest,
                Options = BotCardPolicy.Write([new("share", "Yes, pass it on", BotCardAction.HandoffAccept), new("decline", "No thanks", BotCardAction.HandoffDecline)]) });
            var state = await db.BotConversationStates.SingleAsync(s => s.ConversationId == benChat);
            (state.NodeId, state.FlowVersionId) = ("escalation", flow.VersionId);
            await db.SaveChangesAsync();
        }
        await Choose(benChat, ben, "share");
        check("D510 without a question the bot asks for one first", (await Handoffs(benChat)).Count == 0 && (await Last(benChat)).Body == BotCopy.HandoffNeedsQuestion);

        // PR 787 review (P1): a legal hold captures the member's handoffs (question, consent, assignment, resolution) before deletion.
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
            var hold = new LegalHold { Id = Guid.NewGuid(), Status = LegalHoldStatus.Active, Reason = "Fictional handoff hold", PlacedBy = staffAdmin.Id, PlacedByRole = AccountRole.Legal,
                PlacedAt = now.AddDays(-1), ReviewDue = now.AddDays(1), RelatedAccountIds = [ana.Id], RetentionCaseIds = [] };
            db.LegalHolds.Add(hold);
            db.LegalHoldScopes.Add(new() { HoldId = hold.Id, Kind = HoldScopeKind.Account, TargetId = ana.Id });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<Swoovr.Api.Evidence.EvidencePreservation>().CaptureAsync(hold, staffAdmin.Id, now, default);
            check("PR 787 a hold captures the member's handoffs and bot cards", await db.EvidenceItems.CountAsync(e => e.HoldId == hold.Id && e.Kind == "bot-handoff" && e.AccountId == ana.Id)
                == await db.BotHandoffs.CountAsync(h => h.MemberAccountId == ana.Id));
            await db.LegalHoldScopes.Where(x => x.HoldId == hold.Id).ExecuteDeleteAsync();
            await db.LegalHolds.Where(x => x.Id == hold.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, LegalHoldStatus.Released));
        }

        // PR 785/787 review: the team reply's notification shows as the Swoovr team, and only while the member can still reach the bot.
        await using (var db = new SwoovrDbContext(options))
            check("PR 787 the team reply shows in the centre as the Swoovr team", (await Swoovr.Api.Notifications.NotificationEndpoints.CentreAsync(db, ana.Id, false, DateTimeOffset.UtcNow, default))
                .Items.Any(i => i.Kind == "message" && i.Title.Contains(BotHandoffPolicy.TeamName)));
        // A block cancels the open handoff when the queue is read.
        await using (var db = new SwoovrDbContext(options))
        {
            db.Blocks.Add(new Block { BlockerAccountId = ana.Id, BlockedAccountId = guide.Id, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        await using (var db = new SwoovrDbContext(options))
            check("PR 787 after a block the team reply leaves the centre", !(await Swoovr.Api.Notifications.NotificationEndpoints.CentreAsync(db, ana.Id, false, DateTimeOffset.UtcNow, default))
                .Items.Any(i => i.Title.Contains(BotHandoffPolicy.TeamName)));
        await Send(HttpMethod.Get, "/api/admin/bot-handoffs", "support");
        check("D510 a block cancels the open handoff", (await Handoffs(chat)).Last() is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelClosed });

        // Retention: the question goes 90 days after closing; the row stays.
        await using (var db = new SwoovrDbContext(options))
            await db.BotHandoffs.Where(x => x.Id == handoff.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now.AddDays(-91)));
        await using (var scope = host.App.Services.CreateAsyncScope())
            check("D510 retention runs", await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default));
        var erased = (await Handoffs(chat)).Single(x => x.Id == handoff.Id);
        check("D511 the question is erased 90 days after closing; the row stays", erased is { Question: null, QuestionErasedAt: not null, Status: BotHandoffStatus.Resolved });
        check("D511 newer closed questions are kept", (await Handoffs(chat)).Where(x => x.Id != handoff.Id).All(x => x.Question is not null));
    }

    private static ClaimsPrincipal User(Account a, DateTimeOffset signedIn, string scheme, bool staff = true) => new(new ClaimsIdentity(
        new[] { new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email", a.Email!), new Claim("email_verified", "true"), new Claim("auth_time", signedIn.AddMinutes(-5).ToUnixTimeSeconds().ToString()),
            new Claim("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"), new Claim("azp", staff ? "swoovr-admin-web" : "swoovr-web"), new Claim("sid", "handoff-" + a.Id) }
        .Concat(staff ? [new Claim("amr", "otp")] : []), scheme));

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
                ["Evidence:Keys:1"] = Convert.ToBase64String(Enumerable.Repeat((byte)42, 32).ToArray()) });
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
            builder.Services.AddSingleton<MessagesConnections>();
            builder.Services.AddSingleton<BotTurnSignal>();
            builder.Services.AddSignalR();
            builder.Services.AddSingleton(principals);
            builder.Services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, FixtureAuthentication>(Scheme, null);
            builder.Services.AddAuthorization();
            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseMiddleware<MemberMutationAuthority>();
            app.UseMiddleware<MfaPrivilegedMiddleware>();
            BotHandoffEndpoints.Map(app);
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
            Task.FromResult(Request.Headers["X-Bot-Handoff-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }
}
