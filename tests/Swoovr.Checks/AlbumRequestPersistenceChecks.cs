using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D479 (#569): "Ask to see albums" on real PostgreSQL. Who may ask (connected now in an available mode, no block, not
/// oneself), the 30-day limit per pair in both directions, the cards (Share an album and Not now for the owner only, while
/// the chat is open; the asker's card never changes), sharing answering only the other member's open requests, the rows
/// going with the chat or the card, and the data export (a sent request never says how it was answered).
/// </summary>
static class AlbumRequestPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid asker = Guid.NewGuid(), owner = Guid.NewGuid(), stranger = Guid.NewGuid();
        await using var db = new SwoovrDbContext(options);
        foreach (var id in new[] { asker, owner, stranger })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "album-request-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional ask " + id.ToString()[..4], AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        }
        var (low, high) = ConnectionRequest.Pair(asker, owner);
        var friends = new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = asker, ToAccountId = owner, PairLow = low, PairHigh = high, ModeId = ConnectionModeIds.Friends,
            Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now };
        db.ConnectionRequests.Add(friends);
        var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now, OriginModeId = ConnectionModeIds.Friends };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        async Task<(Message Message, AlbumRequest Request)> Asked(Guid from, Guid to, DateTimeOffset at)
        {
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = from, Kind = MessageKind.AlbumRequest, SentAt = at };
            var request = new AlbumRequest { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, AskerAccountId = from, OwnerAccountId = to, ConversationId = conversation.Id, MessageId = message.Id, CreatedAt = at };
            db.Messages.Add(message); db.AlbumRequests.Add(request);
            await db.SaveChangesAsync();
            return (message, request);
        }
        async Task<MessagingEndpoints.AlbumAskRefusal> Can(Guid me, Guid other) { db.ChangeTracker.Clear(); return await MessagingEndpoints.CanAskAsync(db, me, other, now, default); }
        async Task<AlbumRequestCard> Card(Message m, Guid viewer, bool open = true) { db.ChangeTracker.Clear(); return (await MessagingEndpoints.AlbumRequestCardsAsync(db, [m], viewer, open, default))[m.Id]; }
        try
        {
            check("D479 connected members may ask", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.None && await Can(owner, asker) == MessagingEndpoints.AlbumAskRefusal.None);
            check("D479 not connected: refused", await Can(asker, stranger) == MessagingEndpoints.AlbumAskRefusal.NotConnected && await Can(stranger, owner) == MessagingEndpoints.AlbumAskRefusal.NotConnected);
            check("D479 never oneself", await Can(asker, asker) == MessagingEndpoints.AlbumAskRefusal.NotConnected);
            db.Blocks.Add(new Block { BlockerAccountId = owner, BlockedAccountId = asker, CreatedAt = now }); await db.SaveChangesAsync();
            check("D479 a block either way: refused", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.NotConnected && await Can(owner, asker) == MessagingEndpoints.AlbumAskRefusal.NotConnected);
            await db.Blocks.Where(b => b.BlockerAccountId == owner).ExecuteDeleteAsync();
            await db.ConnectionRequests.Where(r => r.Id == friends.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ConnectionRequestStatus.Disconnected).SetProperty(r => r.EndedAt, now));
            check("D479 disconnected: refused", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.NotConnected);
            await db.ConnectionRequests.Where(r => r.Id == friends.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, ConnectionRequestStatus.Accepted).SetProperty(r => r.EndedAt, (DateTimeOffset?)null));

            // Older than 30 days: no limit. Then one now: the pair waits, whichever of them asks.
            var (oldMessage, _) = await Asked(owner, asker, now.AddDays(-31));
            check("D479 a request over 30 days old doesn't count", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.None);
            var (message, request) = await Asked(asker, owner, now.AddMinutes(-1));
            check("D479 asking again within 30 days: refused", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.Limited);
            check("D479 the other way round too", await Can(owner, asker) == MessagingEndpoints.AlbumAskRefusal.Limited);
            check("D479 29 days later still refused, 30 days later allowed",
                AlbumRequestPolicy.Limited(now.AddDays(-29), now) && !AlbumRequestPolicy.Limited(now.AddDays(-30), now) && !AlbumRequestPolicy.Limited(null, now));

            // The cards: the owner's buttons, the asker's plain card.
            var askerBefore = await Card(message, asker);
            check("D479 the owner sees Share an album and Not now", await Card(message, owner) is { Pending: true } c && c.Id == request.Id);
            check("D479 the asker's card has no buttons", askerBefore is { Pending: false } && askerBefore.Id == request.Id);
            check("D479 a closed chat (ended or blocked) has no buttons", await Card(message, owner, open: false) is { Pending: false });
            await db.AlbumRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.AnsweredAt, now).SetProperty(r => r.Answer, AlbumRequestPolicy.NotNow));
            check("D479 Not now: the owner's buttons go", await Card(message, owner) is { Pending: false });
            check("D479 Not now isn't shown to the asker: their card is unchanged", await Card(message, asker) == askerBefore);
            check("D479 a still-limited pair after Not now, never revealing it", await Can(asker, owner) == MessagingEndpoints.AlbumAskRefusal.Limited);

            // Sharing answers the other member's open requests in this chat, and only those.
            await db.AlbumRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.AnsweredAt, (DateTimeOffset?)null).SetProperty(r => r.Answer, (string?)null));
            db.ChangeTracker.Clear();
            var answered = await MessagingEndpoints.AnswerAlbumRequestsBySharingAsync(db, owner, asker, conversation.Id, now, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            check("D479 sharing answers their open request", answered.SequenceEqual([message.Id])
                && await db.AlbumRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id) is { Answer: AlbumRequestPolicy.Shared, AnsweredAt: not null });
            check("D479 sharing never answers a request the sharer made", await db.AlbumRequests.AsNoTracking().SingleAsync(r => r.MessageId == oldMessage.Id) is { AnsweredAt: null });
            check("D479 shared: the owner's buttons go, the asker's card is unchanged", await Card(message, owner) is { Pending: false } && await Card(message, asker) == askerBefore);

            // The export: the owner sees how they answered; the asker never does.
            await db.AlbumRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Answer, AlbumRequestPolicy.NotNow));
            db.ChangeTracker.Clear();
            JsonElement Requests(string json) => JsonDocument.Parse(json).RootElement.GetProperty("albumRequests");
            var askerExport = Requests(JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == asker), now, default)));
            var ownerExport = Requests(JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == owner), now, default)));
            var sent = askerExport.EnumerateArray().Last();
            check("D479 the asker's export lists the request without its answer", askerExport.GetArrayLength() == 2 && sent.GetProperty("direction").GetString() == "sent"
                && sent.GetProperty("answer").ValueKind == JsonValueKind.Null && sent.GetProperty("answeredAt").ValueKind == JsonValueKind.Null);
            var received = ownerExport.EnumerateArray().Last();
            check("D479 the owner's export lists their answer", received.GetProperty("direction").GetString() == "received" && received.GetProperty("answer").GetString() == AlbumRequestPolicy.NotNow);

            // The rows go with the card and with the chat.
            await db.Messages.Where(m => m.Id == oldMessage.Id).ExecuteDeleteAsync();
            check("D479 a request goes with its card", !await db.AlbumRequests.AnyAsync(r => r.MessageId == oldMessage.Id) && await db.AlbumRequests.AnyAsync(r => r.Id == request.Id));
            await db.Conversations.Where(c => c.Id == conversation.Id).ExecuteDeleteAsync();
            check("D479 requests go with the chat", !await db.AlbumRequests.AnyAsync(r => r.ConversationId == conversation.Id));
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Conversations.Where(c => c.Id == conversation.Id).ExecuteDeleteAsync();
            await db.ConnectionRequests.Where(r => r.Id == friends.Id).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == asker || a.Id == owner || a.Id == stranger).ExecuteDeleteAsync();
        }
    }
}
