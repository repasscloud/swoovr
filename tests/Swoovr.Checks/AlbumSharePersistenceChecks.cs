using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Connections;
using Swoovr.Domain;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D470 (#653, F4): a whole album shared in a chat, on real PostgreSQL. The snapshot (photos added later aren't shared), the
/// per-photo rules (still approved, live and in the album; adult ones only with the explicit gate) and every way access ends:
/// Stop sharing, the card deleted, the chat ending, a block, a disconnection in the share's mode (even while still connected in
/// another), the album leaving that mode or being deleted. The recipient's link (share item) answers the same way.
/// </summary>
static class AlbumSharePersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid owner = Guid.NewGuid(), recipient = Guid.NewGuid();
        await using var db = new SwoovrDbContext(options);
        foreach (var id in new[] { owner, recipient })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "album-share-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1), IdStatus = VerificationStatus.Verified });
        }
        var (low, high) = ConnectionRequest.Pair(owner, recipient);
        ConnectionRequest Connected(string mode) => new() { Id = Guid.NewGuid(), FromAccountId = owner, ToAccountId = recipient, PairLow = low, PairHigh = high, ModeId = mode, Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now };
        var friends = Connected(ConnectionModeIds.Friends); var dating = Connected(ConnectionModeIds.Dating);
        db.ConnectionRequests.AddRange(friends, dating);
        var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now, OriginModeId = ConnectionModeIds.Friends };
        db.Conversations.Add(conversation);
        var album = new PhotoAlbum { Id = Guid.NewGuid(), AccountId = owner, Name = "Fictional weekend", CreatedAt = now, UpdatedAt = now };
        db.PhotoAlbums.Add(album);
        db.PhotoAlbumModes.AddRange(new PhotoAlbumMode { AlbumId = album.Id, ModeId = ConnectionModeIds.Friends }, new PhotoAlbumMode { AlbumId = album.Id, ModeId = ConnectionModeIds.Dating });
        db.ExplicitMediaPreferences.Add(new ExplicitMediaPreference { AccountId = recipient, ModeId = ConnectionModeIds.Friends, Receive = true, UpdatedAt = now });
        var position = 0;
        MediaItem Photo(bool adult)
        {
            var item = new MediaItem { Id = Guid.NewGuid(), AccountId = owner, Status = MediaStatus.Passed, CreatedAt = now, Sha256 = [1], UploadSha256 = [1], Width = 400, Height = 400, Bytes = 1,
                KnownContentChecked = true, ScreenedAt = now, AlbumId = adult ? album.Id : null, AlbumOnly = adult, ContentRating = adult ? ContentRating.Explicit : ContentRating.Standard };
            item.ObjectKey = MediaKeys.Photo(item.Id);
            db.MediaItems.Add(item);
            db.PhotoAlbumItems.Add(new PhotoAlbumItem { AlbumId = album.Id, MediaId = item.Id, Position = position++ });
            return item;
        }
        var first = Photo(false); var second = Photo(false); var adult = Photo(true);
        var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = owner, Kind = MessageKind.Album, SentAt = now };
        db.Messages.Add(message);
        var share = new AlbumShare { Id = Guid.NewGuid(), AlbumId = album.Id, OwnerAccountId = owner, RecipientAccountId = recipient, ConversationId = conversation.Id, MessageId = message.Id,
            ModeId = ConnectionModeIds.Friends, AlbumName = album.Name, CreatedAt = now };
        db.AlbumShares.Add(share);
        var items = new[] { first, second, adult }.Select((m, i) => new AlbumShareItem { Id = Guid.NewGuid(), ShareId = share.Id, MediaId = m.Id, Position = i }).ToList();
        db.AlbumShareItems.AddRange(items);
        await db.SaveChangesAsync();
        // Added after sharing: not in the snapshot.
        var later = Photo(false); await db.SaveChangesAsync();
        AlbumShareItem ItemOf(MediaItem m) => items.Single(i => i.MediaId == m.Id);
        try
        {
            async Task<List<Guid>> Seen() { db.ChangeTracker.Clear(); var s = await db.AlbumShares.AsNoTracking().SingleAsync(x => x.Id == share.Id);
                return (await MessagingEndpoints.SharedPhotosAsync(db, s, await MessagingEndpoints.ShareAccessAsync(db, s, default), default)).Select(p => p.Media.Id).ToList(); }
            async Task<bool> Served(MediaItem m) { db.ChangeTracker.Clear(); return await MessagingEndpoints.SharedPhotoAsync(db, ItemOf(m).Id, default) is { } served && served.Id == m.Id; }
            async Task<int> CardPhotos(Guid viewer) { db.ChangeTracker.Clear(); return (await MessagingEndpoints.AlbumCardsAsync(db, [message], viewer, default))[message.Id].Photos; }

            check("D470 the recipient sees the snapshot, in order, adult photo included while the gate holds", (await Seen()).SequenceEqual([first.Id, second.Id, adult.Id]));
            check("D470 a photo added after sharing isn't shared", !(await Seen()).Contains(later.Id) && await MessagingEndpoints.SharedPhotoAsync(db, Guid.NewGuid(), default) is null);
            check("D470 the recipient's link serves the photo it names", await Served(first) && await Served(adult));
            check("D470 the card counts what this viewer sees", await CardPhotos(recipient) == 3 && await CardPhotos(owner) == 3);

            // Adult photos need the explicit gate; the standard ones stay.
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, false));
            check("D470 switch off: the adult photo is hidden and its link refused, the rest stay", (await Seen()).SequenceEqual([first.Id, second.Id]) && !await Served(adult) && await Served(first));
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, true));
            db.ExplicitMediaPreferences.Add(new ExplicitMediaPreference { AccountId = recipient, ModeId = ConnectionModeIds.Dating, Receive = true, UpdatedAt = now }); await db.SaveChangesAsync();
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Friends).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, false));
            check("D470 the switch counts in the share's mode only", !(await Seen()).Contains(adult.Id));
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Friends).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, true));
            await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Expired));
            check("D470 the owner's ID lapsing hides the adult photo", (await Seen()).SequenceEqual([first.Id, second.Id]) && !await Served(adult));
            await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Verified));
            await db.MemberProfiles.Where(p => p.AccountId == recipient).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Expired));
            check("D470 the recipient's ID lapsing hides the adult photo", !(await Seen()).Contains(adult.Id));
            await db.MemberProfiles.Where(p => p.AccountId == recipient).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Verified));

            // Per photo: removed from the album, or deleted.
            await db.PhotoAlbumItems.Where(e => e.MediaId == second.Id).ExecuteDeleteAsync();
            check("D470 a photo taken out of the album leaves the share", (await Seen()).SequenceEqual([first.Id, adult.Id]) && !await Served(second));
            db.PhotoAlbumItems.Add(new PhotoAlbumItem { AlbumId = album.Id, MediaId = second.Id, Position = 1 }); await db.SaveChangesAsync();
            await db.MediaItems.Where(i => i.Id == first.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Removed).SetProperty(i => i.RemovedAt, now));
            check("D470 a deleted photo leaves the share", !(await Seen()).Contains(first.Id) && !await Served(first));
            await db.MediaItems.Where(i => i.Id == first.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, MediaStatus.Passed).SetProperty(i => i.RemovedAt, (DateTimeOffset?)null));

            // Every way the whole share ends, and comes back where it can.
            async Task Ends(string what, Func<Task> end, Func<Task>? undo)
            {
                await end();
                check($"D470 {what}: nothing opens or loads", (await Seen()).Count == 0 && !await Served(first) && !await Served(adult) && await CardPhotos(recipient) == 0);
                if (undo is not null) { await undo(); check($"D470 {what} undone: it opens again", (await Seen()).Count == 3); }
            }
            await Ends("a disconnection in the share's mode, though still connected in another",
                () => db.ConnectionRequests.Where(r => r.Id == friends.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.EndedAt, now)),
                () => db.ConnectionRequests.Where(r => r.Id == friends.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.EndedAt, (DateTimeOffset?)null)));
            await Ends("the album leaving the share's mode",
                () => db.PhotoAlbumModes.Where(m => m.AlbumId == album.Id && m.ModeId == ConnectionModeIds.Friends).ExecuteDeleteAsync(),
                async () => { db.PhotoAlbumModes.Add(new PhotoAlbumMode { AlbumId = album.Id, ModeId = ConnectionModeIds.Friends }); await db.SaveChangesAsync(); });
            await Ends("a block",
                async () => { db.Blocks.Add(new Block { BlockerAccountId = recipient, BlockedAccountId = owner, CreatedAt = now }); await db.SaveChangesAsync(); },
                () => db.Blocks.Where(b => b.BlockerAccountId == recipient && b.BlockedAccountId == owner).ExecuteDeleteAsync());
            await Ends("the chat ending",
                () => db.Conversations.Where(c => c.Id == conversation.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.ClosedAt, now)),
                () => db.Conversations.Where(c => c.Id == conversation.Id).ExecuteUpdateAsync(u => u.SetProperty(c => c.ClosedAt, (DateTimeOffset?)null)));
            await Ends("the card deleted for both",
                () => db.Messages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.DeletedAt, now)),
                () => db.Messages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.DeletedAt, (DateTimeOffset?)null)));
            await Ends("Stop sharing", () => db.AlbumShares.Where(s => s.Id == share.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.StoppedAt, now)), null);
            db.ChangeTracker.Clear();
            check("D470 a stopped share's card says so, for both", (await MessagingEndpoints.AlbumCardsAsync(db, [message], owner, default))[message.Id] is { Open: false, Stopped: true }
                && (await MessagingEndpoints.AlbumCardsAsync(db, [message], recipient, default))[message.Id] is { Open: false, Stopped: true });
            await db.AlbumShares.Where(s => s.Id == share.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.StoppedAt, (DateTimeOffset?)null));
            // #431 (D470): the data export lists shares both ways; the recipient never gets the owner's photo ids.
            System.Text.Json.JsonElement Shares(Guid who) => System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
                Swoovr.Api.Accounts.DataExportBuilder.BuildAsync(db, db.Accounts.Single(a => a.Id == who), now, default).GetAwaiter().GetResult())).RootElement.GetProperty("albumShares");
            db.ChangeTracker.Clear();
            var mine = Shares(owner).EnumerateArray().Single(); var theirs = Shares(recipient).EnumerateArray().Single();
            check("D470 the owner's export lists the share and its snapshot", mine.GetProperty("direction").GetString() == "shared" && mine.GetProperty("album").GetString() == "Fictional weekend"
                && mine.GetProperty("photos").GetArrayLength() == mine.GetProperty("photoCount").GetInt32() && mine.GetProperty("photoCount").GetInt32() > 0);
            check("D470 the recipient's export names the album, never the owner's photo ids", theirs.GetProperty("direction").GetString() == "received"
                && theirs.GetProperty("photos").ValueKind == System.Text.Json.JsonValueKind.Null && theirs.GetProperty("photoCount").GetInt32() == mine.GetProperty("photoCount").GetInt32());
            await db.PhotoAlbums.Where(a => a.Id == album.Id).ExecuteDeleteAsync();
            db.ChangeTracker.Clear();
            check("D470 deleting the album removes its shares and their snapshots", !await db.AlbumShares.AnyAsync(s => s.Id == share.Id) && !await db.AlbumShareItems.AnyAsync(i => i.ShareId == share.Id)
                && !await Served(first) && (await MessagingEndpoints.AlbumCardsAsync(db, [message], recipient, default))[message.Id] is { Open: false });
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Conversations.Where(c => c.Id == conversation.Id).ExecuteDeleteAsync();
            await db.MediaItems.Where(i => i.AccountId == owner).ExecuteDeleteAsync();
            await db.PhotoAlbums.Where(a => a.AccountId == owner).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == owner || a.Id == recipient).ExecuteDeleteAsync();
        }
    }
}
