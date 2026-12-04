using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;
using static Swoovr.Api.Accounts.AccountEndpoints;

namespace Swoovr.Api.Profiles;

/// <summary>#90: hourly limits on searches and filter changes, so repeated queries can't narrow down where anyone lives.</summary>
public static class Searches
{
    /// <summary>Records one event of the kind ("search" or "filter"), or returns the 429 refusal once the hour's limit is used.</summary>
    public static async Task<IResult?> LimitedAsync(SwoovrDbContext db, Guid account, string kind, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var limit = kind == "filter" ? LocationPrivacy.FilterChangesPerHour : LocationPrivacy.SearchesPerHour;
        var recent = await db.SearchEvents.CountAsync(e => e.AccountId == account && e.Kind == kind && e.At > now - LocationPrivacy.Window, cancellationToken);
        if (!LocationPrivacy.Allowed(recent, limit))
            return Problem(StatusCodes.Status429TooManyRequests, ProblemCodes.SearchLimit,
                kind == "filter" ? "You've changed your filters a lot in the last hour. Try again later." : "You've searched a lot in the last hour. Try again later.");
        db.SearchEvents.Add(new SearchEvent { AccountId = account, Kind = kind, At = now });
        await db.SaveChangesAsync(cancellationToken);
        return null;
    }
}

/// <summary>
/// Profile versions (#91, policy §6): what others can see of a member, per mode, captured whenever it changes, so a
/// moderator sees the version visible when a report was made and a legal hold can preserve them.
/// </summary>
public static class ProfilePrivacy
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Snapshots the core profile and every mode setting whose public presentation changed since its latest version.</summary>
    /// <param name="origin">Issue 835 (D542): who made the change. Only a member's own meaningful change stamps
    /// <see cref="MemberProfile.PublicContentUpdatedAt"/> and settles a pending review reminder.</param>
    public static async Task CaptureAsync(SwoovrDbContext db, Guid account, DateTimeOffset now, ProfileChangeOrigin origin, CancellationToken cancellationToken)
    {
        var profile = await db.MemberProfiles.FindAsync([account], cancellationToken);
        if (profile is null) return;
        // D424 (#530): a matched public profile photo that changed ends Photo Verified, before the snapshot records the badge.
        await Verification.PhotoVerificationEndpoints.InvalidateAsync(db, account, now, cancellationToken);
        var modes = await db.MemberModes.Where(m => m.AccountId == account).ToListAsync(cancellationToken);
        var chips = await (from i in db.MemberModeIntentions join o in db.ModeIntentions on i.IntentionId equals o.Id
                           where i.AccountId == account select new { i.ModeId, o.Label }).ToListAsync(cancellationToken);
        // D203: the photos shown, by id and SHA-256 of the stored image (the main photo in core, each mode's own in the mode).
        var limit = (await Media.MediaEndpoints.LimitsAsync(db, [account], now, cancellationToken)).GetValueOrDefault(account, MediaPolicy.ModeLimit(PlanTier.Free));
        var photos = (await (from p in db.MediaPlacements join i in db.MediaItems on p.MediaId equals i.Id
                             where p.AccountId == account && p.Scope != MediaPolicy.Main && i.Status == MediaStatus.Passed && i.RemovedAt == null && !i.AlbumOnly
                             orderby p.Position select new { p.Scope, i.Id, i.Sha256, p.IsMain, i.Caption }).ToListAsync(cancellationToken))
            // D463 (PR 649 review): each photo's caption too, so a caption-only change is a new version and a reported caption
            // stays recoverable after it's edited or cleared.
            .GroupBy(p => p.Scope).ToDictionary(g => g.Key, g => g.Take(limit).Select(p => new { p.Id, Sha256 = Convert.ToHexStringLower(p.Sha256), p.IsMain, p.Caption }).ToList());
        var snapshots = new List<(string Mode, object Content)>
            // Issue 389 (D382): the text picture is public too; without one the snapshot keeps its earlier shape (and hash).
            { (ProfileVersions.Core, profile.PictureText is null ? (object)new { profile.DisplayName, profile.About } : new { profile.DisplayName, profile.About, profile.PictureText }) };
        // Issue 763 (PR 781 review): an official bot's public details are part of its core snapshot, so a reported headline, bio
        // or description stays recoverable after an Admin edits it. Only when a bot has details, so earlier snapshots keep their hash.
        if (profile.Bot && await db.BotProfileDetails.AnyAsync(d => d.AccountId == account, cancellationToken)
            && await Accounts.BotProfileEndpoints.PublicAsync(db, profile, cancellationToken) is { } bot)
            snapshots[0] = (ProfileVersions.Core, new { profile.DisplayName, profile.About, profile.PictureText, Bot = bot });
        // Issue 448 (D457): the details published in each mode, as shown. Only when there are some, so earlier snapshots keep their hash.
        var details = await db.ProfileAttributeValues.Where(v => v.AccountId == account).OrderBy(v => v.AttributeId).ToListAsync(cancellationToken);
        // D525 (Q208): the voice introduction heard in each mode the member chose for it (id, SHA-256 and written introduction),
        // only when there is one, so earlier snapshots keep their hash.
        // PR 870 review: only while the switch is on, because only then does anyone hear it.
        var voiceModes = Media.VoiceIntroEndpoints.Enabled(db) ? await db.VoiceIntroModes.Where(v => v.AccountId == account).Select(v => v.ModeId).ToListAsync(cancellationToken) : [];
        var voice = voiceModes.Count == 0 ? null : await db.MediaItems.Where(i => i.AccountId == account && i.Purpose == VoiceIntroPolicy.Purpose && i.Status == MediaStatus.Passed && i.RemovedAt == null)
            .OrderByDescending(i => i.CreatedAt).Select(i => new { i.Id, i.Sha256, i.Caption }).FirstOrDefaultAsync(cancellationToken);
        object ModeSnapshot(MemberMode m)
        {
            var content = ModeContent(m);
            if (voice is null || !voiceModes.Contains(m.ModeId)) return content;
            var node = (System.Text.Json.Nodes.JsonObject)JsonSerializer.SerializeToNode(content, Json)!;
            node["voice"] = JsonSerializer.SerializeToNode(new { voice.Id, Sha256 = Convert.ToHexStringLower(voice.Sha256), Text = voice.Caption }, Json);
            return node;
        }
        object ModeContent(MemberMode m)
        {
            var shown = details.Select(d => (d.AttributeId, Labels: ProfileAttributes.Shown(d, m.ModeId))).Where(d => d.Labels is not null)
                .Select(d => new { Detail = d.AttributeId, Values = d.Labels }).ToList();
            var basic = new
            {
                m.Enabled, m.Visible, m.DisplayName, ShownName = ModePrivacy.DisplayName(m.DisplayName, profile.DisplayName), ModeAbout = m.About, ShareCoreAbout = m.ShareCoreAbout == true,
                ShownAbout = ModePrivacy.About(m.About, profile.About, m.ShareCoreAbout),
                Intentions = chips.Where(c => c.ModeId == m.ModeId).Select(c => c.Label).Order().ToList(),
                MainPhoto = photos.GetValueOrDefault(m.ModeId)?.FirstOrDefault(p => p.IsMain),
                Photos = photos.GetValueOrDefault(m.ModeId) ?? [],
            };
            return shown.Count == 0 ? basic : new
            {
                basic.Enabled, basic.Visible, basic.DisplayName, basic.ShownName, basic.ModeAbout, basic.ShareCoreAbout, basic.ShownAbout, basic.Intentions, basic.MainPhoto, basic.Photos,
                Details = shown,
            };
        }
        snapshots.AddRange(modes.Select(m => (m.ModeId, ModeSnapshot(m))));
        var latest = (await db.ProfileVersions.Where(v => v.AccountId == account).ToListAsync(cancellationToken))
            .GroupBy(v => v.ModeId).ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.CapturedAt).First());
        var meaningful = false;
        // PR 912 review: the text picture is seen only where a visible mode shows no photos (PersonPanel draws it only for an
        // empty gallery), so a text-picture edit counts only then.
        var pictureTextShown = modes.Any(m => m.Enabled && m.Visible && photos.GetValueOrDefault(m.ModeId) is not { Count: > 0 });
        foreach (var (mode, content) in snapshots)
        {
            var json = JsonSerializer.Serialize(content, Json);
            var hash = ProfileVersions.Hash(json);
            var before = latest.GetValueOrDefault(mode);
            if (!ProfileVersions.Changed(before, hash)) continue;
            db.ProfileVersions.Add(new ProfileVersion { Id = Guid.NewGuid(), AccountId = account, ModeId = mode, CapturedAt = now, ContentJson = json, Sha256 = hash, Origin = origin });
            // D542: a bot's profile is an Admin's, never a member's update.
            meaningful |= origin == ProfileChangeOrigin.Member && !profile.Bot && ProfileShownChange.Meaningful(mode, before?.ContentJson, json, pictureTextShown);
        }
        if (meaningful) await StampAsync(db, profile, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Issue 835 (D542): the member made a meaningful change to what others see. Records the time (private to them) and
    /// settles any review reminder still unread, and any reminder push awaiting a retry, so an update suppresses it at once. Unsaved.
    /// </summary>
    public static async Task StampAsync(SwoovrDbContext db, MemberProfile profile, DateTimeOffset now, CancellationToken cancellationToken)
    {
        profile.PublicContentUpdatedAt = now;
        foreach (var reminder in await db.Notifications.Where(n => n.AccountId == profile.AccountId && n.Kind == NotificationKind.ProfileReminder && n.ReadAt == null)
                     .ToListAsync(cancellationToken))
            reminder.ReadAt = now;
        // PR 912 review round 4: a reminder push still waiting on a provider retry would arrive after the update, so it is
        // suppressed here (email is sent once and never retried).
        foreach (var pending in await db.NotificationDeliveries.Where(d => d.Channel == "push" && (d.Status == "retry" || d.Status == "deferred")
                         && db.Notifications.Any(n => n.Id == d.NotificationId && n.AccountId == profile.AccountId && n.Kind == NotificationKind.ProfileReminder))
                     .ToListAsync(cancellationToken))
            (pending.Status, pending.NextAttemptAt) = ("suppressed", null);
    }

    /// <summary>
    /// Issue 835 (D542, PR 912 review round 3): stamps a member's change only where others could see it: one of their
    /// modes (any mode, or one of <paramref name="modes"/>) enabled and visible, and never for a bot. Returns whether it
    /// stamped. Unsaved.
    /// </summary>
    public static async Task<bool> StampIfShownAsync(SwoovrDbContext db, Guid account, IReadOnlyCollection<string>? modes, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var shown = db.MemberModes.Where(m => m.AccountId == account && m.Enabled && m.Visible);
        if (modes is not null) shown = shown.Where(m => modes.Contains(m.ModeId));
        if (!await shown.AnyAsync(cancellationToken) || await db.MemberProfiles.FindAsync([account], cancellationToken) is not { Bot: false } profile) return false;
        await StampAsync(db, profile, now, cancellationToken);
        return true;
    }

    public static void Map(WebApplication app)
    {
        // #91: the profile as others could see it when the case's reports were made. Same access as the case itself.
        app.MapGet("/api/admin/cases/{id:guid}/profile-at-report", async (Guid id, ClaimsPrincipal user, AccountResolver accounts, CancellationToken cancellationToken) =>
        {
            var (current, denied) = await AdminEndpoints.StaffAsync(user, accounts, AccountRole.Support, cancellationToken);
            if (denied is not null) return denied;
            var db = accounts.Db!;
            var item = await db.ModerationCases.FindAsync([id], cancellationToken);
            if (item is null || item.Queue == CaseQueue.Admin && current!.StaffRole != AccountRole.Admin) return Results.NotFound();
            var reportedAt = await db.Reports.Where(r => r.CaseId == id).Select(r => (DateTimeOffset?)r.CreatedAt).MinAsync(cancellationToken) ?? item.CreatedAt;
            var versions = await db.ProfileVersions.Where(v => v.AccountId == item.SubjectAccountId && v.CapturedAt <= reportedAt).ToListAsync(cancellationToken);
            Audit.Record(db, DateTimeOffset.UtcNow, current!.Account!.Id, "account", "case.profile-viewed", "moderation-case", id.ToString());
            await db.SaveChangesAsync(cancellationToken);
            return Results.Ok(new ProfileAtReport(reportedAt, ProfileVersions.VisibleAt(versions, reportedAt)
                .Select(v => new ProfileVersionView(v.ModeId, v.CapturedAt, v.ContentJson, Convert.ToHexStringLower(v.Sha256))).ToList()));
        }).RequireAuthorization();
    }
}
