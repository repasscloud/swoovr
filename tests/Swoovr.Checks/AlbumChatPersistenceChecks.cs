using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Swoovr.Api.Connections;
using Swoovr.Api.Media;
using Swoovr.Domain;
using Swoovr.Infrastructure.Media;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D466 (#543, #431 §4–5): album photos in chat, on real PostgreSQL. Every case of the explicit gate (both ID Verified, the
/// recipient's switch on for a connected mode, the album assigned to that same mode, the sender's own album), the album
/// checks (someone else's album, a removed photo, a photo not in that album), the chat copy (not screened again, bytes must
/// match) and the rating invariant: a chat copy of an explicit album photo is explicit and the database refuses to lower it.
/// The per-view gate (ServableAsync) stops loading after an opt-out, the album leaving the mode, a disconnection or a block.
/// </summary>
static class AlbumChatPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        Guid sender = Guid.NewGuid(), recipient = Guid.NewGuid(), stranger = Guid.NewGuid();
        await using var db = new SwoovrDbContext(options);
        foreach (var id in new[] { sender, recipient, stranger })
        {
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "album-chat-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1), IdStatus = VerificationStatus.Verified });
        }
        var (low, high) = ConnectionRequest.Pair(sender, recipient);
        var request = new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = sender, ToAccountId = recipient, PairLow = low, PairHigh = high, ModeId = ConnectionModeIds.Dating, Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now };
        db.ConnectionRequests.Add(request);
        var conversation = new Conversation { Id = Guid.NewGuid(), PairLow = low, PairHigh = high, CreatedAt = now, OriginModeId = ConnectionModeIds.Dating };
        db.Conversations.Add(conversation);
        PhotoAlbum Album(Guid owner, params string[] modes)
        {
            var album = new PhotoAlbum { Id = Guid.NewGuid(), AccountId = owner, Name = "Fictional album", CreatedAt = now, UpdatedAt = now };
            db.PhotoAlbums.Add(album);
            db.PhotoAlbumModes.AddRange(modes.Select(m => new PhotoAlbumMode { AlbumId = album.Id, ModeId = m }));
            return album;
        }
        var dating = Album(sender, ConnectionModeIds.Dating); var friends = Album(sender, ConnectionModeIds.Friends); var theirs = Album(stranger, ConnectionModeIds.Dating);
        db.ExplicitMediaPreferences.Add(new ExplicitMediaPreference { AccountId = recipient, ModeId = ConnectionModeIds.Dating, Receive = true, UpdatedAt = now });
        var folder = Path.Combine(Path.GetTempPath(), "swoovr-album-chat-" + Guid.NewGuid().ToString("N"));
        var store = new LocalMediaStore(folder);
        var bytes = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        async Task<MediaItem> Photo(Guid owner, PhotoAlbum album, bool explicitPhoto, DateTimeOffset? removed = null)
        {
            var item = new MediaItem { Id = Guid.NewGuid(), AccountId = owner, Status = removed is null ? MediaStatus.Passed : MediaStatus.Removed, RemovedAt = removed, CreatedAt = now,
                Sha256 = MediaPolicy.Hash(bytes), UploadSha256 = MediaPolicy.Hash(bytes), Width = 400, Height = 400, Bytes = bytes.Length, KnownContentChecked = true, ScreenedAt = now,
                AlbumId = explicitPhoto ? album.Id : null, AlbumOnly = explicitPhoto, ContentRating = explicitPhoto ? ContentRating.Explicit : ContentRating.Standard };
            item.ObjectKey = MediaKeys.Photo(item.Id);
            await store.PutAsync(item.ObjectKey, bytes, item.ContentType, default);
            db.MediaItems.Add(item);
            db.PhotoAlbumItems.Add(new PhotoAlbumItem { AlbumId = album.Id, MediaId = item.Id, Position = 0 });
            return item;
        }
        var adult = await Photo(sender, dating, true); var standard = await Photo(sender, dating, false); var removedPhoto = await Photo(sender, dating, false, now);
        var notInMode = await Photo(sender, friends, true); var strangers = await Photo(stranger, theirs, false);
        await db.SaveChangesAsync();
        try
        {
            Task<bool> Gate(Guid? album = null) => ExplicitChat.AllowedAsync(db, sender, recipient, default, album);
            Task<bool> InAlbum(PhotoAlbum album, MediaItem item) => db.PhotoAlbumItems.AnyAsync(e => e.AlbumId == album.Id && e.MediaId == item.Id && db.PhotoAlbums.Any(a => a.Id == album.Id && a.AccountId == sender));

            // The gate, case by case.
            check("D466 both ID Verified, switch on, album in that mode: an explicit album photo may be sent", await Gate(dating.Id));
            check("D466 album not in a mode the switch is on for: refused", !await Gate(friends.Id));
            check("D466 someone else's album: refused", !await Gate(theirs.Id));
            async Task WithProfile(Guid who, VerificationStatus status, Func<Task> body)
            {
                await db.MemberProfiles.Where(p => p.AccountId == who).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, status));
                try { await body(); } finally { await db.MemberProfiles.Where(p => p.AccountId == who).ExecuteUpdateAsync(u => u.SetProperty(p => p.IdStatus, VerificationStatus.Verified)); }
            }
            await WithProfile(sender, VerificationStatus.Pending, async () => check("D466 sender not ID Verified: refused", !await Gate(dating.Id)));
            await WithProfile(recipient, VerificationStatus.Pending, async () => check("D466 recipient not ID Verified: refused", !await Gate(dating.Id)));
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, false));
            check("D466 recipient's switch off: refused", !await Gate(dating.Id));
            db.ExplicitMediaPreferences.Add(new ExplicitMediaPreference { AccountId = recipient, ModeId = ConnectionModeIds.Friends, Receive = true, UpdatedAt = now }); await db.SaveChangesAsync();
            check("D466 switch on only for a mode they aren't connected in: refused, even for an album in that mode", !await Gate(dating.Id) && !await Gate(friends.Id));
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, true));
            check("D451 direct chat photos keep their gate (no album)", await Gate());

            // PR 667 review: the final gate on the unsaved message, before the copy and message are committed.
            async Task<DateTimeOffset?> FinalGate(ContentRating rating, Guid album)
            {
                var pending = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = sender, Kind = MessageKind.Photo, SentAt = now };
                await ExplicitChat.RefuseUnlessAllowedAsync(db, pending, recipient, new MediaItem { ContentRating = rating, SourceAlbumId = album }, now, default);
                return pending.ExplicitRefusedAt;
            }
            check("PR 667 final gate: an eligible recipient's explicit album photo is not refused", await FinalGate(ContentRating.Explicit, dating.Id) is null);
            check("PR 667 final gate: the album not in that mode refuses it before it is saved", await FinalGate(ContentRating.Explicit, friends.Id) == now);
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, false));
            check("PR 667 final gate: the switch turned off during the copy refuses it before it is saved", await FinalGate(ContentRating.Explicit, dating.Id) == now);
            check("PR 667 final gate: a standard album photo isn't gated", await FinalGate(ContentRating.Standard, dating.Id) is null);
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, true));
            foreach (var audit in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList()) audit.State = EntityState.Detached;

            // Which photos may be sent from which album.
            check("D466 an approved explicit photo in its own album can be sent from it", AttachmentPolicy.FromAlbum(adult, sender, await InAlbum(dating, adult)));
            check("D466 a standard album photo can be sent", AttachmentPolicy.FromAlbum(standard, sender, await InAlbum(dating, standard)) && AttachmentPolicy.InheritedRating(standard) == ContentRating.Standard);
            check("D466 a removed photo can't", !AttachmentPolicy.FromAlbum(removedPhoto, sender, await InAlbum(dating, removedPhoto)));
            check("D466 someone else's photo or album can't", !AttachmentPolicy.FromAlbum(strangers, sender, await InAlbum(theirs, strangers)));
            check("D466 a photo can't be sent from an album it isn't in", !await InAlbum(dating, notInMode));
            check("D466 a standard album photo needs its album shared in a connected mode", await ExplicitChat.AlbumSharedAsync(db, sender, recipient, dating.Id, default)
                && !await ExplicitChat.AlbumSharedAsync(db, sender, recipient, friends.Id, default) && !await ExplicitChat.AlbumSharedAsync(db, sender, recipient, theirs.Id, default));
            check("D466 albums-only is explicit even if its stored rating said otherwise", AttachmentPolicy.InheritedRating(new MediaItem { AlbumOnly = true }) == ContentRating.Explicit);

            // The chat copy: not screened again, bytes must match, rating inherited.
            using var services = new ServiceCollection().AddSingleton(db).AddSingleton<IMediaStore>(store).BuildServiceProvider();
            var pipeline = new MediaPipeline(services, new PhotoProcessor(), new RefuseScreening(), new MediaSettings(true, null, true), new MediaQueue(), NullLogger<MediaPipeline>.Instance);
            var copy = await pipeline.CopyForChatAsync(adult, dating.Id, conversation.Id, now, default);
            check("D466 the chat copy of an explicit album photo is explicit, published, a chat photo, with its source", copy is { ContentRating: ContentRating.Explicit, Status: MediaStatus.Passed, Purpose: AttachmentPolicy.Purpose, AlbumOnly: false }
                && copy.SourceMediaId == adult.Id && copy.SourceAlbumId == dating.Id && copy.ConversationId == conversation.Id && copy.Id != adult.Id);
            check("D466 the copy is its own object with the same bytes", copy!.ObjectKey == MediaKeys.Photo(copy.Id) && (await store.GetAsync(copy.ObjectKey!, default))!.SequenceEqual(bytes));
            var message = new Message { Id = Guid.NewGuid(), ConversationId = conversation.Id, SenderAccountId = sender, Kind = MessageKind.Photo, SentAt = now, MediaId = copy.Id };
            db.Messages.Add(message); await db.SaveChangesAsync();
            var standardCopy = await pipeline.CopyForChatAsync(standard, dating.Id, conversation.Id, now, default);
            check("D466 a standard album photo's copy is standard", standardCopy is { ContentRating: ContentRating.Standard, Status: MediaStatus.Passed });
            await db.SaveChangesAsync();

            // The invariant, in the database.
            await using (var other = new SwoovrDbContext(options))
            {
                var lowered = await Refused(other.MediaItems.Where(i => i.Id == copy.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ContentRating, ContentRating.Standard)), "Inherited explicit rating");
                check("D466 the database refuses to lower an inherited explicit rating", lowered && await other.MediaItems.AnyAsync(i => i.Id == copy.Id && i.ContentRating == ContentRating.Explicit));
                check("D466 the database refuses to change a copy's source", await Refused(other.MediaItems.Where(i => i.Id == copy.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.SourceMediaId, standard.Id)), "source is fixed"));
                other.MediaItems.Add(new MediaItem { Id = Guid.NewGuid(), AccountId = sender, Status = MediaStatus.Passed, CreatedAt = now, Purpose = AttachmentPolicy.Purpose, ConversationId = conversation.Id,
                    SourceMediaId = adult.Id, SourceAlbumId = dating.Id, ContentRating = ContentRating.Standard });
                check("D466 the database refuses a standard copy of an explicit album photo", await Refused(other.SaveChangesAsync(), "Inherited explicit rating"));
                other.ChangeTracker.Clear();
                check("D466 a standard copy may still be raised to explicit (e.g. after a report)", !await Throws(other.MediaItems.Where(i => i.Id == standardCopy!.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ContentRating, ContentRating.Explicit))));
            }
            await store.PutAsync(notInMode.ObjectKey!, [9, 9, 9], notInMode.ContentType, default);
            check("D466 no copy when the stored bytes don't match the approved photo", await pipeline.CopyForChatAsync(notInMode, friends.Id, conversation.Id, now, default) is null);
            var unchecked_ = new MediaItem { Id = Guid.NewGuid(), AccountId = sender, Status = MediaStatus.Passed, ObjectKey = adult.ObjectKey, Sha256 = adult.Sha256, KnownContentChecked = false };
            check("D466 no copy without a known-content check where one is required", await pipeline.CopyForChatAsync(unchecked_, dating.Id, conversation.Id, now, default) is null);

            // The per-view gate for the copy.
            async Task<bool> Served() { db.ChangeTracker.Clear(); return await ExplicitChat.ServableAsync(db, await db.MediaItems.AsNoTracking().SingleAsync(i => i.Id == copy.Id), default); }
            check("D466 the recipient's link loads while the gate holds", await Served());
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, false));
            check("D466 the recipient turning the switch off stops it loading", !await Served());
            await db.ExplicitMediaPreferences.Where(p => p.AccountId == recipient && p.ModeId == ConnectionModeIds.Dating).ExecuteUpdateAsync(u => u.SetProperty(p => p.Receive, true));
            await db.PhotoAlbumModes.Where(m => m.AlbumId == dating.Id).ExecuteDeleteAsync();
            check("D466 the album leaving the mode stops it loading", !await Served());
            db.PhotoAlbumModes.Add(new PhotoAlbumMode { AlbumId = dating.Id, ModeId = ConnectionModeIds.Dating }); await db.SaveChangesAsync();
            check("D466 back in the mode, it loads again", await Served());
            await WithProfile(sender, VerificationStatus.Pending, async () => check("D466 the sender's ID lapsing stops it loading", !await Served()));
            await db.ConnectionRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.EndedAt, now));
            check("D466 a disconnection in that mode stops it loading", !await Served());
            await db.ConnectionRequests.Where(r => r.Id == request.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.EndedAt, (DateTimeOffset?)null));
            db.Blocks.Add(new Block { BlockerAccountId = recipient, BlockedAccountId = sender, CreatedAt = now }); await db.SaveChangesAsync();
            check("D466 a block stops it loading", !await Served());
            await db.Blocks.Where(b => b.BlockerAccountId == recipient).ExecuteDeleteAsync();
            await db.Messages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(u => u.SetProperty(m => m.ExplicitRefusedAt, now));
            check("D466 a message refused at delivery never loads", !await Served());
        }
        finally
        {
            db.ChangeTracker.Clear();
            await db.Messages.Where(m => m.ConversationId == conversation.Id).ExecuteDeleteAsync();
            await db.MediaItems.Where(i => i.AccountId == sender || i.AccountId == stranger).ExecuteDeleteAsync();
            await db.Accounts.Where(a => a.Id == sender || a.Id == recipient || a.Id == stranger).ExecuteDeleteAsync();
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static async Task<bool> Throws(Task task) { try { await task; return false; } catch (Exception) { return true; } }

    /// <summary>Refused by the guard itself (its message), not by some other constraint.</summary>
    private static async Task<bool> Refused(Task task, string guard)
    {
        try { await task; return false; }
        catch (Exception exception) { for (Exception? e = exception; e is not null; e = e.InnerException) if (e.Message.Contains(guard, StringComparison.Ordinal)) return true; return false; }
    }

    private sealed class RefuseScreening : IMediaScreening
    {
        public string Name => "never";
        public Task<ScreeningResponse> ScreenAsync(byte[] image, CancellationToken cancellationToken) => throw new InvalidOperationException("An album copy is never screened again.");
    }
}
