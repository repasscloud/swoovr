using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Api.Connections;
using Swoovr.Api.Moderation;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D533 (issue 838): a connection request's optional introduction on real PostgreSQL. The column and its limit, both members
/// reading it only while the request is pending (withdrawn, declined, accepted and block-cancelled requests hide it), the
/// one-pending-request rule unchanged, the daily quota counting requests with or without one, a blocked pair never listed,
/// the report snapshot (the recipient's report keeps it; the sender's doesn't), the data export (the sender's own text; the
/// recipient's only while pending), and the text going with the request when an account is finally deleted.
/// </summary>
static class RequestIntroductionPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid sender = Guid.NewGuid(), recipient = Guid.NewGuid(), third = Guid.NewGuid();
        await using var db = new SwoovrDbContext(options);
        foreach (var id in new[] { sender, recipient, third })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "request-intro-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional intro " + id.ToString()[..4], AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1) });
        }
        await db.SaveChangesAsync();
        const string Text = "Hi! Fictional member here. I saw we both like bushwalking.";
        ConnectionRequest Request(Guid from, Guid to, string mode, string? introduction, ConnectionRequestStatus status = ConnectionRequestStatus.Pending)
        {
            var (low, high) = ConnectionRequest.Pair(from, to);
            return new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = from, ToAccountId = to, PairLow = low, PairHigh = high, ModeId = mode, Status = status, CreatedAt = now, Introduction = introduction };
        }
        async Task<string?> Seen(ConnectionRequest request, Guid viewer)
        {
            db.ChangeTracker.Clear();
            var fresh = await db.ConnectionRequests.AsNoTracking().SingleAsync(r => r.Id == request.Id);
            return (await RequestEndpoints.ViewsAsync(db, [fresh], viewer, now, default))[0].Introduction;
        }
        async Task Set(ConnectionRequest request, ConnectionRequestStatus status) =>
            await db.ConnectionRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Status, status).SetProperty(r => r.AnsweredAt, now));
        try
        {
            var friends = Request(sender, recipient, ConnectionModeIds.Friends, Text);
            db.ConnectionRequests.Add(friends);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            check("D533 the introduction is stored with the request", (await db.ConnectionRequests.AsNoTracking().SingleAsync(r => r.Id == friends.Id)).Introduction == Text);
            check("D533 the recipient and the sender both read it while pending", await Seen(friends, recipient) == Text && await Seen(friends, sender) == Text);

            // The column refuses more than the limit, so nothing longer can be stored by another path.
            var tooLong = Request(sender, recipient, ConnectionModeIds.Dating, new string('a', RequestIntroductionPolicy.Max + 1));
            db.ConnectionRequests.Add(tooLong);
            var refused = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException) { refused = true; }
            db.ChangeTracker.Clear();
            check("D533 the database refuses an introduction over 280 characters", refused && !await db.ConnectionRequests.AnyAsync(r => r.Id == tooLong.Id));

            // Duplicate: still one pending request per pair and mode, with or without an introduction, either way round.
            db.ConnectionRequests.Add(Request(recipient, sender, ConnectionModeIds.Friends, "A second fictional hello"));
            var duplicate = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException) { duplicate = true; }
            db.ChangeTracker.Clear();
            check("D533 a second pending request in the mode is refused, introduction or not", duplicate
                && await db.ConnectionRequests.CountAsync(r => (r.FromAccountId == sender || r.FromAccountId == recipient) && r.ModeId == ConnectionModeIds.Friends && r.Status == ConnectionRequestStatus.Pending) == 1);

            // Quota: the rolling count is the same query the send uses; a request with an introduction counts once like any other.
            var sentInWindow = await db.ConnectionRequests.CountAsync(r => r.FromAccountId == sender && r.CreatedAt > now - ConnectionRequestPolicy.Window);
            check("D533 a request with an introduction counts towards the daily quota once", sentInWindow == 1
                && ConnectionRequestPolicy.CanSend(new RequestFacts(false, false, false, true, false, false, null, ConnectionRequestPolicy.PerDay), now) == RequestRefusal.RateLimited);

            // Report: the recipient's report keeps the introduction (the reported member's words); the sender's doesn't.
            var recipientSnapshot = JsonSerializer.Serialize(ModerationEndpoints.RequestSnapshot(friends, recipient));
            var senderSnapshot = JsonSerializer.Serialize(ModerationEndpoints.RequestSnapshot(friends, sender));
            check("D533 the recipient's report of the request keeps the introduction", recipientSnapshot.Contains("bushwalking") && recipientSnapshot.Contains("\"FromReporter\":false"));
            check("D533 the sender's report never carries their own introduction", !senderSnapshot.Contains("bushwalking") && senderSnapshot.Contains("\"FromReporter\":true"));

            // Export while pending: both see it.
            JsonElement Requests(string json) => JsonDocument.Parse(json).RootElement.GetProperty("requests");
            async Task<JsonElement> Export(Guid account)
            {
                db.ChangeTracker.Clear();
                return Requests(JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == account), now, default)))
                    .EnumerateArray().Single(r => r.GetProperty("mode").GetString() == ConnectionModeIds.Friends);
            }
            check("D533 the export: both members' copies carry a pending introduction",
                (await Export(sender)).GetProperty("introduction").GetString() == Text && (await Export(recipient)).GetProperty("introduction").GetString() == Text);

            // Withdrawn, declined, accepted: hidden from both lists; the sender's export still has their own words.
            foreach (var status in new[] { ConnectionRequestStatus.Withdrawn, ConnectionRequestStatus.Declined, ConnectionRequestStatus.Accepted })
            {
                await Set(friends, status);
                check($"D533 {status}: the introduction is hidden from both members", await Seen(friends, recipient) is null && await Seen(friends, sender) is null);
                check($"D533 {status}: only the sender's export keeps their own introduction",
                    (await Export(sender)).GetProperty("introduction").GetString() == Text && (await Export(recipient)).GetProperty("introduction").ValueKind == JsonValueKind.Null);
            }
            check("D533 the stored text stays with the request record (request rules)", (await db.ConnectionRequests.AsNoTracking().SingleAsync(r => r.Id == friends.Id)).Introduction == Text);

            // A block cancels the pending request: hidden, and the pair is never listed.
            var dating = Request(sender, recipient, ConnectionModeIds.Dating, Text);
            db.ConnectionRequests.Add(dating);
            await db.SaveChangesAsync();
            check("D533 before a block the recipient's list counts it", await RequestEndpoints.PendingReceivedAsync(db, recipient, default) == 1);
            db.ChangeTracker.Clear();
            var blocked = await RequestEndpoints.AddBlockAsync(db, recipient, sender, now, default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            check("D533 a block cancels the request and hides its introduction", blocked
                && (await db.ConnectionRequests.AsNoTracking().SingleAsync(r => r.Id == dating.Id)).Status == ConnectionRequestStatus.Cancelled && await Seen(dating, recipient) is null);
            check("D533 a blocked pair's requests are never listed", await RequestEndpoints.PendingReceivedAsync(db, recipient, default) == 0);
            await db.Blocks.Where(b => b.BlockerAccountId == recipient).ExecuteDeleteAsync();

            // Staff removal clears the text; the request itself is unchanged.
            var removed = Request(third, recipient, ConnectionModeIds.Friends, "Fictional text a moderator removes");
            db.ConnectionRequests.Add(removed);
            await db.SaveChangesAsync();
            await db.ConnectionRequests.Where(r => r.Id == removed.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.Introduction, (string?)null));
            check("D533 a removed introduction no longer shows, and the request stays pending", await Seen(removed, recipient) is null
                && (await db.ConnectionRequests.AsNoTracking().SingleAsync(r => r.Id == removed.Id)).Status == ConnectionRequestStatus.Pending);

            // Final deletion: the request rows (and their introductions) go with the account.
            await db.Accounts.Where(a => a.Id == third).ExecuteDeleteAsync();
            check("D533 final deletion takes the request and its introduction", !await db.ConnectionRequests.AnyAsync(r => r.Id == removed.Id));
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Blocks.Where(b => b.BlockerAccountId == sender || b.BlockerAccountId == recipient).ExecuteDeleteAsync();
            await db.Conversations.Where(c => c.PairLow == sender || c.PairHigh == sender || c.PairLow == recipient || c.PairHigh == recipient).ExecuteDeleteAsync();
            await db.ConnectionRequests.Where(r => r.FromAccountId == sender || r.ToAccountId == sender || r.FromAccountId == third || r.ToAccountId == third).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == sender || a.Id == recipient || a.Id == third).ExecuteDeleteAsync();
        }
    }
}
