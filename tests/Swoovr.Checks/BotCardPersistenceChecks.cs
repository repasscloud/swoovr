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
using Swoovr.Api.Accounts;
using Swoovr.Api;
using Swoovr.Api.Auth;
using Swoovr.Api.Bots;
using Swoovr.Api.Connections;
using Swoovr.Contracts;
using Swoovr.Infrastructure.Email;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D507 (#765) on real PostgreSQL, with the select route in an in-process host (only token validation is replaced).
///
/// The responder writes a provider's card as a "botCard" message with its row and a plain-text body; a new card replaces the
/// open one, and only the last card of one answer is open. The member chooses an option and gets a "botChoice" message with
/// the label, a turn carrying the card and option id, and an audit with ids and the option id only.
///
/// Refused with no effect:
/// - choosing twice; a replaced card; an invented or malformed option id; a link option;
/// - a card from another chat; a person who isn't in the chat; a signed-out caller; a blocked chat.
///
/// The provider receives the choice and the open card's options; the card is open only for the member, in an open chat.
/// </summary>
static class BotCardPersistenceChecks
{
    const string Scheme = "bot-card-checks";

    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_bot_cards_" + Guid.NewGuid().ToString("N");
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

    /// <summary>A provider that always answers with a card (and, for a choice, a line naming it first); it records what it was given.</summary>
    private sealed class CardProvider : IBotResponseProvider
    {
        public List<BotTurnContext> Seen { get; } = [];
        public bool TwoCards { get; set; }
        public bool TextOnly { get; set; }
        public string Key => BotProviders.Structured;
        public static BotCardOutput Menu(string prompt) => new(prompt, [new("icebreakers", "Icebreakers", BotCardAction.Goto, "icebreakers"),
            new("explore", "Explore Friends", BotCardAction.Link, BotLinks.Explore), new("menu", "Main menu", BotCardAction.Menu)]);
        public Task<BotTurnResult> RespondAsync(BotTurnContext context, CancellationToken cancellationToken)
        {
            Seen.Add(context);
            List<BotOutput> outputs = context.Input.Kind == BotInputKind.Choice ? [new BotTextOutput("You chose " + context.Input.OptionId + "."), Menu("Anything else?")] : [Menu("How can I help?")];
            if (TwoCards) outputs.Add(Menu("Or this?"));
            if (TextOnly) outputs = [new BotTextOutput("Type your question in a few words.")];
            return Task.FromResult(new BotTurnResult(outputs, BotOutcomes.Answered, null, "menu"));
        }
    }

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        var keycloak = new KeycloakOptions { BaseUrl = "https://bot-cards.example.test" };
        Account A(bool bot) => new()
        {
            Id = Guid.NewGuid(), Realm = AccountRealm.Members, Issuer = bot ? BotProfiles.Issuer : keycloak.Issuer(keycloak.MembersRealm),
            Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active, CreatedAt = now.AddDays(-3), LastSeenAt = now,
            Email = bot ? null : "fictional.bot.cards." + Guid.NewGuid().ToString("N")[..8] + "@example.test", EmailAcceptedAt = bot ? null : now.AddDays(-3),
        };
        Account ana = A(false), ben = A(false), guide = A(true);
        foreach (var person in new[] { ana, ben }) (person.RegisteredFirstName, person.RegisteredLastName, person.RegisteredNamesConfirmedAt) = ("Fictional", "Cardcheck", now.AddDays(-3));
        guide.Subject = BotProfiles.Subject(guide.Id);
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.AddRange(ana, ben, guide);
            foreach (var a in new[] { ana, ben, guide })
            {
                var bot = a == guide;
                db.MemberProfiles.Add(new MemberProfile { AccountId = a.Id, PublicId = Guid.NewGuid(), Bot = bot, DisplayName = "Fictional bot card person",
                    AgeStatus = bot ? AgeStatus.AdultOverride : AgeStatus.Attested, DateOfBirth = bot ? null : new DateOnly(1990, 1, 1), OnboardingCompletedAt = now });
                if (!bot) db.BetaEnrolments.Add(new BetaEnrolment { Id = Guid.NewGuid(), Email = a.Email!, AccountId = a.Id, CreatedAt = now, ActivatedAt = now });
            }
            await db.SaveChangesAsync();
        }
        async Task<Guid> Chat(Account member, Account other)
        {
            await using var db = new SwoovrDbContext(options);
            var (low, high) = ConnectionRequest.Pair(member.Id, other.Id);
            var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, OriginModeId = ConnectionModeIds.Friends, CreatedAt = now, LastMessageAt = now };
            db.Conversations.Add(conversation);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = member.Id, ToAccountId = other.Id, PairLow = low, PairHigh = high,
                ModeId = ConnectionModeIds.Friends, Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now });
            await db.SaveChangesAsync();
            return conversation.Id;
        }
        var provider = new CardProvider();
        var router = new BotProviderRouter([provider], new ConfigurationBuilder().Build());
        var services = new ServiceCollection().BuildServiceProvider();
        async Task Say(Guid conversation, string text)
        {
            await using var db = new SwoovrDbContext(options);
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = ana.Id, Kind = MessageKind.Text, Body = text, SentAt = DateTimeOffset.UtcNow };
            db.Messages.Add(message);
            await BotTurns.EnqueueAsync(db, message, ana.Id, guide.Id, message.SentAt, default);
            await db.SaveChangesAsync();
        }
        async Task<int> Answer(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await new BotResponder(db, services, router, TimeProvider.System, NullLogger<BotResponder>.Instance).AnswerAsync(conversation, default);
        }
        async Task<List<BotCard>> Cards(Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.BotCards.Where(c => c.ConversationId == conversation).OrderBy(c => c.CreatedAt).ToListAsync();
        }

        var chat = await Chat(ana, guide);
        await Say(chat, "Hi");
        check("D507 the responder writes the card", await Answer(chat) == 1);
        var first = (await Cards(chat)).Single();
        await using (var db = new SwoovrDbContext(options))
        {
            var message = await db.Messages.SingleAsync(m => m.Id == first.MessageId);
            check("D507 a card is the bot's botCard message with a plain-text body", message is { Kind: MessageKind.BotCard } && message.SenderAccountId == guide.Id
                && message.Body == "How can I help?\n\n1. Icebreakers\n2. Explore Friends\n3. Main menu");
            check("D507 the card row keeps the prompt, options and step", first is { Prompt: "How can I help?", NodeId: "menu", SupersededAt: null, ChosenAt: null }
                && BotCardPolicy.Read(first.Options).Count == 3);
            var forMember = MessagingEndpoints.View(message, ana.Id, now, card: first);
            check("D507 the member sees it open, with link keys only on links", forMember.Kind == "botCard" && forMember.BotCard is { Open: true, Chosen: null } c
                && c.Options.Single(o => o.Id == "explore") is { Action: "link", Link: "explore" } && c.Options.Single(o => o.Id == "menu") is { Action: "menu", Link: null });
            check("D507 the bot's side never shows it open", MessagingEndpoints.View(message, guide.Id, now, card: first).BotCard is { Open: false });
            check("D507 a closed chat never shows it open", MessagingEndpoints.View(message, ana.Id, now, card: first, chatOpen: false).BotCard is { Open: false });
        }

        await using var host = await Host.StartAsync(options, keycloak, new Dictionary<string, ClaimsPrincipal> { ["ana"] = Member(ana, now), ["ben"] = Member(ben, now) });
        async Task<(HttpStatusCode Status, string Raw)> Choose(string? who, Guid conversation, Guid card, string? option)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/conversations/{conversation}/bot-cards/{card}/select") { Content = JsonContent.Create(new BotChoiceRequest(option)) };
            if (who is not null) request.Headers.Add("X-Bot-Card-User", who);
            using var response = await host.Http.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        async Task<int> Choices(Guid conversation) { await using var db = new SwoovrDbContext(options); return await db.Messages.CountAsync(m => m.ConversationId == conversation && m.Kind == MessageKind.BotChoice); }

        check("D507 a signed-out caller is refused", (await Choose(null, chat, first.MessageId, "icebreakers")).Status == HttpStatusCode.Unauthorized);
        check("D507 someone outside the chat gets not-available", (await Choose("ben", chat, first.MessageId, "icebreakers")).Status == HttpStatusCode.NotFound);
        var invented = await Choose("ana", chat, first.MessageId, "book-a-table");
        check("D507 an invented option is refused", invented.Status == HttpStatusCode.BadRequest && invented.Raw.Contains(ProblemCodes.BotOptionUnknown));
        check("D507 a malformed option id is refused", (await Choose("ana", chat, first.MessageId, "../menu")).Status == HttpStatusCode.BadRequest
            && (await Choose("ana", chat, first.MessageId, null)).Status == HttpStatusCode.BadRequest);
        check("D507 a link is opened, never chosen", (await Choose("ana", chat, first.MessageId, "explore")).Status == HttpStatusCode.BadRequest);
        check("D507 an unknown card is not available", (await Choose("ana", chat, Guid.NewGuid(), "icebreakers")).Status == HttpStatusCode.NotFound);
        check("D507 refusals leave no trace", await Choices(chat) == 0 && (await Cards(chat)).Single().ChosenAt is null);

        var chosen = await Choose("ana", chat, first.MessageId, "icebreakers");
        check("D507 a valid choice is accepted", chosen.Status == HttpStatusCode.Created);
        await using (var db = new SwoovrDbContext(options))
        {
            var choice = await db.Messages.SingleAsync(m => m.ConversationId == chat && m.Kind == MessageKind.BotChoice);
            check("D507 the choice is the member's message with the label", choice.SenderAccountId == ana.Id && choice.Body == "Icebreakers");
            check("D507 the card records the choice", await db.BotCards.SingleAsync(c => c.MessageId == first.MessageId) is { ChosenOptionId: "icebreakers", ChosenAt: not null });
            check("D507 the turn carries the card and option", await db.BotTurns.SingleAsync(t => t.TriggerMessageId == choice.Id)
                is { InputKind: BotInputKind.Choice, OptionId: "icebreakers", Status: BotTurnStatus.Pending } turn && turn.CardMessageId == first.MessageId);
            check("D507 the audit holds ids and the option id only", await db.AuditEntries.AnyAsync(a => a.Action == "bot.option-chosen" && a.ActorAccountId == ana.Id
                && a.TargetId == first.MessageId.ToString() && a.Detail == "icebreakers"));
        }
        var twice = await Choose("ana", chat, first.MessageId, "menu");
        check("D507 choosing twice is stale", twice.Status == HttpStatusCode.Conflict && twice.Raw.Contains(ProblemCodes.BotCardStale) && await Choices(chat) == 1);

        await Answer(chat);
        check("D507 the provider gets the choice", provider.Seen[^1].Input is { Kind: BotInputKind.Choice, OptionId: "icebreakers" });
        check("PR 782 the provider gets the option as the chosen card offered it, and that card's options", provider.Seen[^1].Input.Chosen is { Id: "icebreakers", Action: BotCardAction.Goto, Target: "icebreakers" }
            && provider.Seen[^1].OpenCard is { Count: 3 } offered && offered.Any(o => o.Id == "icebreakers"));
        var cards = await Cards(chat);
        check("D507 the new card replaces the old one", cards.Count == 2 && cards[1] is { SupersededAt: null, ChosenAt: null });
        check("D507 a replaced card can't be chosen", (await Choose("ana", chat, first.MessageId, "menu")).Status == HttpStatusCode.Conflict);

        // Typed text: the provider sees the open card's options, so it can match a number or label.
        await Say(chat, "1");
        await Answer(chat);
        check("D507 typed text comes with the open card's options", provider.Seen[^1] is { Input.Kind: BotInputKind.Text, OpenCard.Count: 3 });
        cards = await Cards(chat);
        check("D507 only the newest card is open", cards.Count(c => c.SupersededAt is null && c.ChosenAt is null) == 1 && cards[^1].SupersededAt is null);

        // Two cards in one answer: only the last is open.
        provider.TwoCards = true;
        await Say(chat, "More");
        await Answer(chat);
        provider.TwoCards = false;
        cards = await Cards(chat);
        check("D507 two cards in one answer leave only the last open", cards.Count(c => c.SupersededAt is null && c.ChosenAt is null) == 1
            && cards[^1].SupersededAt is null && cards[^2].SupersededAt is not null);

        // PR 782 review: a bot's card answers the member, so their choices never hit a limit the bot account might have.
        await using (var db = new SwoovrDbContext(options))
            check("PR 782 a card resets the member's unanswered run", await MessagingEndpoints.UnansweredCountAsync(db, chat, ana.Id, guide.Id, 10, default) == 0);

        // PR 786 review: an answer with text only still moves the chat on, so no card stays open to be used again.
        provider.TextOnly = true;
        await Say(chat, "2");
        await Answer(chat);
        provider.TextOnly = false;
        check("PR 786 a text-only answer closes the open card", (await Cards(chat)).All(c => c.SupersededAt is not null || c.ChosenAt is not null));
        // PR 784 review: a live update never brings back a card the member hid.
        await using (var db = new SwoovrDbContext(options))
        {
            var all = await db.BotCards.Where(c => c.ConversationId == chat).Select(c => c.MessageId).ToListAsync();
            db.MessageHides.Add(new MessageHide { MessageId = all[0], AccountId = ana.Id, HiddenAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            var visible = await BotResponder.VisibleAsync(db, ana.Id, chat, all, default);
            check("PR 784 a hidden card is never pushed again", !visible.ContainsKey(all[0]) && visible.Count == all.Count - 1);
            db.ConversationHides.Add(new ConversationHide { ConversationId = chat, AccountId = ana.Id, HiddenAt = DateTimeOffset.UtcNow.AddMinutes(1) });
            await db.SaveChangesAsync();
            check("PR 784 cards from before the chat was hidden are never pushed again", (await BotResponder.VisibleAsync(db, ana.Id, chat, all, default)).Count == 0);
            await db.ConversationHides.Where(h => h.ConversationId == chat).ExecuteDeleteAsync();
            await db.MessageHides.Where(h => h.AccountId == ana.Id).ExecuteDeleteAsync();
        }

        // A card from another chat is never answered through this one.
        var other = await Chat(ben, guide);
        check("D507 a card from another chat is not available", (await Choose("ana", chat, Guid.Empty, "menu")).Status == HttpStatusCode.NotFound
            && (await Choose("ben", other, cards[^1].MessageId, "menu")).Status == HttpStatusCode.NotFound);

        // A block closes everything.
        await using (var db = new SwoovrDbContext(options))
        {
            db.Blocks.Add(new Block { BlockerAccountId = ana.Id, BlockedAccountId = guide.Id, CreatedAt = now });
            await db.SaveChangesAsync();
        }
        check("D507 a blocked chat refuses choices", (await Choose("ana", chat, cards[^1].MessageId, "menu")).Status == HttpStatusCode.NotFound);
    }

    private static ClaimsPrincipal Member(Account a, DateTimeOffset now) => new(new ClaimsIdentity(
        [new Claim("iss", a.Issuer), new Claim("sub", a.Subject), new Claim("email", a.Email!), new Claim("email_verified", "true"), new Claim("auth_time", now.AddMinutes(-5).ToUnixTimeSeconds().ToString()),
            new Claim("iat", now.ToUnixTimeSeconds().ToString()), new Claim("amr", "pwd"), new Claim("azp", "swoovr-web"), new Claim("sid", "bot-card-" + a.Id)], Scheme));

    sealed class Host : IAsyncDisposable
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }

        public static async Task<Host> StartAsync(DbContextOptions<SwoovrDbContext> options, KeycloakOptions keycloak, IReadOnlyDictionary<string, ClaimsPrincipal> principals)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Phone:Required"] = "false", ["Media:Screening:Worker"] = "false" });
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
            MessagingEndpoints.MapBotCards(app);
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
            Task.FromResult(Request.Headers["X-Bot-Card-User"].ToString() is { Length: > 0 } key && principals.TryGetValue(key, out var user)
                ? AuthenticateResult.Success(new AuthenticationTicket(user, Scheme.Name)) : AuthenticateResult.NoResult());
    }
}
