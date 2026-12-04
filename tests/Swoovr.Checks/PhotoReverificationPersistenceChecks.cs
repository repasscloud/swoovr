using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Notifications;
using Swoovr.Api.Verification;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 836 (D546) on real PostgreSQL, fictional adults only, in a database of its own (the retention sweep is global):
/// expiry at the end of the grace period (switch on only), replacement (verifying again closes the request), failure (a
/// refused photo leaves the request open and the badge until the due time), a photo waiting or an appeal waiting holds the
/// badge, a badge that ended some other way closes the request, one open request and one open flag, flags close when their
/// photo leaves, closed rows go after 24 months, the member's own view, the private centre lines, export and deletion.
/// </summary>
static class PhotoReverificationPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_reverify_" + Guid.NewGuid().ToString("N");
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
        var start = new DateTimeOffset(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);
        var due = start + PhotoReverificationPolicy.Grace;
        Guid lapse = Guid.NewGuid(), again = Guid.NewGuid(), refused = Guid.NewGuid(), appeal = Guid.NewGuid(), changed = Guid.NewGuid(), waiting = Guid.NewGuid(),
            staff = Guid.NewGuid(), other = Guid.NewGuid();
        var photos = new Dictionary<Guid, Guid>();
        IConfiguration Config(bool on) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { [PhotoVerificationEndpoints.Switch] = "true", [PhotoReverificationEndpoints.Switch] = on ? "true" : "false" }).Build();

        await using (var db = new SwoovrDbContext(options))
        {
            void Member(Guid id, string label, bool verified = true)
            {
                db.Accounts.Add(new Account { Id = id, Realm = AccountRealm.Members, Issuer = "https://issuer.example.test", Subject = Guid.NewGuid().ToString(), Status = AccountStatus.Active,
                    Email = $"fictional-reverify-{id:N}@example.test", CreatedAt = start.AddDays(-200), LastSeenAt = start });
                db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional " + label, AgeStatus = AgeStatus.Attested,
                    OnboardingCompletedAt = start.AddDays(-200), PhotoStatus = verified ? VerificationStatus.Verified : VerificationStatus.NotStarted,
                    PhotoCheckedAt = verified ? start.AddDays(-100) : null, PhotoVerifiedUntil = verified ? PhotoVerificationPolicy.Until(start.AddDays(-100)) : null });
                var photo = Guid.NewGuid(); photos[id] = photo;
                db.MediaItems.Add(new MediaItem { Id = photo, AccountId = id, Status = MediaStatus.Passed, CreatedAt = start.AddDays(-150) });
                if (verified) db.PhotoVerificationMatches.Add(new PhotoVerificationMatch { AccountId = id, MediaId = photo, VerifiedAt = start.AddDays(-100) });
            }
            Member(lapse, "lapses"); Member(again, "verifies again"); Member(refused, "refused"); Member(appeal, "appeals"); Member(changed, "changed photo");
            Member(waiting, "photo waiting"); Member(staff, "staff", verified: false); Member(other, "other", verified: false);
            foreach (var id in new[] { lapse, again, refused, appeal, changed, waiting })
                db.PhotoReverificationRequests.Add(new PhotoReverificationRequest { Id = Guid.NewGuid(), AccountId = id, ReasonCode = "photos-may-be-outdated", RequestedBy = staff,
                    RequestedAt = start, DueAt = due, State = ReverificationState.Open });
            await db.SaveChangesAsync();
        }

        await using (var db = new SwoovrDbContext(options))
        {
            db.PhotoReverificationRequests.Add(new PhotoReverificationRequest { Id = Guid.NewGuid(), AccountId = lapse, ReasonCode = "other", RequestedBy = staff, RequestedAt = start,
                DueAt = due, State = ReverificationState.Open });
            var refusedTwice = false; try { await db.SaveChangesAsync(); } catch (DbUpdateException) { refusedTwice = true; }
            check("D546 one open request per member (database)", refusedTwice);
        }

        // The member's own view: the request in member words, the badge still standing.
        await using (var db = new SwoovrDbContext(options))
        {
            var profile = await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == lapse);
            var view = await PhotoVerificationEndpoints.ViewAsync(db, Config(true), profile, start.AddDays(1), default);
            check("D546 the member sees the request privately, with the due time and one appeal, while still verified",
                view is { State: "verified", Reverification: { CanAppeal: true, Appeal: null } r } && r.DueAt == due && r.Reason == PhotoReverificationPolicy.Reasons["photos-may-be-outdated"]);
            var off = await PhotoVerificationEndpoints.ViewAsync(db, Config(false), profile, start.AddDays(1), default);
            check("D546 with the switch off the member sees nothing new", off is { State: "verified", Reverification: null });
        }

        // Failure: a refused photo leaves the request open; the member sees the refusal with the request.
        await using (var db = new SwoovrDbContext(options))
        {
            db.PhotoVerificationAttempts.Add(new PhotoVerificationAttempt { Id = Guid.NewGuid(), AccountId = refused, Code = "FC01", WrittenDate = DateOnly.FromDateTime(start.UtcDateTime),
                IssuedAt = start.AddDays(1), SubmittedAt = start.AddDays(1), DecidedAt = start.AddDays(2), State = PhotoCheckState.Rejected, Reason = "other" });
            db.PhotoVerificationAttempts.Add(new PhotoVerificationAttempt { Id = Guid.NewGuid(), AccountId = waiting, Code = "FC02", WrittenDate = DateOnly.FromDateTime(start.UtcDateTime),
                IssuedAt = start.AddDays(13), SubmittedAt = start.AddDays(13), State = PhotoCheckState.Submitted });
            // The appeal: sent before the due time, still waiting.
            var request = await db.PhotoReverificationRequests.SingleAsync(r => r.AccountId == appeal);
            (request.AppealText, request.AppealedAt, request.AppealStatus) = ("Fictional: these are recent.", start.AddDays(3), ReverificationAppeal.Pending);
            // Replacement: the member changed a verified photo, so the badge already ended.
            await db.MemberProfiles.Where(p => p.AccountId == changed).ExecuteUpdateAsync(u => u.SetProperty(p => p.PhotoStatus, VerificationStatus.Expired).SetProperty(p => p.PhotoVerifiedUntil, (DateTimeOffset?)null));
            await db.SaveChangesAsync();
            var profile = await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == refused);
            var view = await PhotoVerificationEndpoints.ViewAsync(db, Config(true), profile, start.AddDays(3), default);
            check("D546 failure: a refused photo shows as refused, with the request still open", view is { State: "rejected", Reverification: not null });
            var appealView = await PhotoVerificationEndpoints.ViewAsync(db, Config(true), await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == appeal), start.AddDays(4), default);
            check("D546 appeal: one only, shown as waiting", appealView.Reverification is { Appeal: "pending", CanAppeal: false });
        }

        // Verifying again: an approval closes the request (the decision endpoint calls this with the approval).
        await using (var db = new SwoovrDbContext(options))
        {
            await PhotoReverificationEndpoints.ReverifiedAsync(db, again, staff, start.AddDays(5), default);
            await db.SaveChangesAsync();
            check("D546 verifying again closes the request, audited",
                await db.PhotoReverificationRequests.AnyAsync(r => r.AccountId == again && r.State == ReverificationState.Reverified && r.ClosedAt == start.AddDays(5))
                && await db.AuditEntries.AnyAsync(a => a.Action == "verification.photoVerified.reverified" && a.TargetId == again.ToString()));
        }

        async Task<MemberProfile> Profile(Guid id) { await using var db = new SwoovrDbContext(options); return await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == id); }
        async Task<ReverificationState> State(Guid id)
        {
            await using var db = new SwoovrDbContext(options);
            return await db.PhotoReverificationRequests.Where(r => r.AccountId == id).OrderByDescending(r => r.RequestedAt).Select(r => r.State).FirstAsync();
        }
        async Task<int> Retain(DateTimeOffset at, bool on = true) { await using var db = new SwoovrDbContext(options); return await PhotoReverificationEndpoints.RetainAsync(db, Config(on), at, default); }

        check("D546 nothing lapses before the due time", await Retain(due.AddMinutes(-1)) == 0 && (await Profile(lapse)).PhotoStatus == VerificationStatus.Verified);
        check("D546 a badge that ended some other way (a changed photo) closes the request as ended", await State(changed) == ReverificationState.Ended);
        check("D546 the switch off: nothing lapses at the due time", await Retain(due, on: false) == 0 && (await Profile(lapse)).PhotoStatus == VerificationStatus.Verified);
        var lapsed = await Retain(due);
        check("D546 expiry: at the due time the badge ends (2: no answer, and a refused photo)", lapsed == 2
            && (await Profile(lapse)) is { PhotoStatus: VerificationStatus.Expired, PhotoVerifiedUntil: null } && await State(lapse) == ReverificationState.Lapsed
            && (await Profile(refused)).PhotoStatus == VerificationStatus.Expired);
        check("D546 an appeal waiting holds the badge", (await Profile(appeal)).PhotoStatus == VerificationStatus.Verified && await State(appeal) == ReverificationState.Open);
        check("D546 a photo sent in time is decided first", (await Profile(waiting)).PhotoStatus == VerificationStatus.Verified && await State(waiting) == ReverificationState.Open);
        check("D546 verified again: the badge stays", (await Profile(again)).PhotoStatus == VerificationStatus.Verified);
        await using (var db = new SwoovrDbContext(options))
        {
            check("D546 expiry removes the matched photos (no per-photo verified mark is left)", !await db.PhotoVerificationMatches.AnyAsync(m => m.AccountId == lapse)
                && await db.PhotoVerificationMatches.AnyAsync(m => m.AccountId == again));
            check("D546 expiry is audited by the system", await db.AuditEntries.AnyAsync(a => a.Action == "verification.photoVerified.reverification-lapsed" && a.TargetId == lapse.ToString() && a.ActorAccountId == null));
            var ended = await db.Notifications.Where(n => n.AccountId == lapse && n.Kind == NotificationKind.PhotoVerified).ToListAsync();
            check("D546 the member alone is told, privately (no actor, ids only)", ended.Count == 1 && ended[0].ActorAccountId == null
                && PhotoReverificationEndpoints.NotificationTitle(ended[0].DedupeKey) is { } line && line.Contains("badge has ended")
                && !await db.Notifications.AnyAsync(n => n.AccountId != lapse && n.AccountId != refused && n.Kind == NotificationKind.PhotoVerified));
            var centre = await NotificationEndpoints.CentreAsync(db, lapse, false, due.AddHours(1), default);
            check("D546 the centre shows the ended line", centre.Items.Any(i => i.Title == PhotoReverificationEndpoints.NotificationTitle(ended[0].DedupeKey)));
        }
        check("D546 idempotent: a second run changes nothing", await Retain(due.AddHours(1)) == 0);

        // An upheld appeal moves the due time; with no new photo the badge then lapses.
        await using (var db = new SwoovrDbContext(options))
        {
            var request = await db.PhotoReverificationRequests.SingleAsync(r => r.AccountId == appeal && r.State == ReverificationState.Open);
            (request.AppealStatus, request.AppealDecidedAt, request.AppealDecidedBy, request.DueAt) = (ReverificationAppeal.Upheld, due.AddDays(1), other, due.AddDays(8));
            await db.SaveChangesAsync();
        }
        check("D546 upheld appeal: not before the moved due time", await Retain(due.AddDays(7)) == 0 && (await Profile(appeal)).PhotoStatus == VerificationStatus.Verified);
        check("D546 upheld appeal: lapses at the moved due time", await Retain(due.AddDays(8)) == 1 && await State(appeal) == ReverificationState.Lapsed);

        // Moderation: one open staff flag per photo; it closes when the photo leaves or is decided.
        await using (var db = new SwoovrDbContext(options))
        {
            db.MediaReviewFlags.Add(new MediaReviewFlag { Id = Guid.NewGuid(), MediaId = photos[waiting], AccountId = waiting, Reason = "outdated", FlaggedBy = staff, FlaggedAt = start });
            db.MediaReviewFlags.Add(new MediaReviewFlag { Id = Guid.NewGuid(), MediaId = photos[other], AccountId = other, Reason = "misleading", FlaggedBy = staff, FlaggedAt = start });
            await db.SaveChangesAsync();
            db.MediaReviewFlags.Add(new MediaReviewFlag { Id = Guid.NewGuid(), MediaId = photos[waiting], AccountId = waiting, Reason = "misleading", FlaggedBy = staff, FlaggedAt = start });
            var refusedTwice = false; try { await db.SaveChangesAsync(); } catch (DbUpdateException) { refusedTwice = true; }
            check("D546 one open flag per photo (database)", refusedTwice);
        }
        await using (var db = new SwoovrDbContext(options))
        {
            await PhotoReverificationEndpoints.ResolveFlagsAsync(db, photos[waiting], "kept", staff, start.AddDays(1), default);
            await db.SaveChangesAsync();
            await db.MediaItems.Where(i => i.Id == photos[other]).ExecuteUpdateAsync(u => u.SetProperty(i => i.RemovedAt, start.AddDays(2)));
        }
        await Retain(due.AddDays(9));
        await using (var db = new SwoovrDbContext(options))
        {
            check("D546 a decision closes the flag with its outcome", await db.MediaReviewFlags.AnyAsync(f => f.MediaId == photos[waiting] && f.Outcome == "kept" && f.ResolvedBy == staff));
            check("D546 a flag on a photo that left the profile closes", await db.MediaReviewFlags.AnyAsync(f => f.MediaId == photos[other] && f.Outcome == "closed" && f.ResolvedAt != null));
        }

        // Export: the member's own requests in member words, never who asked; deletion takes everything.
        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == appeal), due.AddDays(10), default));
            check("D546 the export lists the request, the appeal and its outcome, in member words",
                export.Contains("\"photoReverification\"") && export.Contains("Fictional: these are recent.") && export.Contains("\"appealOutcome\":\"upheld\"")
                && export.Contains("\"state\":\"lapsed\"") && export.Contains(JsonSerializer.Serialize(PhotoReverificationPolicy.Reasons["photos-may-be-outdated"]).Trim('"')));
            check("D546 the export never names who asked", !export.Contains(staff.ToString()) && !export.Contains(other.ToString()) && !export.Contains("photos-may-be-outdated\""));
        }

        // Retention: closed requests and resolved flags go 24 months after closing; open ones stay.
        await Retain(due.AddDays(9) + PhotoReverificationPolicy.ClosedRetention);
        await using (var db = new SwoovrDbContext(options))
        {
            var closedAccounts = new[] { lapse, again, refused, appeal, changed };
            check("D546 closed requests and resolved flags go 24 months after closing",
                !await db.PhotoReverificationRequests.AnyAsync(r => closedAccounts.Contains(r.AccountId)) && !await db.MediaReviewFlags.AnyAsync());
            check("D546 the request still open then stays until it closes (it ends with the badge, not by age)",
                await db.PhotoReverificationRequests.AnyAsync(r => r.AccountId == waiting));
            db.MediaReviewFlags.Add(new MediaReviewFlag { Id = Guid.NewGuid(), MediaId = photos[waiting], AccountId = waiting, Reason = "outdated", FlaggedBy = staff, FlaggedAt = start });
            await db.SaveChangesAsync();
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == waiting));
            await db.SaveChangesAsync();
            check("D546 requests and flags go with the account", !await db.PhotoReverificationRequests.AnyAsync(r => r.AccountId == waiting) && !await db.MediaReviewFlags.AnyAsync(f => f.AccountId == waiting));
        }
    }
}
