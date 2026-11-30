using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D498 (#41) on real PostgreSQL: archiving a chat takes it out of this member's main Chats list (and the Chats badge) and
/// into the archived list, for them only; their own messages, system lines, deleted messages and explicit photos refused on
/// delivery don't bring it back, while a visible message from the other member does; archiving again moves the point
/// forward; a hidden chat stays out of both lists; archives go with the account; one row per member and chat.
/// </summary>
static class ConversationArchivePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid ana = Guid.NewGuid(), ben = Guid.NewGuid(), cal = Guid.NewGuid();
        var (abLow, abHigh) = ConnectionRequest.Pair(ana, ben);
        var (acLow, acHigh) = ConnectionRequest.Pair(ana, cal);
        var ab = new Conversation { Id = Guid.NewGuid(), PairLow = abLow, PairHigh = abHigh, CreatedAt = now.AddHours(-2), LastMessageAt = now.AddMinutes(-10) };
        var ac = new Conversation { Id = Guid.NewGuid(), PairLow = acLow, PairHigh = acHigh, CreatedAt = now.AddHours(-2), LastMessageAt = now.AddMinutes(-9) };
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { ana, ben, cal })
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "archive-" + id, Realm = AccountRealm.Members, CreatedAt = now, LastSeenAt = now });
            db.Conversations.AddRange(ab, ac);
            db.Messages.Add(Text(ab.Id, ben, now.AddMinutes(-10)));
            db.Messages.Add(Text(ac.Id, cal, now.AddMinutes(-9)));
            await db.SaveChangesAsync();
        }

        static Message Text(Guid conversation, Guid sender, DateTimeOffset at, MessageKind kind = MessageKind.Text) =>
            new() { Id = Guid.NewGuid(), ConversationId = conversation, SenderAccountId = sender, Kind = kind, Body = "Fictional archive message", SentAt = at };

        async Task Archive(Guid member, Guid conversation, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            var row = await db.ConversationArchives.FindAsync(conversation, member);
            if (row is null) db.ConversationArchives.Add(new ConversationArchive { ConversationId = conversation, AccountId = member, ArchivedAt = at });
            else row.ArchivedAt = at;
            await db.SaveChangesAsync();
        }
        async Task Add(Message message)
        {
            await using var db = new SwoovrDbContext(options);
            db.Messages.Add(message);
            await db.SaveChangesAsync();
        }
        async Task<bool> Archived(Guid member, Guid conversation)
        {
            await using var db = new SwoovrDbContext(options);
            return await MessagingEndpoints.ArchivedFor(db, member).ContainsAsync(conversation);
        }
        async Task<(List<Guid> Main, List<Guid> Archive)> Lists(Guid member)
        {
            await using var db = new SwoovrDbContext(options);
            var main = await MessagingEndpoints.Listed(db, member).Where(c => !MessagingEndpoints.ArchivedFor(db, member).Contains(c.Id)).Select(c => c.Id).ToListAsync();
            var archive = await MessagingEndpoints.Listed(db, member).Where(c => MessagingEndpoints.ArchivedFor(db, member).Contains(c.Id)).Select(c => c.Id).ToListAsync();
            return (main, archive);
        }
        async Task<int> Badge(Guid member)
        {
            await using var db = new SwoovrDbContext(options);
            return await MessagingEndpoints.UnreadTotalAsync(db, member, default);
        }

        check("D498 before archiving both chats count on the badge", await Badge(ana) == 2);
        await Archive(ana, ab.Id, now.AddMinutes(-5));
        var (main, archive) = await Lists(ana);
        check("D498 an archived chat leaves the main list for the archived list", !main.Contains(ab.Id) && main.Contains(ac.Id) && archive.SequenceEqual([ab.Id]));
        check("D498 an archived chat's unread messages leave the Chats badge", await Badge(ana) == 1);
        var (benMain, benArchive) = await Lists(ben);
        check("D498 archiving is for that member only", benMain.Contains(ab.Id) && benArchive.Count == 0 && !await Archived(ben, ab.Id));

        await Add(Text(ab.Id, ana, now.AddMinutes(-4)));
        check("D498 the member's own message doesn't bring it back", await Archived(ana, ab.Id));
        await Add(Text(ab.Id, ben, now.AddMinutes(-4), MessageKind.System));
        check("D498 a system line doesn't bring it back", await Archived(ana, ab.Id));
        var deleted = Text(ab.Id, ben, now.AddMinutes(-3)); deleted.DeletedAt = now.AddMinutes(-3);
        await Add(deleted);
        check("D498 a message deleted for both doesn't bring it back", await Archived(ana, ab.Id));
        var refused = Text(ab.Id, ben, now.AddMinutes(-3), MessageKind.Photo); refused.Body = ""; refused.ExplicitRefusedAt = now.AddMinutes(-3);
        await Add(refused);
        check("D498 an explicit photo refused on delivery doesn't bring it back", await Archived(ana, ab.Id));
        var removed = Text(ab.Id, ben, now.AddMinutes(-3)); removed.ModerationRemovedAt = now.AddMinutes(-2);
        await Add(removed);
        check("D498 a message staff removed doesn't bring it back", await Archived(ana, ab.Id));

        // PR 755 review: a chat photo brings the chat back only once it passed screening (and from the time it passed).
        async Task<(Guid Media, Message Message)> Photo(MediaStatus status, DateTimeOffset at)
        {
            await using var db = new SwoovrDbContext(options);
            var media = new MediaItem { Id = Guid.NewGuid(), AccountId = ben, Status = status, Sha256 = [0], UploadSha256 = [0], ContentType = "image/jpeg",
                Width = 400, Height = 400, Bytes = 1000, CreatedAt = at, Purpose = "attachment", ConversationId = ab.Id, ScreenedAt = status == MediaStatus.Pending ? null : at };
            db.MediaItems.Add(media);
            var message = Text(ab.Id, ben, at, MessageKind.Photo); message.Body = ""; message.MediaId = media.Id;
            db.Messages.Add(message);
            await db.SaveChangesAsync();
            return (media.Id, message);
        }
        var (pendingPhoto, _) = await Photo(MediaStatus.Pending, now.AddMinutes(-3));
        check("D498 a photo still being checked doesn't bring it back", await Archived(ana, ab.Id));
        await Photo(MediaStatus.Rejected, now.AddMinutes(-3));
        check("D498 a photo screening rejected doesn't bring it back", await Archived(ana, ab.Id));
        await using (var db = new SwoovrDbContext(options))
        {
            var item = await db.MediaItems.SingleAsync(i => i.Id == pendingPhoto);
            (item.Status, item.ScreenedAt, item.RemovedAt) = (MediaStatus.Passed, now.AddMinutes(-3), now.AddMinutes(-3));
            await db.SaveChangesAsync();
        }
        check("D498 a passed photo staff removed doesn't bring it back", await Archived(ana, ab.Id));

        await Add(Text(ab.Id, ben, now.AddMinutes(-2)));
        (main, archive) = await Lists(ana);
        check("D498 a visible message from the other member brings the chat back", !await Archived(ana, ab.Id) && main.Contains(ab.Id) && archive.Count == 0);
        check("D498 it counts on the badge again", await Badge(ana) == 3);

        await Archive(ana, ab.Id, now.AddMinutes(-1));
        check("D498 archiving again moves the point forward", await Archived(ana, ab.Id));
        var (latePhoto, _) = await Photo(MediaStatus.Pending, now.AddMinutes(-2));
        await using (var db = new SwoovrDbContext(options))
        {
            var item = await db.MediaItems.SingleAsync(i => i.Id == latePhoto);
            (item.Status, item.ScreenedAt) = (MediaStatus.Passed, now.AddSeconds(-30));
            await db.SaveChangesAsync();
        }
        check("D498 a photo sent before the archive that passes after it brings the chat back", !await Archived(ana, ab.Id));
        await Archive(ana, ab.Id, now);
        await using (var db = new SwoovrDbContext(options))
        {
            db.ConversationArchives.Add(new ConversationArchive { ConversationId = ab.Id, AccountId = ana, ArchivedAt = now });
            var duplicate = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException) { duplicate = true; }
            check("D498 one archive row per member and chat", duplicate);
        }

        await using (var db = new SwoovrDbContext(options))
        {
            db.ConversationHides.Add(new ConversationHide { ConversationId = ab.Id, AccountId = ana, HiddenAt = now });
            await db.SaveChangesAsync();
        }
        (main, archive) = await Lists(ana);
        check("D498 a hidden chat stays out of both lists", !main.Contains(ab.Id) && !archive.Contains(ab.Id));

        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == ana));
            await db.SaveChangesAsync();
            check("D498 archives go with the account", !await db.ConversationArchives.AnyAsync(a => a.AccountId == ana));
            db.Accounts.RemoveRange(await db.Accounts.Where(a => a.Id == ben || a.Id == cal).ToListAsync());
            await db.SaveChangesAsync();
        }
    }
}
