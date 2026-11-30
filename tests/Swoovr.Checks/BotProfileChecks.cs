using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Domain;
using Swoovr.Infrastructure.Identity;

/// <summary>
/// D483 (#683): a bot profile created in Admin can never sign in, and its identity-provider calls never reach Keycloak.
/// D494 (issue 735): the welcome message's format and when it is posted.
/// Pure logic only; the routes are exercised by the owned browser suites.
/// </summary>
static class BotProfileChecks
{
    public static async Task Run()
    {
        var count = 0;
        void Check(string name, bool condition) { if (!condition) throw new Exception($"Bot profiles: {name}"); count++; }

        // No validated token can carry this issuer: Keycloak issuers are https URLs, and the API accepts only its own.
        Check("issuer is not an http(s) URL", Uri.TryCreate(BotProfiles.Issuer, UriKind.Absolute, out var issuer) && issuer.Scheme is not ("http" or "https"));
        var id = Guid.NewGuid();
        var subject = BotProfiles.Subject(id);
        Check("subject is not a Keycloak user id", !Guid.TryParse(subject, out _));
        Check("subject is unique per account", subject != BotProfiles.Subject(Guid.NewGuid()) && subject == BotProfiles.Subject(id));
        Check("subject fits the column", subject.Length <= 255 && BotProfiles.Issuer.Length <= 512);
        Check("created bot has no sign-in", BotProfiles.WithoutSignIn(new Account { Issuer = BotProfiles.Issuer, Subject = subject }));
        Check("member reclassified as a bot keeps its sign-in",
            !BotProfiles.WithoutSignIn(new Account { Issuer = "https://auth.example.test/realms/swoovr", Subject = Guid.NewGuid().ToString() }));

        string[] modes = [.. ConnectionModeIds.All];
        string[] markets = ["adelaide", "sydney"];
        BotProfileError Check2(string? name, string[]? m = null, string[]? k = null) => BotProfiles.Check(name, m, k, modes, markets);
        Check("a name, no modes, no markets", Check2("Swoovr guide") == BotProfileError.None);
        Check("known modes and markets", Check2("Swoovr guide", ["dating", "friends"], ["adelaide", BotMarket.Everywhere]) == BotProfileError.None);
        Check("name required", Check2(null) == BotProfileError.DisplayNameRequired && Check2("   ") == BotProfileError.DisplayNameRequired);
        Check("name trimmed before the limit", Check2("  " + new string('a', ProfileTextPolicy.DisplayNameMax) + "  ") == BotProfileError.None);
        Check("name too long", Check2(new string('a', ProfileTextPolicy.DisplayNameMax + 1)) == BotProfileError.DisplayNameTooLong);
        Check("control characters", Check2("Swoovr\u0007guide") == BotProfileError.ControlCharacters);
        Check("unknown mode", Check2("Swoovr guide", ["romance"]) == BotProfileError.UnknownMode);
        Check("unknown market", Check2("Swoovr guide", null, ["atlantis"]) == BotProfileError.UnknownMarket);

        // D494 (issue 735): the welcome message, staff-written fixed text in the normal message format.
        Check("no welcome", BotProfiles.CheckWelcome(null) == BotProfileError.None && BotProfiles.CleanWelcome(null) is null);
        Check("blank welcome clears it", BotProfiles.CheckWelcome("  \n ") == BotProfileError.None && BotProfiles.CleanWelcome("  \n ") is null);
        Check("welcome trimmed", BotProfiles.CleanWelcome("  Hello from the Swoovr guide.\n") == "Hello from the Swoovr guide.");
        Check("welcome up to 1,000 characters", BotProfiles.WelcomeMax == 1000 && BotProfiles.CheckWelcome(" " + new string('a', 1000) + " ") == BotProfileError.None);
        Check("welcome too long", BotProfiles.CheckWelcome(new string('a', 1001)) == BotProfileError.WelcomeTooLong);
        Check("welcome keeps new lines and tabs", BotProfiles.CheckWelcome("Hi!\n\tWelcome to Swoovr.") == BotProfileError.None);
        Check("welcome control characters", BotProfiles.CheckWelcome("Hi\u0007there") == BotProfileError.WelcomeControlCharacters);
        Check("create checks the welcome", Check2("Swoovr guide") == BotProfileError.None
            && BotProfiles.Check("Swoovr guide", null, null, modes, markets, new string('a', 1001)) == BotProfileError.WelcomeTooLong);
        Check("welcome posted into a new chat", BotProfiles.WelcomeFor(" Hello ", conversationOpen: false) == "Hello");
        Check("no welcome into a chat already open", BotProfiles.WelcomeFor("Hello", conversationOpen: true) is null);
        Check("no welcome text, nothing posted", BotProfiles.WelcomeFor(null, false) is null && BotProfiles.WelcomeFor("   ", false) is null);
        Check("an invalid stored welcome is never posted", BotProfiles.WelcomeFor("Hi\u0007", false) is null);
        // D108 and D124 are unchanged: a bot never sends a request or writes first through the send route.
        Check("a bot still can't send requests", ConnectionRequestPolicy.CanSend(new RequestFacts(SenderIsBot: true, SameAccount: false, Separated: false,
            RecipientShownToSender: true, Connected: false, Pending: false, DeclinedAt: null, SentInWindow: 0, DisconnectedBySenderOf: null), DateTimeOffset.UtcNow) == RequestRefusal.SenderIsBot);
        Check("a bot still only replies", MessagingPolicy.CanSend(new SendFacts(SenderIsBot: true, Connected: true, RecipientParticipates: true, OtherHasWritten: false,
            TravellerBeforeArrival: false, SentLastMinute: 0), "Hello") == SendRefusal.BotMayOnlyReply);

        // Every bot change is an /api/admin write, so MFA verification applies; the list is a read.
        Check("create needs MFA verification", Swoovr.Api.Accounts.MfaPrivilegedMiddleware.Requires("POST", "/api/admin/bots"));
        Check("list needs none", !Swoovr.Api.Accounts.MfaPrivilegedMiddleware.Requires("GET", "/api/admin/bots"));
        Check("bot state read needs none", !Swoovr.Api.Accounts.MfaPrivilegedMiddleware.Requires("GET", "/api/admin/accounts/{id:guid}/bot"));
        foreach (var route in new[] { "/api/admin/accounts/{id:guid}/bot", "/api/admin/accounts/{id:guid}/bot-modes", "/api/admin/accounts/{id:guid}/bot-markets",
            "/api/admin/accounts/{id:guid}/bot-welcome" })
            Check($"{route} change needs MFA verification", Swoovr.Api.Accounts.MfaPrivilegedMiddleware.Requires("PUT", route));

        // Deleting, signing out or reading sign-ins for a bot profile never calls Keycloak (there is no user to find).
        var calls = 0;
        using var http = new HttpClient(new CountingHandler(() => calls++)) { BaseAddress = new Uri("https://auth.example.test/") };
        var keycloak = new KeycloakIdentityAdmin(http, new IdentityAdminOptions("https://auth.example.test", "swoovr", "swoovr-api-accounts", "fictional-secret"),
            TimeProvider.System, NullLogger<KeycloakIdentityAdmin>.Instance);
        Check("deletion has no Keycloak user to delete", await keycloak.DeleteUserAsync(subject, CancellationToken.None));
        Check("sign out everywhere does nothing", !await keycloak.SignOutEverywhereAsync(subject, CancellationToken.None));
        Check("no sign-ins to read", await keycloak.SignInsAsync(subject, CancellationToken.None) is null);
        Check("Keycloak never called", calls == 0);
        Console.WriteLine($"PASS bot profiles: {count} checks.");
    }

    private sealed class CountingHandler(Action called) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            called();
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError));
        }
    }
}
