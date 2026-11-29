using Swoovr.Api.Connections;
using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// D479 (#569): "Ask to see albums" without a database. The 30-day window, who sees the buttons, and the message rules: a
/// request isn't a reply, doesn't count towards the unanswered limit and can't be deleted for both (it has no text to take
/// back, and the pair's 30 days stand either way).
/// </summary>
static class AlbumRequestChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Album request check failed: " + what); checks++; }
        var now = DateTimeOffset.UtcNow;
        Guid asker = Guid.NewGuid(), owner = Guid.NewGuid();

        Expect(!AlbumRequestPolicy.Limited(null, now), "never asked: no limit");
        Expect(AlbumRequestPolicy.Limited(now.AddDays(-29).AddHours(-23), now), "under 30 days: limited");
        Expect(!AlbumRequestPolicy.Limited(now.AddDays(-30), now), "30 days: may ask again");

        var request = new AlbumRequest { Id = Guid.NewGuid(), AskerAccountId = asker, OwnerAccountId = owner, CreatedAt = now };
        Expect(AlbumRequestPolicy.Pending(request, owner, chatOpen: true), "the owner answers an open request");
        Expect(!AlbumRequestPolicy.Pending(request, asker, chatOpen: true), "the asker never gets the buttons");
        Expect(!AlbumRequestPolicy.Pending(request, owner, chatOpen: false), "a closed chat has no buttons");
        Expect(!AlbumRequestPolicy.Pending(new AlbumRequest { OwnerAccountId = owner, AnsweredAt = now, Answer = AlbumRequestPolicy.NotNow }, owner, true), "answered: no buttons");

        Expect(!MessagingPolicy.CountsAsUnanswered(MessageKind.AlbumRequest), "not counted towards the unanswered limit");
        var message = new Message { Id = Guid.NewGuid(), SenderAccountId = asker, Kind = MessageKind.AlbumRequest, SentAt = now };
        Expect(!MessagingPolicy.MayDeleteForBoth(message, asker, now), "can't be deleted for both");

        var card = new AlbumRequestCard(request.Id, false);
        var mine = MessagingEndpoints.View(message, asker, now, albumRequest: card);
        var theirs = MessagingEndpoints.View(message, owner, now, albumRequest: card with { Pending = true });
        Expect(mine.Kind == "albumRequest" && mine.Text == "" && mine.AlbumRequest == card && mine.Mine, "the asker's view: the card, no text");
        Expect(theirs.AlbumRequest is { Pending: true } && !theirs.Mine && !theirs.CanDelete, "the owner's view: the buttons");
        Expect(!MessageText.IsReply(theirs), "not a reply");
        Expect(MessagingEndpoints.View(message, owner, now).AlbumRequest == new AlbumRequestCard(Guid.Empty, false), "a card without its record is closed");
        Console.WriteLine($"PASS: album requests ({checks} checks).");
    }
}
