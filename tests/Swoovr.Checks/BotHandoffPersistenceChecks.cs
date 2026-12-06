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
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D510 (#768) on real PostgreSQL, with the staff routes in an in-process host (only token validation is replaced).
///
/// The member:
/// - unanswered text becomes the question a handoff would share; declining shares nothing;
/// - "yes, pass it on" creates one handoff holding that one question only, audited without its text;
/// - more unanswered text while it waits gets one line (D541: the waiting card is posted once per request), never a second handoff;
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
        Account ana = A(AccountRealm.Members), ben = A(AccountRealm.Members), cara = A(AccountRealm.Members), dan = A(AccountRealm.Members), eve = A(AccountRealm.Members), guide = A(AccountRealm.Members, bot: true);
        guide.Subject = BotProfiles.Subject(guide.Id);
        Account support = A(AccountRealm.Staff), support2 = A(AccountRealm.Staff), staffAdmin = A(AccountRealm.Staff), business = A(AccountRealm.Staff), legal = A(AccountRealm.Staff);
        const string welcome = "Hey! I'm Swoovr's fictional dating companion.";
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.AddRange(ana, ben, cara, dan, eve, guide, support, support2, staffAdmin, business, legal);
            foreach (var a in new[] { ana, ben, cara, dan, eve, guide })
            {
                var bot = a == guide;
                db.MemberProfiles.Add(new MemberProfile { AccountId = a.Id, PublicId = Guid.NewGuid(), Bot = bot, BotWelcome = bot ? welcome : null, DisplayName = bot ? "Fictional Guide" : "Fictional Member",
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1), OnboardingCompletedAt = now });
                if (!bot) db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = a.Email!, AccountId = a.Id, CreatedAt = now, ActivatedAt = now });
            }
            db.RoleGrants.AddRange(new RoleGrant { Id = Guid.NewGuid(), AccountId = support.Id, Role = AccountRole.Support, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = support2.Id, Role = AccountRole.Support, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = staffAdmin.Id, Role = AccountRole.Admin, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = business.Id, Role = AccountRole.Business, GrantedAt = now },
                new RoleGrant { Id = Guid.NewGuid(), AccountId = legal.Id, Role = AccountRole.Legal, GrantedAt = now });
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
        // D527 (#860): the last part runs with the conversation switch on (the responder reads it from the host's configuration).
        var conversationConfig = new ConfigurationBuilder().AddInMemoryCollection([new("Bots:Handoff:Enabled", "true"), new(StructuredFlowProvider.ConversationSwitch, "true")]).Build();
        var conversationHost = new ServiceCollection().AddSingleton<IConfiguration>(conversationConfig).BuildServiceProvider();
        var conversationOn = false;
        // D556 (#893): the photos part runs with Bots:Handoff:Photos:Enabled on as well.
        var photosConfig = new ConfigurationBuilder().AddInMemoryCollection([new("Bots:Handoff:Enabled", "true"), new(StructuredFlowProvider.ConversationSwitch, "true"),
            new(StructuredFlowProvider.PhotosSwitch, "true")]).Build();
        var photosHost = new ServiceCollection().AddSingleton<IConfiguration>(photosConfig).BuildServiceProvider();
        var photosOn = false;
        async Task Answer(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            var (services, settings) = photosOn ? ((IServiceProvider)photosHost, (IConfiguration)photosConfig)
                : conversationOn ? ((IServiceProvider)conversationHost, (IConfiguration)conversationConfig) : (none, config);
            await new BotResponder(db, services, new BotProviderRouter([new StructuredFlowProvider(db, settings)], settings), TimeProvider.System, NullLogger<BotResponder>.Instance)
                .AnswerAsync(conversation, default);
        }
        async Task<DateTimeOffset> Latest(SwoovrDbContext db, Guid conversation) => (await db.Messages.Where(m => m.ConversationId == conversation).MaxAsync(m => m.SentAt)).AddMilliseconds(1);
        // Sending exactly as the text route records it: the message, its turn and (D527) its binding to an open request, in one save.
        async Task<Message> Queue(Guid conversation, Account member, string text)
        {
            await using var db = new SwoovrDbContext(options);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = member.Id, Kind = MessageKind.Text, Body = text, SentAt = await Latest(db, conversation) };
            db.Messages.Add(message);
            await BotTurns.EnqueueAsync(db, message, member.Id, guide.Id, message.SentAt, default, conversation: conversationOn);
            await db.SaveChangesAsync();
            return message;
        }
        async Task<Message> Say(Guid conversation, Account member, string text)
        {
            var message = await Queue(conversation, member, text);
            await Answer(conversation);
            return message;
        }
        // Choosing an option exactly as the select route records it (the route itself is checked in BotCardPersistenceChecks).
        async Task Choose(Guid conversation, Account member, string option, bool answer = true)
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
            if (answer) await Answer(conversation);
        }
        async Task<BotCard> Card(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.BotCards.Where(c => c.ConversationId == conversation).OrderByDescending(c => c.CreatedAt).FirstAsync(); }
        async Task<List<BotHandoff>> Handoffs(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.BotHandoffs.Where(h => h.ConversationId == conversation).OrderBy(h => h.CreatedAt).ToListAsync(); }
        async Task<Message> Last(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.Messages.Where(m => m.ConversationId == conversation).OrderByDescending(m => m.SentAt).ThenByDescending(m => m.Id).FirstAsync(); }
        // D541 (#893): the waiting cards posted in a chat since a request was made, and how many of them are still open.
        async Task<(int Posted, int Open)> WaitingCards(Guid conversation, BotHandoff since)
        {
            await using var db = new SwoovrDbContext(options);
            var cards = await db.BotCards.Where(c => c.ConversationId == conversation && c.NodeId == BotCopy.PendingNodeId && c.CreatedAt >= since.CreatedAt).ToListAsync();
            return (cards.Count, cards.Count(c => c.SupersededAt == null && c.ChosenAt == null));
        }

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
        check("D510 more unanswered text while it waits never makes a second handoff", (await Card(chat)).NodeId == BotCopy.PendingNodeId
            && (await Handoffs(chat)) is [{ Question: var q }] && q == question.Body);
        check("D541 it gets one line, not the waiting card again, and the card already in the chat stays open",
            (await Last(chat)) is { Kind: MessageKind.Text, Body: BotCopy.HandoffStillOpen } && await WaitingCards(chat, handoff) == (1, 1));
        // PR 785 review: a photo while the question waits never brings back the offer (or a false "nothing has been shared").
        await using (var db = new SwoovrDbContext(options))
        {
            var photo = new Message { Id = Guid.NewGuid(), ConversationId = chat, SenderAccountId = ana.Id, Kind = MessageKind.Photo, Body = "", SentAt = await Latest(db, chat) };
            db.Messages.Add(photo);
            await BotTurns.EnqueueAsync(db, photo, ana.Id, guide.Id, photo.SentAt, default);
            await db.SaveChangesAsync();
        }
        await Answer(chat);
        check("PR 785 a photo while waiting never brings back the offer", (await Card(chat)).NodeId == BotCopy.PendingNodeId && (await Handoffs(chat)).Count(h => h.Status == BotHandoffStatus.Pending) == 1);
        check("D541 nor the waiting card again", (await Last(chat)).Kind == MessageKind.Text && await WaitingCards(chat, handoff) == (1, 1));
        await Say(chat, ana, "No");
        check("PR 785 'No' while waiting never says nothing was shared", (await Last(chat)).Body != BotCopy.HandoffDeclined && (await Handoffs(chat)).Count(h => h.Status == BotHandoffStatus.Pending) == 1);
        await Say(chat, ana, "icebreakers");
        check("D510 the flow still answers while a question waits", (await Card(chat)).NodeId == "icebreakers");

        // Staff routes.
        await using var host = await Host.StartAsync(options, keycloak, new Dictionary<string, ClaimsPrincipal>
        {
            ["ana"] = User(ana, now, Scheme, staff: false), ["cara"] = User(cara, now, Scheme, staff: false), ["support"] = User(support, now, Scheme), ["support2"] = User(support2, now, Scheme), ["admin"] = User(staffAdmin, now, Scheme), ["business"] = User(business, now, Scheme), ["legal"] = User(legal, now, Scheme),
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
        // D555 (#893, Q224.3 A): quick links. The member owns support request 7001 (created through Swoovr); 7002 is someone else's.
        await using (var db = new SwoovrDbContext(options))
        {
            db.Set<TicketingOperation>().AddRange(
                new TicketingOperation { Id = Guid.NewGuid(), AccountId = ana.Id, Kind = "create-ticket", RequestDigest = "fictional", State = TicketingOperationState.Applied, ProviderTicketId = 7001, CreatedAt = now, UpdatedAt = now },
                new TicketingOperation { Id = Guid.NewGuid(), AccountId = support.Id, Kind = "create-ticket", RequestDigest = "fictional", State = TicketingOperationState.Applied, ProviderTicketId = 7002, CreatedAt = now, UpdatedAt = now });
            // PR 925 review: 7003 is ana's older request, known only from the durable helpdesk ledger (its operation marker was purged
            // after 90 days, D333); 7004 was hers but is disposed; 7005 is another customer's.
            db.Set<TicketingIdentity>().AddRange(new TicketingIdentity { AccountId = ana.Id, ProviderUserId = 501, State = TicketingOperationState.Applied, CreatedAt = now, UpdatedAt = now },
                new TicketingIdentity { AccountId = ben.Id, ProviderUserId = 502, State = TicketingOperationState.Applied, CreatedAt = now, UpdatedAt = now });
            HelpdeskTicketRetention Ledger(long ticket, long customer, HelpdeskRetentionState state) => new() { ProviderTicketId = ticket, ProviderCustomerId = customer, GroupId = 1,
                Category = HelpdeskRetentionCategory.General, State = state, FirstSeenAt = now.AddDays(-120), LastReviewedAt = now };
            db.Set<HelpdeskTicketRetention>().AddRange(Ledger(7003, 501, HelpdeskRetentionState.Open), Ledger(7004, 501, HelpdeskRetentionState.Disposed), Ledger(7005, 502, HelpdeskRetentionState.Open));
            await db.SaveChangesAsync();
        }
        var offered = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}/links", "support");
        check("D555 the links offered are the fixed pages and only the member's own support requests", offered.Status == HttpStatusCode.OK
            && offered.Body.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).ToList() is var keys
            && keys.Take(StaffQuickLinks.Fixed.Count).SequenceEqual(StaffQuickLinks.Fixed) && keys.Contains("support-case:7001") && !keys.Contains("support-case:7002"));
        check("PR 925 an older request known only from the helpdesk ledger is still offered; a disposed one and another customer's never are",
            offered.Body.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).ToList() is var ledgerKeys && ledgerKeys.Contains("support-case:7003")
            && !ledgerKeys.Contains("support-case:7004") && !ledgerKeys.Contains("support-case:7005"));
        await using (var db = new SwoovrDbContext(options))
            check("PR 925 sending links to it is allowed; to a disposed or someone else's one is not", await BotHandoffEndpoints.LinksAllowedAsync(db, ana.Id, ["support-case:7003", "safety"], default)
                && !await BotHandoffEndpoints.LinksAllowedAsync(db, ana.Id, ["support-case:7004"], default) && !await BotHandoffEndpoints.LinksAllowedAsync(db, ana.Id, ["support-case:7005"], default)
                && !await BotHandoffEndpoints.LinksAllowedAsync(db, ana.Id, ["support-case:7001", "support-case:7002"], default));
        check("D555 a stale sign-in can't list links", (await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}/links", "support-stale")).Status == HttpStatusCode.Forbidden);
        check("D555 members can't list links", (await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}/links", "ana")).Status == HttpStatusCode.Forbidden);
        // D556 (#893, Q224.1 A): a member's photo in the request opens for staff only through the request, once screened, as a
        // recorded sensitive view; a blocked one (withheld) and a photo the thread doesn't name never open.
        MediaItem HandoffPhoto(MediaStatus status, string key) => new()
        {
            Id = Guid.NewGuid(), AccountId = ana.Id, Status = status, Purpose = HandoffPhotoPolicy.Purpose, CreatedAt = now, Sha256 = [1], UploadSha256 = [1],
            ContentType = "image/jpeg", Width = 400, Height = 300, Bytes = 1, ScreenedAt = now, ObjectKey = key,
        };
        var (readyPhoto, withheldPhoto, strayPhoto) = (HandoffPhoto(MediaStatus.Passed, ""), HandoffPhoto(MediaStatus.Blocked, ""), HandoffPhoto(MediaStatus.Passed, ""));
        readyPhoto.ObjectKey = MediaKeys.HandoffPhoto(readyPhoto.Id); withheldPhoto.ObjectKey = MediaKeys.Evidence(withheldPhoto.Id); strayPhoto.ObjectKey = MediaKeys.HandoffPhoto(strayPhoto.Id);
        await using (var db = new SwoovrDbContext(options))
        {
            db.MediaItems.AddRange(readyPhoto, withheldPhoto, strayPhoto);
            foreach (var (item, at) in new[] { (readyPhoto, now.AddHours(-2)), (withheldPhoto, now.AddHours(-2).AddSeconds(1)), (strayPhoto, now.AddHours(-2).AddSeconds(2)) })
            {
                var sent = new Message { Id = Guid.NewGuid(), ConversationId = chat, SenderAccountId = ana.Id, Kind = MessageKind.Photo, Body = "", SentAt = at, MediaId = item.Id };
                db.Messages.Add(sent);
                if (item != strayPhoto) db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = handoff.Id, MessageId = sent.Id, Text = "", SentAt = at, MediaId = item.Id });
            }
            await db.SaveChangesAsync();
        }
        string PhotoPath(Guid media) => $"/api/admin/bot-handoffs/{handoff.Id}/photos/{media}/view";
        var withPhotos = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}", "support");
        var photoLines = withPhotos.Body.GetProperty("thread").EnumerateArray().Where(t => t.TryGetProperty("photoId", out var p) && p.ValueKind == JsonValueKind.String).ToList();
        check("D556 staff read each photo's state in the thread, never a link", photoLines.Count == 2 && photoLines[0].GetProperty("photoState").GetString() == "ready"
            && photoLines[1].GetProperty("photoState").GetString() == "withheld" && !withPhotos.Raw.Contains("api/media/"));
        // PR 926 review: a photo finishing screening changes neither the revision nor the count, so the stamp carries photo states.
        var stampReady = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}/stamp", "support");
        await using (var db = new SwoovrDbContext(options))
            await db.MediaItems.Where(i => i.Id == readyPhoto.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Pending));
        var stampChecking = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{handoff.Id}/stamp", "support");
        await using (var db = new SwoovrDbContext(options))
            await db.MediaItems.Where(i => i.Id == readyPhoto.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Passed));
        check("PR 926 the stamp changes when a photo finishes screening, with the same revision and count (states only)",
            stampReady.Body.GetProperty("photos").GetString() == "ready,withheld" && stampChecking.Body.GetProperty("photos").GetString() == "checking,withheld"
            && stampReady.Body.GetProperty("revision").GetInt64() == stampChecking.Body.GetProperty("revision").GetInt64()
            && stampReady.Body.GetProperty("messages").GetInt32() == stampChecking.Body.GetProperty("messages").GetInt32()
            && !stampReady.Raw.Contains(readyPhoto.Id.ToString()) && !stampReady.Raw.Contains(readyPhoto.Id.ToString("N")));
        check("D556 a stale sign-in can't open a photo", (await Send(HttpMethod.Post, PhotoPath(readyPhoto.Id), "support-stale")).Status == HttpStatusCode.Forbidden);
        check("D556 members can't open one", (await Send(HttpMethod.Post, PhotoPath(readyPhoto.Id), "ana")).Status == HttpStatusCode.Forbidden);
        check("D556 a blocked photo is withheld (no view)", (await Send(HttpMethod.Post, PhotoPath(withheldPhoto.Id), "support")).Status == HttpStatusCode.NotFound);
        check("D556 a photo the request doesn't name never opens through it", (await Send(HttpMethod.Post, PhotoPath(strayPhoto.Id), "support")).Status == HttpStatusCode.NotFound);
        var opened = await Send(HttpMethod.Post, PhotoPath(readyPhoto.Id), "support");
        check("D556 a screened photo opens on a short-lived handoff link (PR 926 review: its own variant, not a case link)", opened.Status == HttpStatusCode.OK
            && opened.Body.GetProperty("link").GetString() is { } openedLink && openedLink.StartsWith("api/media/", StringComparison.Ordinal) && openedLink.Contains($"{readyPhoto.Id:N}.handoff."));
        await using (var db = new SwoovrDbContext(options))
            check("D556 each view is recorded with the request, and audited", await db.MediaReviewViews.AnyAsync(v => v.MediaId == readyPhoto.Id && v.ActorAccountId == support.Id && v.Purpose == $"bot-handoff {handoff.Id:N}")
                && await db.AuditEntries.AnyAsync(a => a.Action == "media.viewed" && a.TargetId == readyPhoto.Id.ToString() && a.Detail == "bot-handoff" && a.ActorAccountId == support.Id)
                && !await db.MediaReviewViews.AnyAsync(v => v.MediaId == withheldPhoto.Id || v.MediaId == strayPhoto.Id));
        // PR 926 review: the link is checked again at delivery (the Admin /media proxy): Support or Admin who opened this photo from
        // this request, signed in recently, with no conflict; never another role, never without that recorded view, and a handoff
        // link never opens ordinary case evidence (nor does a case link open a handoff photo, MediaPipeline.ServeAsync).
        var principals = host.App.Services.GetRequiredService<IReadOnlyDictionary<string, ClaimsPrincipal>>();
        async Task<bool> Delivered(Guid media, Guid owner, string variant, string who)
        {
            await using var deliverScope = host.App.Services.CreateAsyncScope();
            return await Swoovr.Api.Media.MfaEvidenceAccess.CheckAsync(media, owner, variant, principals[who], deliverScope.ServiceProvider.GetRequiredService<AccountResolver>(), DateTimeOffset.UtcNow, default) is null;
        }
        var reportImage = new MediaItem { Id = Guid.NewGuid(), AccountId = ana.Id, Status = MediaStatus.Passed, Purpose = ReportEvidencePolicy.Purpose, CreatedAt = now, Sha256 = [3], UploadSha256 = [3],
            ContentType = "image/jpeg", Width = 400, Height = 300, Bytes = 1, ScreenedAt = now };
        reportImage.ObjectKey = MediaKeys.ReportEvidence(reportImage.Id);
        await using (var db = new SwoovrDbContext(options))
        {
            db.MediaItems.Add(reportImage);
            foreach (var actor in new[] { business.Id, legal.Id, support.Id })
                db.MediaReviewViews.Add(new MediaReviewView { MediaId = readyPhoto.Id, ActorAccountId = actor, Purpose = $"bot-handoff {handoff.Id:N}", At = DateTimeOffset.UtcNow });
            db.MediaReviewViews.Add(new MediaReviewView { MediaId = readyPhoto.Id, ActorAccountId = support2.Id, Purpose = "case-review", At = DateTimeOffset.UtcNow });
            db.MediaReviewViews.Add(new MediaReviewView { MediaId = reportImage.Id, ActorAccountId = support.Id, Purpose = $"bot-handoff {handoff.Id:N}", At = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        check("PR 926 Support who opened the photo from this request can load it", await Delivered(readyPhoto.Id, ana.Id, "handoff", "support"));
        check("PR 926 Business and Legal can't, even with a recorded view", !await Delivered(readyPhoto.Id, ana.Id, "handoff", "business") && !await Delivered(readyPhoto.Id, ana.Id, "handoff", "legal"));
        check("PR 926 Support without a view from this request can't (another purpose doesn't count)", !await Delivered(readyPhoto.Id, ana.Id, "handoff", "support2"));
        check("PR 926 a stale sign-in can't load it", !await Delivered(readyPhoto.Id, ana.Id, "handoff", "support-stale"));
        check("PR 926 a handoff link names this request's photo only: not one the thread doesn't name", !await Delivered(strayPhoto.Id, ana.Id, "handoff", "support"));
        check("PR 926 Support still can't load ordinary case evidence, on a case link or a handoff link", !await Delivered(reportImage.Id, ana.Id, "case", "support")
            && !await Delivered(reportImage.Id, ana.Id, "handoff", "support"));
        check("D556 the sender sees the photo's state, never a link", await Task.Run(async () =>
        {
            await using var db = new SwoovrDbContext(options);
            var sent = await db.Messages.SingleAsync(m => m.MediaId == readyPhoto.Id);
            await using var linkScope = host.App.Services.CreateAsyncScope();
            var mediaLinks = linkScope.ServiceProvider.GetRequiredService<Swoovr.Api.Media.MediaLinks>();
            return mediaLinks.For(readyPhoto.Id, "member", now) is not null
                && MessagingEndpoints.View(sent, ana.Id, now, readyPhoto, mediaLinks) is { Photo: null, PhotoState: "team-sent" } && MessagingEndpoints.View(sent, guide.Id, now, readyPhoto, mediaLinks) is { Photo: null };
        }));
        var urlLink = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply("See this", revision, Links: ["https://example.com"]));
        var otherCase = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply("See this", revision, Links: ["support-case:7002"]));
        var tooMany = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply("See this", revision, Links: ["safety", "terms", "privacy", "report"]));
        await using (var db = new SwoovrDbContext(options))
            check("D555 a URL, someone else's support request or four links are refused, and nothing is written", urlLink.Raw.Contains(BotHandoffCodes.InvalidLinks)
                && otherCase.Raw.Contains(BotHandoffCodes.InvalidLinks) && tooMany.Raw.Contains(BotHandoffCodes.InvalidLinks)
                && !await db.Messages.AnyAsync(m => m.ConversationId == chat && m.Kind == MessageKind.StaffReply));
        const string replyText = "Hi! Usernames can't be changed yet, but you can edit your display name in Me → Profile.";
        var replied = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/reply", "support", new BotHandoffReply(replyText, revision, Resolve: true,
            Links: ["support-case:7001", "safety", "support-new"]));
        check("D510 the assignee replies and resolves", replied.Status == HttpStatusCode.OK && replied.Body.GetProperty("status").GetString() == "resolved");
        var reply = await Last(chat);
        check("D510 the reply is a staffReply in the chat, from the bot's side, never a bot text message", reply is { Kind: MessageKind.StaffReply, Body: replyText } && reply.SenderAccountId == guide.Id
            && MessagingEndpoints.View(reply, ana.Id, now) is { Kind: "staffReply", Mine: false, Text: replyText });
        check("D555 the reply carries its links, in order, for the member's chat", reply.Links == "support-case:7001 safety support-new"
            && MessagingEndpoints.View(reply, ana.Id, now).Links is ["support-case:7001", "safety", "support-new"]);
        await using (var db = new SwoovrDbContext(options))
        {
            check("PR 787 a staff reply resets the member's unanswered run", await MessagingEndpoints.UnansweredCountAsync(db, chat, ana.Id, guide.Id, 10, default) == 0);
            check("PR 787 the reply's notification has no actor, so it reads as the Swoovr team", !await db.Notifications.AnyAsync(n => n.AccountId == ana.Id && n.Kind == NotificationKind.Message && n.ActorAccountId == guide.Id && n.CreatedAt >= reply.SentAt));
            check("D510 resolving clears the chat's waiting state", (await db.BotConversationStates.SingleAsync(s => s.ConversationId == chat)).HandoffId is null);
            check("D510 the audit names the staff member, never the reply", await db.AuditEntries.AnyAsync(a => a.Action == "bot.handoff-replied" && a.ActorAccountId == support.Id)
                && !await db.AuditEntries.AnyAsync(a => a.Detail != null && a.Detail.Contains("Usernames")));
            check("D555 the audit names the link keys and the thread copy keeps them", await db.AuditEntries.AnyAsync(a => a.Action == "bot.handoff-replied" && a.Detail == "resolved links=support-case:7001,safety,support-new")
                && (await db.BotHandoffMessages.SingleAsync(m => m.MessageId == reply.Id)).Links == reply.Links);
        }
        check("D510 a resolved handoff can't be changed", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{handoff.Id}/cancel", "admin", new BotHandoffAction(Rev(replied.Body)))).Raw.Contains(BotHandoffCodes.Closed));

        // The member cancels a second question.
        await Say(chat, ana, "Can someone check my verification status?");
        await Choose(chat, ana, "ask-team");
        await Choose(chat, ana, "share");
        await Say(chat, ana, "2");
        check("D510 the member cancels a waiting question (typing 2 picks Close request on the waiting card)", (await Handoffs(chat)).Last() is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelMember }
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

        // D511 (#769): counts, written with each turn and staff action; no text, no members.
        await using (var db = new SwoovrDbContext(options))
        {
            var counts = await db.BotInsightDays.Where(d => d.BotAccountId == guide.Id).GroupBy(d => d.Metric).ToDictionaryAsync(g => g.Key, g => g.Sum(d => d.Count));
            check("D511 each unanswered question is counted once (six in this chat)", counts.GetValueOrDefault(BotMetrics.Fallback) == 6);
            check("D511 offers, declines, acceptances, cancellations (member and closed chat, PR 812) and resolutions are counted", counts.GetValueOrDefault(BotMetrics.HandoffOffered) == 5
                && counts.GetValueOrDefault(BotMetrics.HandoffDeclined) == 1 && counts.GetValueOrDefault(BotMetrics.HandoffAccepted) == 4
                && counts.GetValueOrDefault(BotMetrics.HandoffCancelled) == 2 && counts.GetValueOrDefault(BotMetrics.HandoffResolved) == 2);
            check("D511 a topic reached is counted", await db.BotInsightDays.AnyAsync(d => d.Metric == BotMetrics.Topic && d.Topic == "icebreakers" && d.Count == 1));
            check("D511 counts never hold a member or text", typeof(BotInsightDay).GetProperties().All(p => p.Name is not ("MemberAccountId" or "Question" or "Body" or "Text")));
            var before = await db.BotInsightDays.SumAsync(d => d.Count);
            await Answer(chat);
            check("D511 answering again counts nothing", await db.BotInsightDays.SumAsync(d => d.Count) == before);
        }
        check("PR 812 the insights say whether rows were cut (not here)", (await Send(HttpMethod.Get, "/api/admin/bot-insights", "admin")).Body.GetProperty("truncated").GetBoolean() == false);
        check("D511 Support can't read insights", (await Send(HttpMethod.Get, "/api/admin/bot-insights", "support")).Status == HttpStatusCode.Forbidden);
        var insights = await Send(HttpMethod.Get, "/api/admin/bot-insights?days=7", "admin");
        check("D511 an Admin reads the counts, small ones suppressed, with no text", insights.Status == HttpStatusCode.OK
            && insights.Body.GetProperty("totals").GetProperty(BotMetrics.HandoffDeclined).ValueKind == JsonValueKind.Null
            && insights.Body.GetProperty("totals").GetProperty(BotMetrics.Fallback).GetInt32() == 6
            && !insights.Raw.Contains("restaurant") && !insights.Raw.Contains(ana.Id.ToString()));
        // Issue 894: the summaries sum the whole period per bot, mode and topic, and suppress each sum the same way (D511).
        var botSummary = insights.Body.GetProperty("byBot").EnumerateArray().Single(g => g.GetProperty("key").GetString() == guide.Id.ToString()).GetProperty("counts");
        check("Issue 894 the per-bot summary sums the period and suppresses 1-4", botSummary.GetProperty(BotMetrics.Fallback).GetInt32() == 6
            && botSummary.GetProperty(BotMetrics.HandoffOffered).GetInt32() == 5 && botSummary.GetProperty(BotMetrics.HandoffDeclined).ValueKind == JsonValueKind.Null
            && botSummary.GetProperty(BotMetrics.HandoffResolved).ValueKind == JsonValueKind.Null);
        check("Issue 894 the per-mode summary has the bot's mode", insights.Body.GetProperty("byMode").EnumerateArray().Any(g => g.GetProperty("counts").GetProperty(BotMetrics.Fallback).ValueKind == JsonValueKind.Number));
        check("Issue 894 a topic reached once shows as fewer than 5 in the topic summary", insights.Body.GetProperty("byTopic").EnumerateArray()
            .Single(g => g.GetProperty("key").GetString() == "icebreakers").GetProperty("counts").GetProperty(BotMetrics.Topic).ValueKind == JsonValueKind.Null);

        // D511: a draft answer from a resolved question, marked for review, never published by itself.
        Guid resolvedId;
        await using (var db = new SwoovrDbContext(options))
        {
            resolvedId = Guid.NewGuid();
            db.BotHandoffs.Add(new BotHandoff { Id = resolvedId, ConversationId = benChat, BotAccountId = guide.Id, MemberAccountId = ben.Id, ModeId = ConnectionModeIds.Dating,
                Question = "Is there a dress code for speed dating nights?", Status = BotHandoffStatus.Resolved, CreatedAt = now, ClosedAt = now, Revision = 3 });
            await db.SaveChangesAsync();
        }
        check("D511 Support can't start a draft", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{resolvedId}/draft-improvement", "support")).Status == HttpStatusCode.Forbidden);
        var drafted = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{resolvedId}/draft-improvement", "admin");
        check("D511 an Admin starts a draft step from the question", drafted.Status == HttpStatusCode.OK);
        await using (var db = new SwoovrDbContext(options))
        {
            var draft = await db.BotFlowVersions.SingleAsync(v => v.Status == BotFlowStatus.Draft && v.Id == drafted.Body.GetProperty("draftVersionId").GetGuid());
            var graph = BotFlowGraph.Parse(draft.Graph)!;
            var step = graph.Node(drafted.Body.GetProperty("nodeId").GetString());
            check("D511 the step carries the review marker and points at the handoff", step is { Kind: BotNodeKind.Information } && step.Text.StartsWith(BotFlowGraph.ReviewMarker) && step.Text.Contains(resolvedId.ToString()));
            check("PR 812 the member's question is never copied into the draft", !draft.Graph.Contains("dress", StringComparison.OrdinalIgnoreCase));
            check("D511 it can't be published until a person edits it", graph.Validate().Any(e => e.Contains(BotFlowGraph.ReviewMarker)));
            check("D511 nothing was published", await db.BotFlowVersions.CountAsync(v => v.Status == BotFlowStatus.Published) == 4);
            check("D511 the audit holds ids only", await db.AuditEntries.AnyAsync(a => a.Action == "bot.flow-draft-from-handoff") && !await db.AuditEntries.AnyAsync(a => a.Detail != null && a.Detail.Contains("dress")));
        }
        var again = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{resolvedId}/draft-improvement", "admin");
        await using (var db = new SwoovrDbContext(options))
            check("D511 drafting the same question twice adds one step", again.Status == HttpStatusCode.OK
                && BotFlowGraph.Parse((await db.BotFlowVersions.SingleAsync(v => v.Status == BotFlowStatus.Draft)).Graph)!.Nodes.Count(n => n.Id.StartsWith(BotDraftScrub.Prefix)) == 1);
        var openId = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.BotHandoffs.Add(new BotHandoff { Id = openId, ConversationId = benChat, BotAccountId = guide.Id, MemberAccountId = ben.Id, ModeId = ConnectionModeIds.Dating,
                Question = "Fictional open question", Status = BotHandoffStatus.Pending, CreatedAt = now, Revision = 1 });
            await db.SaveChangesAsync();
        }
        check("D511 an open question can't start a draft", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{openId}/draft-improvement", "admin")).Status == HttpStatusCode.Conflict);
        await using (var db = new SwoovrDbContext(options)) await db.BotHandoffs.Where(x => x.Id == openId).ExecuteDeleteAsync();

        // PR 812 review: an unrewritten draft step copied from a question goes when the question is erased.
        await using (var db = new SwoovrDbContext(options))
            await db.BotHandoffs.Where(x => x.Id == resolvedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now.AddDays(-91)));
        await using (var scope = host.App.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default);
        await using (var db = new SwoovrDbContext(options))
            check("PR 812 the draft copy goes with the erased question", BotFlowGraph.Parse((await db.BotFlowVersions.SingleAsync(v => v.Status == BotFlowStatus.Draft)).Graph)!
                .Nodes.All(n => n.Id != BotDraftScrub.NodeId(resolvedId)) && (await db.BotHandoffs.SingleAsync(x => x.Id == resolvedId)).Question is null);

        // PR 812 review: a copy an interrupted erase missed is removed by the next run's sweep.
        Guid missedId = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.BotHandoffs.Add(new BotHandoff { Id = missedId, ConversationId = benChat, BotAccountId = guide.Id, MemberAccountId = ben.Id, ModeId = ConnectionModeIds.Dating,
                Question = "Fictional question about venues", Status = BotHandoffStatus.Resolved, CreatedAt = now, ClosedAt = now, Revision = 3 });
            await db.SaveChangesAsync();
        }
        check("PR 812 a second question can start a draft step", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{missedId}/draft-improvement", "admin")).Status == HttpStatusCode.OK);
        await using (var db = new SwoovrDbContext(options))
            await db.BotHandoffs.Where(x => x.Id == missedId).ExecuteUpdateAsync(u => u.SetProperty(x => x.Question, (string?)null).SetProperty(x => x.QuestionErasedAt, now));
        await using (var scope = host.App.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default);
        await using (var db = new SwoovrDbContext(options))
            check("PR 812 the next retention run removes a copy whose question is already gone", BotFlowGraph.Parse((await db.BotFlowVersions.SingleAsync(v => v.Status == BotFlowStatus.Draft)).Graph)!
                .Nodes.All(n => n.Id != BotDraftScrub.NodeId(missedId)));

        // D511: counts go after 13 months.
        await using (var db = new SwoovrDbContext(options))
        {
            db.BotInsightDays.Add(new BotInsightDay { Day = DateOnly.FromDateTime(now.AddDays(-400).UtcDateTime), BotAccountId = guide.Id, Metric = BotMetrics.Answered, Count = 9 });
            await db.SaveChangesAsync();
        }
        await using (var scope = host.App.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default);
        await using (var db = new SwoovrDbContext(options))
            check("D511 counts older than 13 months are deleted", !await db.BotInsightDays.AnyAsync(d => d.Count == 9) && await db.BotInsightDays.AnyAsync());

        // D527 (#860): with Bots:Handoff:Conversation:Enabled on, an open request is a conversation between the member and the team.
        conversationOn = true;
        var caraChat = await Connect(cara);
        async Task<List<BotHandoffMessage>> Thread(Guid handoffId) { await using var db = new SwoovrDbContext(options); return await db.BotHandoffMessages.Where(m => m.HandoffId == handoffId).OrderBy(m => m.SentAt).ToListAsync(); }
        async Task<bool> BotThreadHas(Guid message) { await using var db = new SwoovrDbContext(options); return await db.BotHandoffMessages.AnyAsync(m => m.MessageId == message); }
        async Task<bool> BotSaid(Guid conversation, string body) { await using var db = new SwoovrDbContext(options); return await db.Messages.AnyAsync(m => m.ConversationId == conversation && m.SenderAccountId == guide.Id && m.Body == body); }
        async Task<int> BotMessages(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.Messages.CountAsync(m => m.ConversationId == conversation && m.SenderAccountId == guide.Id); }
        var caraQuestion = await Say(caraChat, cara, "Can you recommend a florist in Glenelg?");
        await Choose(caraChat, cara, "ask-team");
        await using (var db = new SwoovrDbContext(options))
        {
            var lastTwo = await db.Messages.Where(m => m.ConversationId == caraChat && m.SenderAccountId == guide.Id).OrderByDescending(m => m.SentAt).Take(2).ToListAsync();
            check("D527 before consent the bot says that messages sent while the request is open go to the team too", lastTwo is [{ Kind: MessageKind.BotCard }, { Kind: MessageKind.Text } consent]
                && consent.Body == BotCopy.HandoffConversationConsent && (await Card(caraChat)).NodeId == "escalation");
        }
        await Choose(caraChat, cara, "share");
        var request = (await Handoffs(caraChat)).Single();
        check("D527 the waiting card says the chat is with the team, with only Close request", (await Card(caraChat)) is { NodeId: BotCopy.PendingNodeId } wc && wc.Prompt == BotCopy.HandoffConversationPrompt
            && BotCardPolicy.Read(wc.Options).Select(o => o.Label).SequenceEqual([BotCopy.CloseRequestLabel]) && request.Question == caraQuestion.Body);
        var quiet = await BotMessages(caraChat);
        var followUp = await Say(caraChat, cara, "I'm away from the 3rd to the 20th, if that helps.");
        check("D527 a follow-up joins the request and the bot stays quiet (no card per message)", await BotMessages(caraChat) == quiet && (await Last(caraChat)).Id == followUp.Id
            && (await Thread(request.Id)) is [{ FromTeam: false } f1] && f1.Text == followUp.Body && f1.MessageId == followUp.Id);
        check("D527 a follow-up doesn't move the revision, so staff never race the member", (await Handoffs(caraChat)).Single().Revision == request.Revision);
        await using (var db = new SwoovrDbContext(options))
            check("D527 the turn is done, recorded as to the team", await db.BotTurns.AnyAsync(t => t.TriggerMessageId == followUp.Id && t.Status == BotTurnStatus.Done && t.Outcome == BotOutcomes.ToTeam));
        await Say(caraChat, cara, "2");
        check("D527 typing a number is a message for the team, not a card pick", (await Thread(request.Id)).Count == 2 && (await Handoffs(caraChat)).Single().Status == BotHandoffStatus.Pending
            && await BotMessages(caraChat) == quiet);
        await using (var db = new SwoovrDbContext(options))
        {
            var photo = new Message { Id = Guid.NewGuid(), ConversationId = caraChat, SenderAccountId = cara.Id, Kind = MessageKind.Photo, Body = "", SentAt = await Latest(db, caraChat) };
            db.Messages.Add(photo);
            await BotTurns.EnqueueAsync(db, photo, cara.Id, guide.Id, photo.SentAt, default);
            await db.SaveChangesAsync();
        }
        await Answer(caraChat);
        check("D527 a photo isn't passed on; the bot says so in one line", (await Thread(request.Id)).Count == 2 && (await Last(caraChat)) is { Kind: MessageKind.Text, Body: BotCopy.HandoffMediaNotShared }
            && await BotMessages(caraChat) == quiet + 1);
        check("D541 the request's card isn't posted again; the one in the chat stays open with Close request", (await Card(caraChat)) is { NodeId: BotCopy.PendingNodeId, SupersededAt: null, ChosenAt: null }
            && await WaitingCards(caraChat, request) == (1, 1));
        await using (var db = new SwoovrDbContext(options))
        {
            var secondPhoto = new Message { Id = Guid.NewGuid(), ConversationId = caraChat, SenderAccountId = cara.Id, Kind = MessageKind.Photo, Body = "", SentAt = await Latest(db, caraChat) };
            db.Messages.Add(secondPhoto);
            await BotTurns.EnqueueAsync(db, secondPhoto, cara.Id, guide.Id, secondPhoto.SentAt, default);
            await db.SaveChangesAsync();
        }
        await Answer(caraChat);
        check("D541 a second photo gets the line again, still no second card", await BotMessages(caraChat) == quiet + 2 && (await Last(caraChat)).Body == BotCopy.HandoffMediaNotShared
            && await WaitingCards(caraChat, request) == (1, 1) && (await Thread(request.Id)).Count == 2);
        quiet = await BotMessages(caraChat);

        // Staff: the whole request in one read, a reply joins the thread, Release puts it back in the queue for someone else.
        var caraClaim = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/claim", "support", new BotHandoffAction(request.Revision));
        var caraRead = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{request.Id}", "support");
        check("D527 staff read the question and the follow-ups in order", caraRead.Status == HttpStatusCode.OK && caraRead.Body.GetProperty("conversation").GetBoolean()
            && caraRead.Body.GetProperty("thread").EnumerateArray().Select(t => t.GetProperty("text").GetString()).SequenceEqual([followUp.Body, "2"])
            && caraRead.Body.GetProperty("thread").EnumerateArray().All(t => !t.GetProperty("fromTeam").GetBoolean()));
        var stamp = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{request.Id}/stamp", "support");
        check("D527 the stamp has status, revision and count, never text", stamp.Status == HttpStatusCode.OK && stamp.Body.GetProperty("messages").GetInt32() == 2
            && stamp.Body.GetProperty("status").GetString() == "assigned" && stamp.Body.GetProperty("revision").GetInt64() == Rev(caraClaim.Body) && !stamp.Raw.Contains("florist") && !stamp.Raw.Contains("away"));
        check("D527 members can't read a stamp", (await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{request.Id}/stamp", "cara")).Status == HttpStatusCode.Forbidden);
        const string teamReply = "Thanks! You can turn off Appear in nearby searches while you're away.";
        var caraReply = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/reply", "support", new BotHandoffReply(teamReply, Rev(caraClaim.Body)));
        var thanks = await Say(caraChat, cara, "Perfect, and can I keep my chats?");
        check("D527 the team's reply and the member's answer join the thread in order", caraReply.Status == HttpStatusCode.OK
            && (await Thread(request.Id)).Select(m => (m.FromTeam, m.Text)).SequenceEqual([(false, followUp.Body), (false, "2"), (true, teamReply), (false, thanks.Body)])
            && await BotMessages(caraChat) == quiet + 1);
        check("D541 once claimed and answered, the member still has the one waiting card from the start, open", await WaitingCards(caraChat, request) == (1, 1));
        check("D527 another Support member can't release someone else's claim", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/release", "support2", new BotHandoffAction(Rev(caraReply.Body)))).Raw.Contains(BotHandoffCodes.NotAssignee));
        var released = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/release", "support", new BotHandoffAction(Rev(caraReply.Body)));
        check("D527 Release puts it back in the queue, unassigned, at a new revision", released.Status == HttpStatusCode.OK && released.Body.GetProperty("status").GetString() == "pending"
            && released.Body.GetProperty("assigneeId").ValueKind == JsonValueKind.Null && Rev(released.Body) == Rev(caraReply.Body) + 1);
        check("D527 a waiting item can't be released", (await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/release", "admin", new BotHandoffAction(Rev(released.Body)))).Raw.Contains(BotHandoffCodes.NotClaimed));
        var queue = await Send(HttpMethod.Get, "/api/admin/bot-handoffs", "support2");
        check("D527 it is Waiting in the queue again, still without text", queue.Body.EnumerateArray().Any(r => r.GetProperty("id").GetGuid() == request.Id && r.GetProperty("status").GetString() == "pending")
            && !queue.Raw.Contains("florist"));
        var second2 = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{request.Id}/claim", "support2", new BotHandoffAction(Rev(released.Body)));
        var handedOver = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{request.Id}", "support2");
        check("D527 whoever picks it up sees the whole history", second2.Status == HttpStatusCode.OK && handedOver.Body.GetProperty("thread").GetArrayLength() == 4
            && handedOver.Body.GetProperty("question").GetString() == caraQuestion.Body);
        await using (var db = new SwoovrDbContext(options))
            check("D527 the release is audited with ids only", await db.AuditEntries.AnyAsync(a => a.Action == "bot.handoff-released" && a.ActorAccountId == support.Id && a.TargetId == request.Id.ToString())
                && !await db.AuditEntries.AnyAsync(a => a.Detail != null && (a.Detail.Contains("florist") || a.Detail.Contains("chats"))));

        // The member closes the request; after that the bot answers again and nothing more is shared.
        await Say(caraChat, cara, "Close request");
        check("D527 the member closes the request", (await Handoffs(caraChat)).Single() is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelMember }
            && await BotSaid(caraChat, BotCopy.HandoffCancelled));
        await Say(caraChat, cara, "Another fictional question nobody wrote a topic for");
        check("D527 after closing, text goes to the bot again, not the team", (await Thread(request.Id)).Count == 4 && (await Card(caraChat)).NodeId == "fallback");

        // Export, legal hold, retention and deletion treat the thread exactly as the question.
        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == cara.Id), now, default));
            var exported = JsonDocument.Parse(export).RootElement.GetProperty("botQuestions")[0].GetProperty("messages").EnumerateArray()
                .Select(m => (m.GetProperty("from").GetString(), m.GetProperty("text").GetString())).ToList();
            check("D527 the member's export holds the request's thread, the team as Swoovr team (never who)", exported.SequenceEqual([("you", followUp.Body), ("you", "2"),
                (BotHandoffPolicy.TeamName, teamReply), ("you", thanks.Body)]) && !export.Contains(support.Id.ToString()));
        }
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SwoovrDbContext>();
            var hold = new LegalHold { Id = Guid.NewGuid(), Status = LegalHoldStatus.Active, Reason = "Fictional request hold", PlacedBy = staffAdmin.Id, PlacedByRole = AccountRole.Legal,
                PlacedAt = now.AddDays(-1), ReviewDue = now.AddDays(1), RelatedAccountIds = [cara.Id], RetentionCaseIds = [] };
            db.LegalHolds.Add(hold);
            db.LegalHoldScopes.Add(new() { HoldId = hold.Id, Kind = HoldScopeKind.Account, TargetId = cara.Id });
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<Swoovr.Api.Evidence.EvidencePreservation>().CaptureAsync(hold, staffAdmin.Id, now, default);
            check("D527 a hold captures the request's thread with its question", await db.EvidenceItems.CountAsync(e => e.HoldId == hold.Id && e.Kind == "bot-handoff-message" && e.AccountId == cara.Id) == 4);
            // While held, the thread outlives the 90 days.
            await db.BotHandoffs.Where(x => x.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.ClosedAt, now.AddDays(-91)));
            check("D527 retention runs under a hold", await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default));
            check("D527 a held request keeps its question and thread", (await Thread(request.Id)).Count == 4 && (await Handoffs(caraChat)).Single().Question is not null);
            await db.LegalHoldScopes.Where(x => x.HoldId == hold.Id).ExecuteDeleteAsync();
            await db.LegalHolds.Where(x => x.Id == hold.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, LegalHoldStatus.Released));
        }
        await using (var scope = host.App.Services.CreateAsyncScope())
            check("D527 retention runs", await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default));
        check("D527 90 days after closing the thread is erased with the question; the row stays", (await Thread(request.Id)).Count == 0
            && (await Handoffs(caraChat)).Single() is { Question: null, QuestionErasedAt: not null });
        var erasedRead = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{request.Id}", "support2");
        check("D527 an erased request shows no thread", erasedRead.Body.GetProperty("questionErased").GetBoolean() && erasedRead.Body.GetProperty("thread").GetArrayLength() == 0);
        Guid doomed = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            db.BotHandoffs.Add(new BotHandoff { Id = doomed, ConversationId = caraChat, BotAccountId = guide.Id, MemberAccountId = cara.Id, Question = "Fictional", Status = BotHandoffStatus.Resolved,
                CreatedAt = now, ClosedAt = now, Revision = 2 });
            db.BotHandoffMessages.Add(new BotHandoffMessage { Id = Guid.NewGuid(), HandoffId = doomed, Text = "Fictional follow-up", SentAt = now });
            await db.SaveChangesAsync();
            // As account deletion does (AccountDeletion): the member's handoffs go, and their threads with them.
            await db.BotHandoffs.Where(h => h.MemberAccountId == cara.Id).ExecuteDeleteAsync();
            check("D527 deleting the account's handoffs deletes their threads", !await db.BotHandoffMessages.AnyAsync(m => m.HandoffId == doomed || m.HandoffId == request.Id));
        }

        // PR 868 review: a follow-up belongs to the request that was open when it was sent, whenever its turn runs.
        var danChat = await Connect(dan);
        async Task<BotHandoff> Ask(string text)
        {
            await Say(danChat, dan, text);
            await Choose(danChat, dan, "ask-team");
            await Choose(danChat, dan, "share");
            return (await Handoffs(danChat)).Single(h => BotHandoffPolicy.Open(h.Status));
        }
        var raced = await Ask("Can you recommend a florist in Glenelg?");
        var claimedRace = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{raced.Id}/claim", "support", new BotHandoffAction(raced.Revision));
        var beforeResolve = await BotMessages(danChat);
        var late = await Queue(danChat, dan, "Sent just before the team resolved it.");
        check("PR 868 the follow-up is bound to the open request when it is sent", (await Thread(raced.Id)) is [{ FromTeam: false } bound] && bound.MessageId == late.Id);
        var resolvedRace = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{raced.Id}/resolve", "support", new BotHandoffAction(Rev(claimedRace.Body)));
        await Answer(danChat);
        await using (var db = new SwoovrDbContext(options))
            check("PR 868 its turn runs after the resolve: still in the request, and the bot stays quiet", resolvedRace.Status == HttpStatusCode.OK
                && (await Thread(raced.Id)).Count == 1 && await BotMessages(danChat) == beforeResolve
                && await db.BotTurns.AnyAsync(t => t.TriggerMessageId == late.Id && t.Status == BotTurnStatus.Done && t.Outcome == BotOutcomes.ToTeam));

        var releasedRace = await Ask("Can you recommend a florist in Glenelg again?");
        var claimedAgain = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{releasedRace.Id}/claim", "support", new BotHandoffAction(releasedRace.Revision));
        var beforeRelease = await BotMessages(danChat);
        var queued = await Queue(danChat, dan, "Sent just before the team released it.");
        var releasedNow = await Send(HttpMethod.Post, $"/api/admin/bot-handoffs/{releasedRace.Id}/release", "support", new BotHandoffAction(Rev(claimedAgain.Body)));
        await Answer(danChat);
        check("PR 868 a follow-up queued before a release lands in the same request", releasedNow.Status == HttpStatusCode.OK
            && (await Thread(releasedRace.Id)).Select(m => m.MessageId).SequenceEqual([(Guid?)queued.Id]) && await BotMessages(danChat) == beforeRelease
            && (await Handoffs(danChat)).Single(h => h.Id == releasedRace.Id).Status == BotHandoffStatus.Pending);

        // PR 868 review, round 2: while the member's Close request waits its turn, a later text is never bound, so staff never see
        // it, before or after the close is answered; the bot answers it.
        await Queue(danChat, dan, "Close request");
        const string afterCloseText = "Another fictional question nobody wrote a topic for";
        var afterClose = await Queue(danChat, dan, afterCloseText);
        var readBeforeClose = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{releasedRace.Id}", "support");
        check("PR 868 a text sent after a typed Close request isn't visible to staff while the close waits",
            !await BotThreadHas(afterClose.Id) && readBeforeClose.Status == HttpStatusCode.OK && !readBeforeClose.Body.GetRawText().Contains(afterCloseText));
        await Answer(danChat);
        var readAfterClose = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{releasedRace.Id}", "support");
        check("PR 868 a text sent after Close request goes to the bot, never the closed request",
            (await Handoffs(danChat)).Single(h => h.Id == releasedRace.Id) is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelMember }
            && (await Thread(releasedRace.Id)).Select(m => m.MessageId).SequenceEqual([(Guid?)queued.Id]) && (await Card(danChat)).NodeId == "fallback"
            && !await BotThreadHas(afterClose.Id) && !readAfterClose.Body.GetRawText().Contains(afterCloseText));

        // The same with the card's Close request option.
        var cardClosed = await Ask("Can you recommend a florist in Glenelg once more?");
        await Choose(danChat, dan, BotCopy.CloseRequestOption, answer: false);
        const string afterCardText = "Yet another fictional question nobody wrote a topic for";
        var afterCard = await Queue(danChat, dan, afterCardText);
        var readWhileCardWaits = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{cardClosed.Id}", "support");
        check("PR 868 a text sent after the card's Close request isn't visible to staff while the close waits",
            !await BotThreadHas(afterCard.Id) && readWhileCardWaits.Status == HttpStatusCode.OK && !readWhileCardWaits.Body.GetRawText().Contains(afterCardText));
        await Answer(danChat);
        check("PR 868 after the card close is answered the text went to the bot and the request is closed",
            (await Handoffs(danChat)).Single(h => h.Id == cardClosed.Id) is { Status: BotHandoffStatus.Cancelled, CancelReason: BotHandoffPolicy.CancelMember }
            && !await BotThreadHas(afterCard.Id) && (await Thread(cardClosed.Id)).Count == 0);

        // PR 868 review, round 3: what is shared is what the member accepted. The offer they accepted decides it, for the request's life.
        check("PR 868 a request accepted with the follow-ups line shares follow-ups", cardClosed.SharesFollowUps && raced.SharesFollowUps);
        conversationOn = false;
        var questionOnly = await Ask("Can you recommend a florist in Glenelg, question only?");
        conversationOn = true;
        var beforeOld = await BotMessages(danChat);
        const string oldScopeText = "A follow-up for a question-only request";
        var oldScope = await Queue(danChat, dan, oldScopeText);
        var readOld = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{questionOnly.Id}", "support");
        await Answer(danChat);
        await using (var db = new SwoovrDbContext(options))
            check("PR 868 a request made before the switch was on shares only its question, also once the switch is on", !questionOnly.SharesFollowUps
                && !await BotThreadHas(oldScope.Id) && (await Thread(questionOnly.Id)).Count == 0 && !readOld.Body.GetRawText().Contains(oldScopeText)
                && readOld.Body.GetProperty("conversation").GetBoolean() == false
                && await BotMessages(danChat) > beforeOld && (await Card(danChat)) is { NodeId: BotCopy.PendingNodeId } oldCard && oldCard.Prompt == BotCopy.HandoffPendingPrompt
                && await db.BotTurns.AnyAsync(t => t.TriggerMessageId == oldScope.Id && t.Outcome != BotOutcomes.ToTeam));
        // D541 (#893): such a request's follow-ups get one line each, never its waiting card again (the owner saw it repeated).
        check("D541 a question-only request's follow-up gets one line, not the waiting card again", (await Last(danChat)) is { Kind: MessageKind.Text, Body: BotCopy.HandoffStillOpen }
            && await WaitingCards(danChat, questionOnly) == (1, 1));
        await Say(danChat, dan, "Another follow-up for a question-only request");
        check("D541 every later one too, and nothing is shared", (await Last(danChat)).Body == BotCopy.HandoffStillOpen && await WaitingCards(danChat, questionOnly) == (1, 1)
            && (await Thread(questionOnly.Id)).Count == 0);
        // D541 (PR 906 review): a flow card the member moved on to (a topic) closes the waiting card; the next unanswered
        // message brings it back, so Close request is always there to press, and then it isn't repeated again.
        await Say(danChat, dan, "icebreakers");
        check("D541 a topic while a question-only request is open closes its waiting card", (await Card(danChat)).NodeId == "icebreakers" && await WaitingCards(danChat, questionOnly) == (1, 0));
        await Say(danChat, dan, "What else can I ask about the florist?");
        check("D541 the next unanswered message posts the waiting card again, open", (await Card(danChat)) is { NodeId: BotCopy.PendingNodeId, SupersededAt: null } back
            && back.Prompt == BotCopy.HandoffPendingPrompt && await WaitingCards(danChat, questionOnly) == (2, 1) && (await Thread(questionOnly.Id)).Count == 0);
        await Say(danChat, dan, "And one more florist question");
        check("D541 while it is open again, the next one gets one line", (await Last(danChat)).Body == BotCopy.HandoffStillOpen && await WaitingCards(danChat, questionOnly) == (2, 1));
        await Queue(danChat, dan, "cancel");
        await Answer(danChat);

        // Turning the switch off stops sharing at once (nothing more is copied, the waiting card goes back to question-only);
        // turning it on again resumes it for requests whose consent covered it.
        var shared = await Ask("Can you recommend a florist in Glenelg, with follow-ups?");
        conversationOn = false;
        const string offText = "A follow-up while the switch is off";
        var whileOff = await Queue(danChat, dan, offText);
        await Answer(danChat);
        check("PR 868 with the switch off mid-request, follow-ups stop being shared", shared.SharesFollowUps && !await BotThreadHas(whileOff.Id)
            && (await Thread(shared.Id)).Count == 0 && (await Card(danChat)) is { NodeId: BotCopy.PendingNodeId } offCard && offCard.Prompt == BotCopy.HandoffPendingPrompt);
        // D541: the card was posted again because what it says changed; a second message while off gets one line.
        await Say(danChat, dan, "A second follow-up while the switch is off");
        check("D541 the card comes back only when what it says changed, then one line again", await WaitingCards(danChat, shared) == (2, 1)
            && (await Last(danChat)).Body == BotCopy.HandoffStillOpen && (await Thread(shared.Id)).Count == 0);
        conversationOn = true;
        var whileOn = await Queue(danChat, dan, "A follow-up once the switch is on again");
        await Answer(danChat);
        check("PR 868 with the switch on again, the consenting request shares again", (await Thread(shared.Id)).Select(m => m.MessageId).SequenceEqual([(Guid?)whileOn.Id]));

        // PR 868 review, round 4: the send decides. A text sent while the switch was off, whose turn runs once it is on again,
        // never reaches the team; the member is told it wasn't passed on.
        conversationOn = false;
        const string sentOffText = "Sent while the switch was off, answered once it is on";
        var sentOff = await Queue(danChat, dan, sentOffText);
        conversationOn = true;
        await Answer(danChat);
        var readSentOff = await Send(HttpMethod.Get, $"/api/admin/bot-handoffs/{shared.Id}", "support");
        await using (var db = new SwoovrDbContext(options))
            check("PR 868 a text sent unbound is never routed to the team at turn time", !await BotThreadHas(sentOff.Id)
                && (await Thread(shared.Id)).Select(m => m.MessageId).SequenceEqual([(Guid?)whileOn.Id]) && !readSentOff.Body.GetRawText().Contains(sentOffText)
                && await BotSaid(danChat, BotCopy.HandoffTextNotShared) && (await Card(danChat)) is { NodeId: BotCopy.PendingNodeId } againCard && againCard.Prompt == BotCopy.HandoffConversationPrompt
                && await db.BotTurns.AnyAsync(t => t.TriggerMessageId == sentOff.Id && t.Outcome != BotOutcomes.ToTeam));

        // D556 (#893, Q224.1 A): with Bots:Handoff:Photos:Enabled on, the consent says photos go too, and a photo sent while a
        // request that accepted it is open joins the request (the send binds it; the bot stays quiet). Anything else isn't passed on.
        photosOn = true;
        var eveChat = await Connect(eve);
        async Task<Message> SendPhoto(bool forTeam, MediaStatus status = MediaStatus.Pending)
        {
            await using var db = new SwoovrDbContext(options);
            var media = new MediaItem { Id = Guid.NewGuid(), AccountId = eve.Id, Status = status, Purpose = HandoffPhotoPolicy.Purpose, CreatedAt = now, Sha256 = [2], UploadSha256 = [2],
                ContentType = "image/jpeg", Width = 400, Height = 300, Bytes = 1 };
            media.ObjectKey = MediaKeys.Quarantine(media.Id);
            db.MediaItems.Add(media);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = eveChat, SenderAccountId = eve.Id, Kind = MessageKind.Photo, Body = "", SentAt = await Latest(db, eveChat), MediaId = media.Id };
            db.Messages.Add(message);
            await BotTurns.EnqueueAsync(db, message, eve.Id, guide.Id, message.SentAt, default, conversation: true, photo: forTeam);
            await db.SaveChangesAsync();
            return message;
        }
        await Say(eveChat, eve, "Can you recommend a florist in Glenelg, please?");
        await Choose(eveChat, eve, "ask-team");
        check("D556 with photos on, the consent line says photos go to the team too", await BotSaid(eveChat, BotCopy.HandoffConversationConsentPhotos) && !await BotSaid(eveChat, BotCopy.HandoffConversationConsent));
        await Choose(eveChat, eve, "share");
        var photoRequest = (await Handoffs(eveChat)).Single();
        check("D556 accepting it shares follow-ups and photos", photoRequest is { SharesFollowUps: true, SharesPhotos: true });
        var eveQuiet = await BotMessages(eveChat);
        var sentPhoto = await SendPhoto(forTeam: true);
        await Answer(eveChat);
        await using (var db = new SwoovrDbContext(options))
            check("D556 a photo joins the request (bound when sent) and the bot stays quiet", (await Thread(photoRequest.Id)) is [{ FromTeam: false, Text: "" } p1] && p1.MediaId == sentPhoto.MediaId
                && p1.MessageId == sentPhoto.Id && await BotMessages(eveChat) == eveQuiet
                && await db.BotTurns.AnyAsync(t => t.TriggerMessageId == sentPhoto.Id && t.Outcome == BotOutcomes.ToTeam));
        var strayChatPhoto = await SendPhoto(forTeam: false);
        await Answer(eveChat);
        await using (var db = new SwoovrDbContext(options))
            check("D556 a photo the send didn't bind isn't passed on: the bot says so", (await Thread(photoRequest.Id)).Count == 1
                && (await Last(eveChat)) is { Kind: MessageKind.Text, Body: BotCopy.HandoffPhotoNotShared }
                && await db.MediaItems.AnyAsync(i => i.Id == sentPhoto.MediaId && i.RemovedAt == null));
        // PR 926 review: a removal intent would skip its known-content screening, so a pending one is left for screening (which
        // removes it, or blocks it on the sender: BotHandoffPhotoPersistenceChecks); one already screened is removed now.
        await using (var db = new SwoovrDbContext(options))
            check("PR 926 an unbound photo still pending isn't marked removed before its screening", await db.MediaItems.AnyAsync(i => i.Id == strayChatPhoto.MediaId && i.RemovedAt == null && i.Status == MediaStatus.Pending));
        var screenedStray = await SendPhoto(forTeam: false, MediaStatus.Passed);
        await Answer(eveChat);
        await using (var db = new SwoovrDbContext(options))
            check("PR 926 an unbound photo already screened is removed at its turn", await db.MediaItems.AnyAsync(i => i.Id == screenedStray.MediaId && i.RemovedAt != null));
        await using (var db = new SwoovrDbContext(options))
            check("D556 the send finds this request for photos", await BotTurns.OpenPhotoRequestAsync(db, eveChat, eve.Id, default) == photoRequest.Id
                && await BotTurns.OpenPhotoRequestAsync(db, danChat, dan.Id, default) is null);
        await Queue(eveChat, eve, "Close request");
        await Answer(eveChat);
        // A request accepted while photos were off never passes photos on, also once the switch is on.
        photosOn = false;
        await Say(eveChat, eve, "Can you recommend a florist in Glenelg, thanks?");
        await Choose(eveChat, eve, "ask-team");
        await Choose(eveChat, eve, "share");
        photosOn = true;
        var noPhotos = (await Handoffs(eveChat)).Single(h => BotHandoffPolicy.Open(h.Status));
        await using (var db = new SwoovrDbContext(options))
            check("D556 a request accepted without the photos line never shares photos", noPhotos is { SharesFollowUps: true, SharesPhotos: false }
                && await BotTurns.OpenPhotoRequestAsync(db, eveChat, eve.Id, default) is null);
        var refusedPhoto = await SendPhoto(forTeam: true);
        await Answer(eveChat);
        check("D556 so its photo isn't bound, and the bot keeps saying only text goes", (await Thread(noPhotos.Id)).Count == 0
            && (await Last(eveChat)) is { Kind: MessageKind.Text, Body: BotCopy.HandoffMediaNotShared } && !await BotThreadHas(refusedPhoto.Id));
        // Retention: a photo goes with its request's thread, 90 days after it closed (screened by then; PR 926 review: one still
        // pending is left to its screening, which removes it once no thread names it).
        await using (var db = new SwoovrDbContext(options))
        {
            await db.BotHandoffs.Where(h => h.Id == photoRequest.Id).ExecuteUpdateAsync(u => u.SetProperty(h => h.ClosedAt, now.AddDays(-91)));
            await db.MediaItems.Where(i => i.Id == sentPhoto.MediaId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Passed));
        }
        await using (var scope = host.App.Services.CreateAsyncScope())
            check("D556 retention runs", await scope.ServiceProvider.GetRequiredService<BotHandoffRetention>().EraseAsync(now, default));
        await using (var db = new SwoovrDbContext(options))
            check("D556 the erased thread's photo is removed with it (the media sweep then deletes the object)", (await Thread(photoRequest.Id)).Count == 0
                && await db.MediaItems.AnyAsync(i => i.Id == sentPhoto.MediaId && i.RemovedAt != null));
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
                ["Bots:Handoff:Enabled"] = "true", [StructuredFlowProvider.ConversationSwitch] = "true", [StructuredFlowProvider.PhotosSwitch] = "true",
                ["Media:LinkKey"] = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()),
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
            BotInsightEndpoints.Map(app);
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
