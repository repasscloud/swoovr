using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Accounts;

/// <summary>
/// The member's data export (Q43 rules 21–25, Q64, D172), built when downloaded and never stored. Only what is theirs:
/// other members appear by display name only (as the member already sees them), never their private fields; reports
/// about the member, who filed them, staff notes, staff ids and internal market ids are left out. Deleted messages
/// appear as deleted, without text. Format: JSON, documented in docs/delivery/VALIDATION.md (slice V).
/// </summary>
public static class DataExportBuilder
{
    private const string DeletedMember = "Deleted member";

    public static async Task<object> BuildAsync(SwoovrDbContext db, Account account, DateTimeOffset now, CancellationToken cancellationToken,
        VerifiedIdentityFields? verifiedIdentity = null, IReadOnlyList<object>? photos = null, IReadOnlyList<object>? chatPhotos = null, object? meetingSafety = null,
        IReadOnlyList<Swoovr.Contracts.DobHistoryView>? dateOfBirthHistory=null,IReadOnlyList<object>? contactChangeEvidence=null,Swoovr.Api.Profiles.RestrictedDetails? restricted=null)
    {
        var id = account.Id;
        var adviceAcknowledgement = await AdviceAcknowledgements.ReadAsync(db,id,cancellationToken);
        var profile = await db.MemberProfiles.FindAsync([id], cancellationToken);
        var identity = await db.MemberIdentities.FindAsync([id], cancellationToken);
        // Issue 835 (D542): the member's "Profile review reminders" choice (no row means the default, on).
        var profileReminders = await db.NotificationSettings.AsNoTracking().Where(n => n.AccountId == id).Select(n => (bool?)n.ProfileReminders).SingleOrDefaultAsync(cancellationToken) ?? true;
        // Issue 831 (D545): the member's "Reminders while I'm away" choice (no row means the default, on).
        var awayReminders = await db.NotificationSettings.AsNoTracking().Where(n => n.AccountId == id).Select(n => (bool?)n.InactivityReminders).SingleOrDefaultAsync(cancellationToken) ?? true;
        var awaySent = (await db.Notifications.AsNoTracking().Where(n => n.AccountId == id && n.Kind == NotificationKind.InactivityReminder).OrderBy(n => n.CreatedAt)
            .Select(n => new { n.CreatedAt, n.DedupeKey }).ToListAsync(cancellationToken))
            .Select(n => new { sentAt = n.CreatedAt, daysAway = n.DedupeKey == null ? null : n.DedupeKey[(n.DedupeKey.LastIndexOf(':') + 1)..] }).ToList();
        var home = profile?.HomeGeoNameId is { } homeId ? await db.GeoCities.FindAsync([homeId], cancellationToken) : null;
        var chips = await (from c in db.MemberModeIntentions join i in db.ModeIntentions on c.IntentionId equals i.Id
                           where c.AccountId == id select new { c.ModeId, i.Label }).ToListAsync(cancellationToken);
        var modes = (await db.MemberModes.Where(m => m.AccountId == id).ToListAsync(cancellationToken))
            .Select(m => new { mode = m.ModeId, m.Enabled, m.Visible, m.DisplayName, m.RequestsPausedAt, m.PausedAt, intentions = chips.Where(c => c.ModeId == m.ModeId).Select(c => c.Label).ToList(), m.UpdatedAt });
        var filters = (await db.ModeFilters.Where(f => f.AccountId == id).ToListAsync(cancellationToken))
            .Select(f => new { mode = f.ModeId, f.MinAge, f.MaxAge, f.RequiredChips, f.RequiredMatch, f.ExcludedChips, f.IdVerifiedOnly, f.PhotoVerifiedOnly, f.AvailableNow, f.Visitors, f.MaxDistanceKm, f.Sort,
                // D472 (#682): the member's own detail criteria, as saved (detail and option ids).
                detailFilters = DetailFilterPolicy.Parse(f.DetailCriteria).Select(c => new { c.Detail, c.Mode, c.Options }).ToList(),
                // D536 (#834): the member's own setting only; never who they declined (that is in their requests).
                f.HideDeclined,
                // Issue 830 (D544): the member's activity filter (null is All).
                f.Activity });
        // D538 (#837): the member's filter presets, with the saved values as stored.
        var filterPresets = (await db.FilterPresets.Where(p => p.AccountId == id).OrderBy(p => p.ModeId).ThenBy(p => p.CreatedAt).ToListAsync(cancellationToken))
            .Select(p => new { mode = p.ModeId, p.Name, filters = System.Text.Json.JsonDocument.Parse(p.Snapshot).RootElement.Clone(), p.SchemaVersion, p.CreatedAt, p.UpdatedAt }).ToList();
        var trips = await (from t in db.Trips join c in db.GeoCities on t.GeoNameId equals c.GeoNameId
                           where t.AccountId == id orderby t.Arrival
                           select new { city = c.Name, country = c.CountryName, t.Arrival, t.Departure, t.Visible, t.CancelledAt, t.ArrivedAt, t.CreatedAt }).ToListAsync(cancellationToken);

        var names = await NamesAsync(db, id, cancellationToken);
        var namedAccounts = names.Keys.ToList();
        var modeNames = await db.MemberModes.Where(m => namedAccounts.Contains(m.AccountId)).ToListAsync(cancellationToken);
        string Name(Guid other, string? mode = null) => names.TryGetValue(other, out var publicName)
            ? ModePrivacy.DisplayName(modeNames.FirstOrDefault(m => m.AccountId == other && m.ModeId == mode)?.DisplayName, publicName) ?? DeletedMember
            : DeletedMember;
        var requests = (await db.ConnectionRequests.Where(r => r.FromAccountId == id || r.ToAccountId == id).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken))
            // D533 (issue 838): the member's own introductions always; one they received only while it's still shown to them (pending).
            .Select(r => new { direction = r.FromAccountId == id ? "sent" : "received", with = Name(r.FromAccountId == id ? r.ToAccountId : r.FromAccountId, r.ModeId),
                mode = r.ModeId, r.Status, r.CreatedAt, r.AnsweredAt, introduction = r.FromAccountId == id ? r.Introduction : RequestIntroductionPolicy.Shown(r) });
        var blocks = (await db.Blocks.Where(b => b.BlockerAccountId == id).ToListAsync(cancellationToken)).Select(b => new { person = Name(b.BlockedAccountId) });
        // Issue 572 (D448): the members you saved, and when.
        var favourites = (await db.MemberFavourites.Where(f => f.AccountId == id).OrderBy(f => f.CreatedAt).ToListAsync(cancellationToken)).Select(f => new { person = Name(f.TargetAccountId), savedAt = f.CreatedAt });

        var conversations = await db.Conversations.Where(c => c.PairLow == id || c.PairHigh == id).OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        var conversationIds = conversations.Select(c => c.Id).ToList();
        var messages = (await db.Messages.Where(m => conversationIds.Contains(m.ConversationId)).OrderBy(m => m.SentAt).ThenBy(m => m.Kind == MessageKind.System).ToListAsync(cancellationToken))
            .ToLookup(m => m.ConversationId);
        // #41: photo messages appear as they do in the chat: the member's own with their state, the other person's once passed.
        var mediaIds = messages.SelectMany(g => g).Where(m => m.MediaId is not null).Select(m => m.MediaId!.Value).ToList();
        var media = await db.MediaItems.Where(i => mediaIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);
        // Issue 545: the member's meet-up plans, each with its state (the note is in the chat's messages).
        var meetups = (await db.Meetups.Where(m => conversationIds.Contains(m.ConversationId)).OrderBy(m => m.CreatedAt).ToListAsync(cancellationToken))
            .ToLookup(m => m.ConversationId);
        var chats = conversations.Select(c => new
        {
            with = Name(c.PairLow == id ? c.PairHigh : c.PairLow, c.OriginModeId), c.OriginModeId, c.CreatedAt, c.ClosedAt,
            messages = messages[c.Id].Where(m => AttachmentPolicy.Listed(m, id, m.MediaId is { } x && media.TryGetValue(x, out var i) ? i.Status : null,
                    m.MediaId is { } y && media.TryGetValue(y, out var j) && j.RemovedAt is not null))
                .Select(m => new
                {
                    from = m.Kind == MessageKind.System ? "system" : m.SenderAccountId == id ? "you" : "them", kind = m.ModerationRemovedAt!=null?"removed-by-moderation":m.Kind.ToString().ToLowerInvariant(), text = m.Kind == MessageKind.System ? ConversationEnding.SystemText(m.SenderAccountId == id) : MessagingPolicy.VisibleText(m), m.SentAt,
                    removedByModeration = m.ModerationRemovedAt is not null, deleted = m.DeletedAt is not null, photo = m.DeletedAt is null ? m.MediaId : null,
                    // D389 182.7 (D428): an explicit photo is listed as "photo (explicit)"; the export carries ids, never images.
                    photoRating = m.DeletedAt is null && m.MediaId is { } r && media.TryGetValue(r, out var rated) && rated.ContentRating == ContentRating.Explicit ? "explicit" : null,
                    photoState = m.SenderAccountId == id && m.DeletedAt is null && m.MediaId is { } p && media.TryGetValue(p, out var item)
                        ? m.ExplicitRefusedAt is not null ? ExplicitChatPolicy.NotAccepted : MediaPolicy.MemberState(item.Status) : null,
                }),
            meetups = meetups[c.Id].Select(m => new { proposedBy = m.ProposerAccountId == id ? "you" : "them", m.Category, Venue = Connections.MessagingEndpoints.VisibleVenue(m), Address = Connections.MessagingEndpoints.VisibleAddress(m), m.StartsAt, m.DurationMinutes, status = m.Status.ToString().ToLowerInvariant(), m.CreatedAt }),
        });

        // D479 (#569): "Ask to see albums", both ways. A request you made never says how it was answered (202.2 A).
        var albumRequests = (await db.AlbumRequests.Where(r => r.AskerAccountId == id || r.OwnerAccountId == id).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken))
            .Select(r => r.AskerAccountId == id
                ? new { direction = "sent", with = Name(r.OwnerAccountId), r.CreatedAt, answer = (string?)null, answeredAt = (DateTimeOffset?)null }
                : new { direction = "received", with = Name(r.AskerAccountId), r.CreatedAt, answer = r.Answer, answeredAt = r.AnsweredAt });

        // D470 (#431, #653): whole albums shared in chat, both ways. Your own shares list the photos in the snapshot (your photos);
        // an album shared with you gives only its name and how many photos it held, never the other member's photo ids.
        var shares = await db.AlbumShares.Where(s => s.OwnerAccountId == id || s.RecipientAccountId == id).OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);
        var shareIds = shares.Select(s => s.Id).ToList();
        var shareItems = (await db.AlbumShareItems.Where(i => shareIds.Contains(i.ShareId)).OrderBy(i => i.Position).ToListAsync(cancellationToken)).ToLookup(i => i.ShareId);
        var albumShares = shares.Select(s => s.OwnerAccountId == id
            ? new { direction = "shared", with = Name(s.RecipientAccountId, s.ModeId), album = s.AlbumName, mode = s.ModeId, sharedAt = s.CreatedAt, stoppedAt = s.StoppedAt,
                photoCount = shareItems[s.Id].Count(), photos = (IEnumerable<Guid>?)shareItems[s.Id].Select(i => i.MediaId).ToList() }
            : new { direction = "received", with = Name(s.OwnerAccountId, s.ModeId), album = s.AlbumName, mode = s.ModeId, sharedAt = s.CreatedAt, stoppedAt = s.StoppedAt,
                photoCount = shareItems[s.Id].Count(), photos = (IEnumerable<Guid>?)null }).ToList();

        // D510 (#768): questions you passed from a bot chat to the Swoovr team, and what became of them (never who answered).
        // D527 (#860): with the rest of each request, in order: your follow-ups and the team's replies ("Swoovr team", never a name).
        var botThreads = (await db.BotHandoffMessages.Where(m => db.BotHandoffs.Any(h => h.Id == m.HandoffId && h.MemberAccountId == id)).OrderBy(m => m.SentAt).ThenBy(m => m.Id)
            .ToListAsync(cancellationToken)).ToLookup(m => m.HandoffId);
        var botQuestions = (await db.BotHandoffs.Where(h => h.MemberAccountId == id).OrderBy(h => h.CreatedAt).ToListAsync(cancellationToken))
            .Select(h => new { mode = h.ModeId, question = h.Question, status = h.Status.ToString().ToLowerInvariant(), askedAt = h.CreatedAt, repliedAt = h.RepliedAt, closedAt = h.ClosedAt,
                messages = botThreads[h.Id].Select(m => new { from = m.FromTeam ? BotHandoffPolicy.TeamName : "you", text = m.Text, sentAt = m.SentAt,
                    // D555 (#893): a team reply's links to Swoovr pages (keys; empty for every other message).
                    links = StaffQuickLinks.Read(m.Links),
                    // D556 (#893): a photo you sent to the team (its id; the image itself isn't in the export, as for report images).
                    photo = m.MediaId }).ToList() })
            .ToList();

        var reports = await db.Reports.Where(r => r.ReporterAccountId == id).OrderBy(r => r.CreatedAt)
            .Select(r => new { category = r.CategoryId, subject = r.SubjectType, r.Text, r.CreatedAt }).ToListAsync(cancellationToken);
        var notices = await db.MemberNotices.Where(n => n.AccountId == id).OrderBy(n => n.CreatedAt).Select(n => new { n.Kind, n.CreatedAt, n.ReadAt }).ToListAsync(cancellationToken);
        var sanctions = await db.Sanctions.Where(s => s.AccountId == id).OrderBy(s => s.StartsAt)
            .Select(s => new { s.Kind, s.Reason, s.StartsAt, s.EndsAt, s.LiftedAt }).ToListAsync(cancellationToken);
        var appeals = await db.Appeals.Where(a => a.AccountId == id).OrderBy(a => a.CreatedAt).Select(a => new { a.Text, a.Status, a.CreatedAt, a.DecidedAt }).ToListAsync(cancellationToken);
        var verification = await db.IdVerificationAttempts.Where(a => a.AccountId == id).OrderBy(a => a.CreatedAt)
            .Select(a => new { a.State, a.CreatedAt }).ToListAsync(cancellationToken);
        var entitlements = await db.Entitlements.Where(e => e.AccountId == id).OrderBy(e => e.StartsAt)
            .Select(e => new { e.Tier, e.Source, e.StartsAt, e.EndsAt, e.RevokedAt }).ToListAsync(cancellationToken);

        return new
        {
            adviceAcknowledgement,
            registeredNames = RegisteredNamesService.View(account),
            contactChangeEvidence=contactChangeEvidence??[],
            format = "swoovr-data-export/1",
            exportedAt = now,
            account = new { email = account.Email, createdAt = account.CreatedAt, status = account.Status, deletionDueAt = account.DeletionDueAt },
            profile = profile is null ? null : new
            {
                profile.DisplayName, profile.About, profile.AppearInNearby, profile.ShowDistance, profile.ShowOnline, profile.ActiveAt,
                // Issue 830 (D544): the recent-activity switches and the one stored day.
                profile.ShowRecentActivity, profile.ActivityFilters, profile.ActiveOn, homeCity = home is null ? null : $"{home.Name}, {home.CountryName}",
                profile.DateOfBirth, profile.DateOfBirthVerified, profile.AgeStatus, profile.IdStatus, profile.IdCheckedAt, profile.PhotoStatus,
                profile.FoundingMember, profile.FounderPlace, profile.FoundingSince, foundingPlusEndsAt = FoundingPlus.ShownEnd(profile, now),
                // Issue 389 (D382).
                profile.PictureText, profile.OnboardingCompletedAt,
                // Issue 566.
                profile.ExploreNoticeDismissedAt,
                // D500 (#573): the profile's card order (null: the default) and header accent (null: none).
                profile.SectionOrder, profileAccent = profile.ProfileAccent,
                // Issue 835 (D542): when they last made a meaningful update to what others see, and their review-reminder choice.
                profile.PublicContentUpdatedAt, profileReviewReminders = profileReminders,
                // Issue 831 (D545): the "Reminders while I'm away" choice, and when each reminder was sent (and at which threshold).
                remindersWhileAway = awayReminders, remindersWhileAwaySent = awaySent,
            },
            identity = identity is null ? null : new
            {
                gender = identity.GenderId, identity.GenderDescription, pronouns = identity.PronounId, selfDescribedPronouns = identity.Pronouns, orientation = identity.OrientationId,
                identity.ShowGender, identity.ShowPronouns, identity.ShowOrientation, identity.ShowAge, identity.DatingShowMe,
            },
            // Issue 448 (D457): every saved profile detail, published or not, with the modes it's shown in. D473: restricted
            // ones opened (whether or not the flag is on: they're the member's own), marked restricted; one that can't be
            // opened with the configured keys says so instead of a value.
            profileDetails = (await db.ProfileAttributeValues.Where(v => v.AccountId == id).OrderBy(v => v.AttributeId).ToListAsync(cancellationToken))
                .Select(v => (Value: v, Json: v.SealedValue is null ? v.Value : restricted?.Open(v)))
                .Select(x => new { detail = x.Value.AttributeId, label = ProfileAttributes.Find(x.Value.AttributeId)?.Label,
                    value = x.Json is null ? (System.Text.Json.JsonElement?)null : System.Text.Json.JsonDocument.Parse(x.Json).RootElement.Clone(),
                    restricted = x.Value.SealedValue is not null ? true : (bool?)null, unreadable = x.Value.SealedValue is not null && x.Json is null ? true : (bool?)null,
                    shownIn = x.Value.Modes, connectionsOnly = ProfileAttributes.Find(x.Value.AttributeId)?.Intimate == true ? x.Value.ConnectionsOnly : (bool?)null, x.Value.UpdatedAt }),
            // D473 part 2: "Show me intimate details" (Dating), as saved.
            showIntimateDetails = await db.MemberProfiles.Where(p => p.AccountId == id).Select(p => p.ShowIntimateDetails).SingleOrDefaultAsync(cancellationToken),
            // D473: consent to identity and background details (part 2: and to intimate details), and its withdrawal (no values).
            restrictedDetailConsents = await db.RestrictedDetailConsents.Where(c => c.AccountId == id).OrderBy(c => c.GrantedAt)
                .Select(c => new { c.Category, c.GrantedAt, c.NoticeVersion, c.WithdrawnAt, c.WithdrawnReason }).ToListAsync(cancellationToken),
            // Issue 818 (D539): social links and websites with their modes, visibility and review status; the decisions on them
            // with the member-safe reason (never staff notes or who decided); platforms staff disabled (reason only).
            socialLinks = (await db.SocialLinks.AsNoTracking().Include(l => l.Modes).Where(l => l.AccountId == id).OrderBy(l => l.Platform).ToListAsync(cancellationToken))
                .Select(l => new { l.Platform, l.Url, l.Handle, l.Revision, status = SocialLinkPolicy.Wire(l.Status), reason = SocialLinkPolicy.MemberReason(l.ReasonCode),
                    shownIn = l.Modes.Select(m => new { mode = m.ModeId, visibility = SocialLinkPolicy.Wire(m.Visibility) }).ToList(), l.SubmittedAt, l.ReviewedAt, l.AppealedAt, l.AppealText }).ToList(),
            socialLinkDecisions = (await db.SocialLinkDecisions.AsNoTracking().Where(d => d.AccountId == id).OrderBy(d => d.At).ToListAsync(cancellationToken))
                .Select(d => new { d.Platform, d.Revision, d.Action, reason = SocialLinkPolicy.MemberReason(d.ReasonCode), d.At }).ToList(),
            socialPlatformRestrictions = (await db.SocialPlatformRestrictions.AsNoTracking().Where(r => r.AccountId == id).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken))
                .Select(r => new { r.Platform, reason = SocialLinkPolicy.MemberReason(r.ReasonCode), r.CreatedAt, r.LiftedAt }).ToList(),
            // Issue 839 (D543): the member's own private answers about meet-ups (never what the other member said, if anything, and
            // never Trust & Safety's review), and their "After a meet-up" notification choice.
            meetupFeedback = (await db.MeetupFeedback.AsNoTracking().Where(f => f.AccountId == id).OrderBy(f => f.CreatedAt).ToListAsync(cancellationToken))
                .Select(f => new { answer = MeetupFeedbackPolicy.Wire(f.Choice), f.Note, f.CreatedAt, mode = f.ModeId.Length == 0 ? null : f.ModeId }).ToList(),
            // D546 (issue 836): requests to verify Photo Verified again, in member wording, with the member's own appeal and its
            // outcome. Who asked is never included, and staff flags on photos are not (like reports about the member, D537).
            photoReverification = (await db.PhotoReverificationRequests.AsNoTracking().Where(r => r.AccountId == id).OrderBy(r => r.RequestedAt).ToListAsync(cancellationToken))
                .Select(r => new { reason = PhotoReverificationPolicy.Reasons.GetValueOrDefault(r.ReasonCode), r.RequestedAt, r.DueAt,
                    state = r.State.ToString().ToLowerInvariant(), r.ClosedAt, appeal = r.AppealText, r.AppealedAt, appealOutcome = r.AppealStatus?.ToString().ToLowerInvariant() }).ToList(),
            afterMeetupNotifications = await db.NotificationSettings.AsNoTracking().Where(n => n.AccountId == id).Select(n => (bool?)n.MeetupFeedback).SingleOrDefaultAsync(cancellationToken) ?? true,
            // Issue 841 (D554): the quiet-hours zone choice (the device's last reported zone and when) and each mode's push and email switches.
            notificationTimeZone = await db.NotificationSettings.AsNoTracking().Where(n => n.AccountId == id)
                .Select(n => new { followsDevice = n.ZoneFollowsDevice, fixedZone = n.TimeZone, deviceZone = n.DeviceTimeZone, deviceZoneReportedAt = n.DeviceTimeZoneAt }).SingleOrDefaultAsync(cancellationToken),
            notificationModeChannels = await db.NotificationModeMutes.AsNoTracking().Where(m => m.AccountId == id).OrderBy(m => m.ModeId)
                .Select(m => new { mode = m.ModeId, push = m.Push, email = m.Email }).ToListAsync(cancellationToken),
            modes, filters, filterPresets, trips, requests, blocks, favourites, conversations = chats, albumRequests, albumShares, botQuestions, reportsYouMade = reports, notices, sanctions, appeals, meetingSafety,
            policyNoticeReceipts=await (from recipient in db.Set<PolicyNoticeRecipient>() join publication in db.Set<PolicyNoticePublication>() on recipient.PublicationId equals publication.Id where recipient.AccountId==id select new{publication.Version,recipient.Status,recipient.CreatedAt,recipient.CompletedAt,publication.PurgeAfter}).ToListAsync(cancellationToken),
            // D348, #278: that a Near me position is stored and until when; never the position itself.
            nearMe=(await db.MemberLocations.Where(l=>l.AccountId==id).Select(l=>(DateTimeOffset?)l.ObservedAt).SingleOrDefaultAsync(cancellationToken)) is {} storedAt?new{positionStoredAt=storedAt,usedUntil=storedAt+NearMePolicy.FreshFor,note="A rounded, encrypted position; it is never included here."}:null,
            // D526 (Q210, #59): the "Available for…" status as stored (also while it waits for the sweep after ending).
            availability=(await db.MemberAvailabilities.AsNoTracking().SingleOrDefaultAsync(a=>a.AccountId==id,cancellationToken)) is {} status?new{choice=AvailabilityPolicy.Wire(status.Choice),label=AvailabilityPolicy.Label(status.Choice),status.Modes,status.Until,status.TimeZone,status.SetAt}:null,
            // D349, #281: the Home City check's daily outcomes (no positions) and count-only results.
            homeCityCheck=new{
                days=await db.HomeCityDays.Where(d=>d.AccountId==id).OrderBy(d=>d.Day).Select(d=>new{d.Day,outcome=d.Outcome.ToString()}).ToListAsync(cancellationToken),
                checks=await db.HomeCityChecks.Where(c=>c.AccountId==id).OrderBy(c=>c.PeriodStart).Select(c=>new{c.PeriodStart,c.PeriodEnd,c.LocatedDays,c.AwayDays,c.ExcludedDays,c.PartsCovered,result=c.Result.ToString()}).ToListAsync(cancellationToken),
                note="Daily outcomes are kept 35 days and results 12 months. They never change your Home City or your account."},
            appearance=await db.Set<MemberAppearance>().Where(a=>a.AccountId==id).Select(a=>new{a.Scheme,a.Mode,a.Revision,a.LastChangeId,a.UpdatedAt}).SingleOrDefaultAsync(cancellationToken),
            betaEnrolments=await db.BetaEnrolments.Where(e=>e.AccountId==id).Select(e=>new{e.Id,e.Email,e.CreatedAt,e.RevokedAt,e.ActivatedAt,e.IosDistributionState,e.IosDistributionRevision,e.IosDistributionChangedAt,e.InvitationState,e.InvitationAttempts,e.InvitationQueuedAt,e.InvitationAttemptedAt,e.InvitationCompletedAt,e.InvitationNextAttemptAt,e.InvitationOutcomeCode}).ToListAsync(cancellationToken),
            betaJourneyObservations=await db.Set<BetaJourneyDay>().Where(r=>r.AccountId==id).Select(r=>new{r.Day,r.Dataset,r.ExploreSucceeded,r.ExploreHasPeer}).ToListAsync(cancellationToken),
            policyAcceptances=await db.Set<PolicyAcceptance>().Where(p=>p.AccountId==id).Select(p=>new{p.Version,p.ContentSha256,p.AcceptedAt}).ToListAsync(cancellationToken),
            reportingCountryDeclarations = await db.Set<ModerationTransparencyFact>().Where(f=>f.SubjectAccountId==id&&f.Action=="termination")
                .Select(f=>new{f.ActionAt,f.Action,f.HomeCountryAtAction,f.CountryProvenance}).ToListAsync(cancellationToken),
            idVerification = verification, entitlements,
            // D203: the member's photos with their images (approved, checking or in review), as stored (metadata stripped).
            photos = photos ?? [],
            // #231: private albums (photo ids in order, modes they may be shared in) and the per-mode explicit media choice.
            photoAlbums = (await db.PhotoAlbums.Where(a => a.AccountId == id).OrderBy(a => a.CreatedAt).ToListAsync(cancellationToken)).Select(a => new
            {
                a.Id, a.Name, a.CreatedAt, a.UpdatedAt,
                photos = db.PhotoAlbumItems.Where(e => e.AlbumId == a.Id).OrderBy(e => e.Position).Select(e => e.MediaId).ToList(),
                modes = db.PhotoAlbumModes.Where(m => m.AlbumId == a.Id).Select(m => m.ModeId).ToList(),
            }).ToList(),
            explicitMedia = await db.ExplicitMediaPreferences.Where(e => e.AccountId == id).Select(e => new { mode = e.ModeId, e.Receive, e.UpdatedAt }).ToListAsync(cancellationToken),
            photoDecisions = await db.Set<MediaDecisionRecord>().Where(d => d.AccountId == id).Select(d => new { d.Id, d.MediaId, Decision = d.Decision == "reject" || d.Decision == "escalate" ? "not-approved" : d.Decision, d.At }).ToListAsync(cancellationToken),
            photoAppeals = await db.Set<MediaAppeal>().Where(a => a.AccountId == id).Select(a => new { a.Id, a.DecisionId, a.MediaId, a.Text, a.SubmittedAt, a.Outcome, a.DecidedAt }).ToListAsync(cancellationToken),
            // #41: the photos the member sent in chat, with the image for approved ones (photos others sent are listed in the chats only).
            chatPhotos = chatPhotos ?? [],
            // D191: the member's own verified identity record, as kept (Q78: the export includes it).
            dateOfBirthHistory=dateOfBirthHistory??[],
            verifiedIdentity = verifiedIdentity is null ? null : new
            {
                verifiedIdentity.FirstName, verifiedIdentity.LastName, verifiedIdentity.DateOfBirth, verifiedIdentity.DocumentType,
                verifiedIdentity.IssuingCountry, verifiedIdentity.ExpiryDate, verifiedIdentity.Method,
            },
        };
    }

    /// <summary>Display names of everyone the member has a request, block or conversation with.</summary>
    private static async Task<Dictionary<Guid, string?>> NamesAsync(SwoovrDbContext db, Guid id, CancellationToken cancellationToken)
    {
        var others = await db.ConnectionRequests.Where(r => r.FromAccountId == id || r.ToAccountId == id).Select(r => r.FromAccountId == id ? r.ToAccountId : r.FromAccountId)
            .Union(db.Conversations.Where(c => c.PairLow == id || c.PairHigh == id).Select(c => c.PairLow == id ? c.PairHigh : c.PairLow))
            .Union(db.Blocks.Where(b => b.BlockerAccountId == id).Select(b => b.BlockedAccountId))
            .Union(db.MemberFavourites.Where(f => f.AccountId == id).Select(f => f.TargetAccountId))
            .ToListAsync(cancellationToken);
        return await db.MemberProfiles.Where(p => others.Contains(p.AccountId)).ToDictionaryAsync(p => p.AccountId, p => p.DisplayName, cancellationToken);
    }
}
