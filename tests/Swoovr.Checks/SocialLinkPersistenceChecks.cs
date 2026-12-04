using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// Issue 818 (D539) on real PostgreSQL through the same services the API routes call: the switch, all 48 matrix cells through
/// the save path (API bypass attempts refused), websites only for ID Verified members, nothing shown before a person approves
/// the exact revision, a stale approval refused, a new destination withdrawn at once and reviewed afresh while mode or
/// visibility changes keep the approval, every visibility against connected-in-that-mode, ID Verified, other-mode and
/// stranger viewers, a block, ID Verified lost at read time, the review workflow (reject, appeal by someone else, one appeal
/// per revision, escalation to Admin, remove), the platform restriction (every mode, survives delete and re-add, appeal and
/// resubmission refused, Support can't reinstate, reinstatement republishes nothing), conflicts of interest, decision
/// notifications, the reported queue, and everything going with the account.
/// </summary>
static class SocialLinkPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        await using var db = new SwoovrDbContext(options);
        Guid Staff(string label)
        {
            var id = Guid.NewGuid();
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/staff", Subject = "social-staff-" + label + "-" + id, Realm = AccountRealm.Staff, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            return id;
        }
        Guid Member(string label, bool verified = true)
        {
            var id = Guid.NewGuid();
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "social-" + label + "-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            db.MemberProfiles.Add(new MemberProfile { AccountId = id, PublicId = Guid.NewGuid(), DisplayName = "Fictional " + label, AgeStatus = AgeStatus.Attested, DateOfBirth = new DateOnly(1990, 1, 1),
                IdStatus = verified ? VerificationStatus.Verified : VerificationStatus.NotStarted });
            foreach (var mode in ConnectionModeIds.All) db.MemberModes.Add(new MemberMode { AccountId = id, ModeId = mode, Enabled = true, Visible = true, UpdatedAt = now });
            return id;
        }
        var owner = Member("owner");
        var unverifiedOwner = Member("unverified owner", verified: false);
        Guid friend = Member("friends connection", verified: false), businessContact = Member("business connection", verified: false), stranger = Member("stranger", verified: false),
            verifiedStranger = Member("verified stranger"), blocked = Member("blocked viewer"), cells = Member("matrix");
        Guid supportA = Staff("support-a"), supportB = Staff("support-b"), admin = Staff("admin"), trustSafety = Staff("trust-safety");
        await db.SaveChangesAsync();
        void Connect(Guid a, Guid b, string mode)
        {
            var (low, high) = ConnectionRequest.Pair(a, b);
            db.ConnectionRequests.Add(new ConnectionRequest { Id = Guid.NewGuid(), FromAccountId = a, ToAccountId = b, PairLow = low, PairHigh = high, ModeId = mode, Status = ConnectionRequestStatus.Accepted, CreatedAt = now, AnsweredAt = now });
        }
        Connect(friend, owner, "friends");
        Connect(businessContact, owner, "business");
        db.Blocks.Add(new Block { BlockerAccountId = owner, BlockedAccountId = blocked, CreatedAt = now });
        await db.SaveChangesAsync();
        SocialLinkStaff A = new(supportA, AccountRole.Support), B = new(supportB, AccountRole.Support), Admin = new(admin, AccountRole.Admin), TS = new(trustSafety, AccountRole.TrustSafety);
        async Task<MemberProfile> P(Guid id) => await db.MemberProfiles.AsNoTracking().SingleAsync(p => p.AccountId == id);
        async Task<List<string>> Sees(Guid viewer, Guid of, string mode) =>
            (await SocialLinkEndpoints.ShownAsync(db, true, await P(viewer), await P(of), [mode], default)).GetValueOrDefault(mode)?.Select(v => v.Platform).ToList() ?? [];
        async Task<SocialLink> Link(Guid account, string platform) { db.ChangeTracker.Clear(); return await db.SocialLinks.AsNoTracking().Include(l => l.Modes).SingleAsync(l => l.AccountId == account && l.Platform == platform); }
        SocialLinkUpdate U(string value, params (string Mode, string? Visibility)[] modes) => new(value, modes.Select(m => new SocialLinkModeView(m.Mode, m.Visibility!)).ToList());

        // The switch: off, nothing can be saved and nothing is shown.
        check("D539 off: nothing can be added", (await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@fictional", ("friends", "everyone")), false, now, default))?.Code == ProblemCodes.SocialLinkUnavailable);
        check("D539 off: the member's own view offers nothing", (await SocialLinkEndpoints.OwnAsync(db, owner, false, default)) is { Enabled: false, Platforms.Count: 0, Links.Count: 0 });

        // All 48 cells through the save path: a Yes saves, a No is refused (an API caller can't bypass the matrix).
        var input = new Dictionary<string, string>
        {
            ["instagram"] = "@fictional.cells", ["facebook"] = "fictional.cells", ["tiktok"] = "@fictional.cells", ["snapchat"] = "fictionalcells", ["linkedin"] = "https://www.linkedin.com/in/fictional-cells",
            ["github"] = "fictional-cells", ["personal-website"] = "https://fictional-cells.example.org", ["company-website"] = "https://fictional-cells-co.example.org", ["youtube"] = "@FictionalCells",
            ["threads"] = "@fictional.cells", ["bluesky"] = "fictional-cells.bsky.social", ["x"] = "@fictional_cells",
        };
        var allowed = 0; var refused = 0;
        foreach (var platform in SocialLinkPolicy.Platforms)
            foreach (var mode in ConnectionModeIds.All)
            {
                var problem = await SocialLinkEndpoints.SaveAsync(db, cells, platform.Id, U(input[platform.Id], (mode, null)), true, now, default);
                if (platform.Allows(mode)) { if (problem is null) allowed++; else check($"D539 matrix: {platform.Id} saves in {mode} ({problem.Code})", false); }
                else { if (problem?.Code == ProblemCodes.SocialModeNotAllowed) refused++; else check($"D539 matrix: {platform.Id} refused in {mode}", false); }
            }
        check("D539 matrix: every Yes cell saves and every No cell is refused (48)", allowed + refused == 48 && allowed == SocialLinkPolicy.Platforms.Sum(p => p.Modes.Count));
        check("D539 mode defaults: Business everyone, others connections",
            (await Link(cells, "instagram")).Modes.Single().Visibility == SocialLinkVisibility.Everyone // the last save chose Business alone
            && (await Link(cells, "snapchat")).Modes.Single() is { ModeId: "activities", Visibility: SocialLinkVisibility.Connections });
        check("D539 one link per platform per member", await db.SocialLinks.CountAsync(l => l.AccountId == cells) == 12);
        check("D539 an unknown mode, a repeated mode or a bad visibility is refused",
            (await SocialLinkEndpoints.SaveAsync(db, owner, "x", U("@fictional", ("travel", null)), true, now, default))?.Code == ProblemCodes.SocialModeNotAllowed
            && (await SocialLinkEndpoints.SaveAsync(db, owner, "x", U("@fictional", ("friends", null), ("friends", "everyone")), true, now, default))?.Code == ProblemCodes.SocialModeNotAllowed
            && (await SocialLinkEndpoints.SaveAsync(db, owner, "x", U("@fictional", ("friends", "public")), true, now, default))?.Code == ProblemCodes.InvalidSocialLink);
        check("D539 a malicious destination is refused", (await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("https://instagram.com.evil.example/x", ("friends", null)), true, now, default))?.Code == ProblemCodes.InvalidSocialLink);
        check("D539 websites need ID Verified", (await SocialLinkEndpoints.SaveAsync(db, unverifiedOwner, "personal-website", U("https://fictional.example.org", ("friends", null)), true, now, default))?.Code == ProblemCodes.IdVerificationRequired
            && !await db.SocialLinks.AnyAsync(l => l.AccountId == unverifiedOwner));

        // Owner: Instagram everyone in Friends, connections in Business; X ID Verified viewers in Friends; Threads only me; a website.
        check("D539 saves", await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@Fictional.Owner", ("friends", "everyone"), ("business", "connections")), true, now, default) is null
            && await SocialLinkEndpoints.SaveAsync(db, owner, "x", U("@fictional_owner", ("friends", "id-verified")), true, now, default) is null
            && await SocialLinkEndpoints.SaveAsync(db, owner, "threads", U("@fictional.owner", ("friends", "only-me")), true, now, default) is null
            && await SocialLinkEndpoints.SaveAsync(db, owner, "personal-website", U("https://fictional-owner.example.org", ("friends", "everyone")), true, now, default) is null);
        var instagram = await Link(owner, "instagram");
        check("D539 stored canonical, pending, revision 1", instagram is { Url: "https://www.instagram.com/fictional.owner/", Status: SocialLinkStatus.Pending, Revision: 1, ApprovedRevision: null });
        check("D539 nothing shows before a person approves it (not even to the owner)", (await Sees(stranger, owner, "friends")).Count == 0 && (await Sees(owner, owner, "friends")).Count == 0);
        check("D539 a stale approval fails", (await SocialLinkEndpoints.DecideAsync(db, A, instagram.Id, new("approve", 2, null, null), now, default))?.Code == ProblemCodes.SocialLinkStale);
        check("D539 staff can't decide their own account's link (conflict of interest)",
            (await SocialLinkEndpoints.DecideAsync(db, new(owner, AccountRole.Support), instagram.Id, new("approve", 1, null, null), now, default))?.Code == ProblemCodes.ConflictOfInterest);
        foreach (var p in new[] { "instagram", "x", "threads", "personal-website" })
            check($"D539 approve {p}", await SocialLinkEndpoints.DecideAsync(db, A, (await Link(owner, p)).Id, new("approve", 1, null, null), now, default) is null);
        check("D539 a decision notifies the member (no URL in it)", await db.Notifications.CountAsync(n => n.AccountId == owner && n.Kind == NotificationKind.SocialLinkDecision) == 4);
        check("D539 decisions are recorded with the reviewer and revision", await db.SocialLinkDecisions.CountAsync(d => d.AccountId == owner && d.Action == "approve" && d.ActorAccountId == supportA && d.Revision == 1) == 4);

        // Visibility × viewer.
        check("D539 everyone in Friends: a stranger sees Instagram and the website", (await Sees(stranger, owner, "friends")).SequenceEqual(["instagram", "personal-website"]));
        check("D539 ID Verified viewers: a verified stranger also sees X", (await Sees(verifiedStranger, owner, "friends")).SequenceEqual(["instagram", "personal-website", "x"]));
        check("D539 only me: the owner sees Threads, nobody else", (await Sees(owner, owner, "friends")).Contains("threads") && !(await Sees(verifiedStranger, owner, "friends")).Contains("threads")
            && !(await Sees(friend, owner, "friends")).Contains("threads"));
        check("D539 connections in Business: a Business connection sees Instagram there, a Friends connection doesn't",
            (await Sees(businessContact, owner, "business")).SequenceEqual(["instagram"]) && (await Sees(friend, owner, "business")).Count == 0 && (await Sees(stranger, owner, "business")).Count == 0);
        check("D539 nothing in a mode not chosen (Dating)", (await Sees(verifiedStranger, owner, "dating")).Count == 0);
        check("D539 a block either way shows nothing", (await Sees(blocked, owner, "friends")).Count == 0);
        await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.DobCheck, DobCheck.ManualReview));
        check("D539 losing ID Verified hides the website at read time (and only it)", (await Sees(stranger, owner, "friends")).SequenceEqual(["instagram"]));
        await db.MemberProfiles.Where(p => p.AccountId == owner).ExecuteUpdateAsync(u => u.SetProperty(p => p.DobCheck, DobCheck.None));
        check("D539 it shows again once ID Verified is back", (await Sees(stranger, owner, "friends")).Contains("personal-website"));

        // Changing visibility or modes keeps the approval; a new destination is withdrawn at once and reviewed afresh.
        check("D539 a visibility change keeps the approval", await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("https://www.instagram.com/fictional.owner", ("friends", "connections")), true, now, default) is null
            && (await Link(owner, "instagram")) is { Status: SocialLinkStatus.Approved, Revision: 1 } && !(await Sees(stranger, owner, "friends")).Contains("instagram") && (await Sees(friend, owner, "friends")).Contains("instagram"));
        check("D539 a new destination: revision 2, pending, the old one withdrawn", await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@fictional.owner2", ("friends", "everyone")), true, now, default) is null
            && (await Link(owner, "instagram")) is { Status: SocialLinkStatus.Pending, Revision: 2, ApprovedRevision: null } && !(await Sees(friend, owner, "friends")).Contains("instagram"));
        check("D539 approving revision 1 now fails", (await SocialLinkEndpoints.DecideAsync(db, A, instagram.Id, new("approve", 1, null, null), now, default))?.Code == ProblemCodes.SocialLinkStale);

        // Reject, appeal (another person), one appeal per revision.
        check("D539 reject needs a reason", (await SocialLinkEndpoints.DecideAsync(db, A, instagram.Id, new("reject", 2, null, null), now, default))?.Code == ProblemCodes.InvalidRequest);
        check("D539 reject", await SocialLinkEndpoints.DecideAsync(db, A, instagram.Id, new("reject", 2, "commercial-promotion", "Selling in Friends."), now, default) is null);
        var mine = (await SocialLinkEndpoints.OwnAsync(db, owner, true, default)).Links.Single(l => l.Platform == "instagram");
        check("D539 the member sees the member-safe reason, never the staff note", mine is { Status: "rejected", CanAppeal: true } && mine.Reason == SocialLinkPolicy.MemberReason("commercial-promotion") && !mine.Reason!.Contains("Selling in Friends"));
        check("D539 appeal", await SocialLinkEndpoints.AppealAsync(db, owner, "instagram", "It's my personal account.", true, now, default) is null);
        check("D539 one appeal per revision", (await SocialLinkEndpoints.AppealAsync(db, owner, "instagram", null, true, now, default))?.Code == ProblemCodes.AppealNotAllowed);
        check("D539 an appeal alone publishes nothing", !(await Sees(stranger, owner, "friends")).Contains("instagram"));
        check("D539 a pending appeal is decided as an appeal", (await SocialLinkEndpoints.DecideAsync(db, B, instagram.Id, new("approve", 2, null, null), now, default))?.Code == ProblemCodes.InvalidRequest);
        check("D539 the original reviewer can't decide the appeal", (await SocialLinkEndpoints.DecideAppealAsync(db, A, instagram.Id, new("overturn", 2, "Looks fine."), now, default))?.Code == ProblemCodes.AppealNotAllowed);
        check("D539 another reviewer overturns", await SocialLinkEndpoints.DecideAppealAsync(db, B, instagram.Id, new("overturn", 2, "Personal account, no selling."), now, default) is null
            && (await Link(owner, "instagram")) is { Status: SocialLinkStatus.Approved, ApprovedRevision: 2 } && (await Sees(stranger, owner, "friends")).Contains("instagram"));
        check("D539 prior decisions are kept", await db.SocialLinkDecisions.CountAsync(d => d.LinkId == instagram.Id) == 3);

        // Remove (unpublish), escalation to Admin.
        var x = await Link(owner, "x");
        check("D539 escalate needs a note", (await SocialLinkEndpoints.DecideAsync(db, A, x.Id, new("escalate", 1, null, null), now, default))?.Code == ProblemCodes.InvalidRequest);
        check("D539 escalate", await SocialLinkEndpoints.DecideAsync(db, A, x.Id, new("escalate", 1, null, "Possible impersonation."), now, default) is null && (await Link(owner, "x")).Escalated);
        check("D539 Support can't decide an escalated link", (await SocialLinkEndpoints.DecideAsync(db, B, x.Id, new("remove", 1, "impersonation", null), now, default))?.Status == 403);
        check("D539 Admin removes it: unpublished everywhere", await SocialLinkEndpoints.DecideAsync(db, Admin, x.Id, new("remove", 1, "impersonation", "Confirmed."), now, default) is null
            && !(await Sees(verifiedStranger, owner, "friends")).Contains("x"));

        // Platform restriction: every mode, survives delete and re-add, no appeal or resubmission; Support can't reinstate.
        check("D539 disable Instagram for the member", await SocialLinkEndpoints.DisableAsync(db, A, owner, "instagram", new("commercial-promotion", "Selling across modes."), now, default) is null);
        check("D539 disabled: hidden in every mode at once", (await Sees(stranger, owner, "friends")).SequenceEqual(["personal-website"]) && (await Sees(businessContact, owner, "business")).Count == 0);
        check("D539 disabled: other platforms unaffected", (await Sees(stranger, owner, "friends")).Contains("personal-website"));
        check("D539 disabled: no change or resubmission", (await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@fictional.other", ("friends", null)), true, now, default))?.Code == ProblemCodes.SocialPlatformDisabled);
        await SocialLinkEndpoints.RemoveAsync(db, owner, "instagram", now, default);
        check("D539 disabled: deleting and re-adding doesn't bypass it", (await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@fictional.again", ("business", null)), true, now, default))?.Code == ProblemCodes.SocialPlatformDisabled
            && !await db.SocialLinks.AnyAsync(l => l.AccountId == owner && l.Platform == "instagram"));
        check("D539 disabled: the member's view says so", (await SocialLinkEndpoints.OwnAsync(db, owner, true, default)).Platforms.Single(p => p.Id == "instagram").Disabled);
        check("D539 Support can't reinstate", (await SocialLinkEndpoints.ReinstateAsync(db, A, owner, "instagram", "Resolved.", now, default))?.Status == 403);
        check("D539 Trust & Safety reinstates with a reason", (await SocialLinkEndpoints.ReinstateAsync(db, TS, owner, "instagram", null, now, default))?.Code == ProblemCodes.InvalidRequest
            && await SocialLinkEndpoints.ReinstateAsync(db, TS, owner, "instagram", "Appeal upheld after review.", now, default) is null);
        check("D539 after reinstatement a new link waits for a fresh approval", await SocialLinkEndpoints.SaveAsync(db, owner, "instagram", U("@fictional.again", ("friends", "everyone")), true, now, default) is null
            && (await Link(owner, "instagram")).Status == SocialLinkStatus.Pending && !(await Sees(stranger, owner, "friends")).Contains("instagram"));
        // A disabled platform with a published link: reinstating doesn't republish it.
        var site = await Link(owner, "personal-website");
        check("D539 disable then reinstate a website: it stays removed", await SocialLinkEndpoints.DisableAsync(db, Admin, owner, "personal-website", new("unsafe-link", null), now, default) is null
            && await SocialLinkEndpoints.ReinstateAsync(db, Admin, owner, "personal-website", "Site cleaned up.", now, default) is null
            && (await Link(owner, "personal-website")).Status == SocialLinkStatus.Removed && !(await Sees(stranger, owner, "friends")).Contains("personal-website"));
        var reinstated = await Link(owner, "personal-website");
        check("D539 after reinstatement the same address can be submitted again for a fresh review (no dead end)",
            await SocialLinkEndpoints.SaveAsync(db, owner, "personal-website", U(reinstated.Url, ("friends", "everyone")), true, now, default) is null
            && (await Link(owner, "personal-website")) is { Status: SocialLinkStatus.Pending } again && again.Revision == reinstated.Revision + 1);

        // The reported queue, and the staff views.
        var category = await db.ReportCategories.Select(c => c.Id).FirstAsync();
        var item = new ModerationCase { Id = Guid.NewGuid(), SubjectAccountId = owner, Status = CaseStatus.Open, Queue = CaseQueue.Support, Priority = ReportPriority.Normal, CreatedAt = now, UpdatedAt = now };
        db.ModerationCases.Add(item);
        db.Reports.Add(new Report { Id = Guid.NewGuid(), ReporterAccountId = stranger, SubjectAccountId = owner, SubjectType = ReportSubject.SocialLink, SubjectRef = site.Id.ToString(), CategoryId = category,
            Priority = ReportPriority.Normal, CaseId = item.Id, CreatedAt = now, SupportReference = SupportReference.New() });
        await db.SaveChangesAsync();
        var reported = await SocialLinkEndpoints.QueueAsync(db, supportA, "reported", null, null, null, 0, now, default);
        check("D539 a reported link is in the Reported queue", reported.Any(r => r.Id == site.Id && r.OpenReports == 1));
        var pendingQueue = await SocialLinkEndpoints.QueueAsync(db, supportA, "pending", "instagram", "friends", "Fictional owner", 0, now, default);
        check("D539 the waiting queue filters by platform, mode and member", pendingQueue.Count == 1 && pendingQueue[0].AccountId == owner);
        var detail = await SocialLinkEndpoints.DetailAsync(db, A, site.Id, 0, now, default);
        check("D539 the detail shows reports, prior decisions and restrictions", detail is { Reports.Count: 1 } && detail.Decisions.Count >= 3 && detail.Restrictions.Count == 1);

        // Codex P1 on PR 885 (round 2): an admin's decision is appealed to another admin, never Support, even when it wasn't escalated.
        var admin2 = Staff("admin-2");
        await db.SaveChangesAsync();
        SocialLinkStaff Admin2 = new(admin2, AccountRole.Admin);
        check("D539 admin authority: saved", await SocialLinkEndpoints.SaveAsync(db, verifiedStranger, "facebook", U("fictional.authority", ("friends", "everyone")), true, now, default) is null);
        var byAdmin = await Link(verifiedStranger, "facebook");
        check("D539 admin authority: an admin rejects it", await SocialLinkEndpoints.DecideAsync(db, Admin, byAdmin.Id, new("reject", byAdmin.Revision, "scam", null), now, default) is null
            && await db.SocialLinkDecisions.AnyAsync(d => d.LinkId == byAdmin.Id && d.Action == "reject" && d.ByAdmin));
        check("D539 admin authority: the member appeals", await SocialLinkEndpoints.AppealAsync(db, verifiedStranger, "facebook", "Fictional appeal.", true, now, default) is null);
        check("D539 admin authority: Support can't decide an appeal of an admin's decision",
            (await SocialLinkEndpoints.DecideAppealAsync(db, B, byAdmin.Id, new("overturn", byAdmin.Revision, "Looks fine."), now, default)) is { Status: 403, Code: ProblemCodes.AppealNotAllowed }
            && (await Link(verifiedStranger, "facebook")).Status == SocialLinkStatus.Rejected);
        check("D539 admin authority: Support's detail offers no appeal decision", (await SocialLinkEndpoints.DetailAsync(db, B, byAdmin.Id, 0, now, default))?.MayDecideAppeal == false);
        check("D539 admin authority: another admin decides it", await SocialLinkEndpoints.DecideAppealAsync(db, Admin2, byAdmin.Id, new("uphold", byAdmin.Revision, "Upheld."), now, default) is null);
        check("D539 a Support decision is recorded without admin authority", await db.SocialLinkDecisions.AnyAsync(d => d.ActorAccountId == supportA && !d.ByAdmin));

        // Q222.2 A (owner, 3 December 2026): approved links are due for re-review after 365 days by default; 0 turns it off; approving
        // again records a fresh review and clears it.
        static IConfiguration Config(string? days) => new ConfigurationBuilder().AddInMemoryCollection(
            days is null ? [] : new Dictionary<string, string?> { [SocialLinkWire.ReviewDays] = days }).Build();
        check("Q222.2 re-review every 365 days unless configured; 0 or less is off",
            SocialLinkEndpoints.ReviewDays(Config(null)) == 365 && SocialLinkEndpoints.ReviewDays(Config("365")) == 365
            && SocialLinkEndpoints.ReviewDays(Config("0")) == 0 && SocialLinkEndpoints.ReviewDays(Config("-3")) == 0 && SocialLinkEndpoints.ReviewDays(Config("30")) == 30);
        var saveDue = await SocialLinkEndpoints.SaveAsync(db, businessContact, "x", U("@fict_review", ("friends", "everyone")), true, now, default);
        check("Q222.2 a link to re-review (" + saveDue?.Code + ")", saveDue is null);
        var due = await Link(businessContact, "x");
        check("Q222.2 approved", await SocialLinkEndpoints.DecideAsync(db, A, due.Id, new("approve", due.Revision, null, null), now, default) is null);
        async Task<bool> Due(int days) => (await SocialLinkEndpoints.QueueAsync(db, supportA, "due", null, null, null, days, now, default)).Any(r => r.Id == due.Id && r.DueForReview);
        await db.SocialLinks.Where(l => l.Id == due.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.ReviewedAt, now.AddDays(-364)));
        db.ChangeTracker.Clear();
        check("Q222.2 not due before 12 months", !await Due(SocialLinkEndpoints.ReviewDays(Config(null))));
        await db.SocialLinks.Where(l => l.Id == due.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.ReviewedAt, now.AddDays(-366)));
        db.ChangeTracker.Clear(); // the raw update bypassed the tracked copy, as a fresh request would
        check("Q222.2 due after 12 months (the default)", await Due(SocialLinkEndpoints.ReviewDays(Config(null))));
        check("Q222.2 nothing is due when it's off", !await Due(SocialLinkEndpoints.ReviewDays(Config("0"))));
        check("Q222.2 the detail marks it due too", (await SocialLinkEndpoints.DetailAsync(db, A, due.Id, 365, now, default))?.Link.DueForReview == true);
        var reapproved = await SocialLinkEndpoints.DecideAsync(db, B, due.Id, new("approve", due.Revision, null, null), now, default);
        check("Q222.2 approving again records a fresh review and clears it (" + reapproved?.Code + ")", reapproved is null
            && !await Due(365) && (await Link(businessContact, "x")).Status == SocialLinkStatus.Approved);

        // Codex P2 on PR 885 (round 4): the columns use the policy's own limits, so an accepted value always fits; a 253-character
        // Bluesky handle saves; a platform disabled after the member removed the link is still listed and can be reinstated.
        var entity = db.Model.FindEntityType(typeof(SocialLink))!;
        check("D539 column limits are the policy's", entity.FindProperty(nameof(SocialLink.Handle))!.GetMaxLength() == SocialLinkPolicy.HandleMax
            && entity.FindProperty(nameof(SocialLink.Url))!.GetMaxLength() == SocialLinkPolicy.UrlMax && entity.FindProperty(nameof(SocialLink.AppealText))!.GetMaxLength() == SocialLinkPolicy.AppealMax
            && db.Model.FindEntityType(typeof(SocialLinkDecision))!.FindProperty(nameof(SocialLinkDecision.Note))!.GetMaxLength() == SocialLinkPolicy.NoteMax);
        var longHandle = new string('a', 63) + "." + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 54) + ".social";
        check("D539 a 253-character Bluesky handle saves", await SocialLinkEndpoints.SaveAsync(db, verifiedStranger, "bluesky", U(longHandle, ("friends", null)), true, now, default) is null
            && (await Link(verifiedStranger, "bluesky")).Handle!.Length == 253);
        check("D539 restriction: disabled", await SocialLinkEndpoints.DisableAsync(db, A, verifiedStranger, "bluesky", new("impersonation", null), now, default) is null);
        await SocialLinkEndpoints.RemoveAsync(db, verifiedStranger, "bluesky", now, default);
        check("D539 restriction: the member removes the link", !await db.SocialLinks.AnyAsync(l => l.AccountId == verifiedStranger && l.Platform == "bluesky"));
        var held = await SocialLinkEndpoints.RestrictionsAsync(db, supportA, "bluesky", null, default);
        check("D539 restriction: still listed without a link", held.Any(r => r.AccountId == verifiedStranger && r.Restriction.Platform == "bluesky" && !r.LinkExists));
        check("D539 restriction: hidden from staff with a conflict", !(await SocialLinkEndpoints.RestrictionsAsync(db, verifiedStranger, null, null, default)).Any(r => r.AccountId == verifiedStranger));
        check("D539 restriction: reinstated from the list", await SocialLinkEndpoints.ReinstateAsync(db, TS, verifiedStranger, "bluesky", "Fictional review.", now, default) is null
            && !(await SocialLinkEndpoints.RestrictionsAsync(db, supportA, "bluesky", null, default)).Any(r => r.AccountId == verifiedStranger));
        check("D539 restriction: the member can add it again (waiting for review)", await SocialLinkEndpoints.SaveAsync(db, verifiedStranger, "bluesky", U("fictional-again.bsky.social", ("friends", null)), true, now, default) is null
            && (await Link(verifiedStranger, "bluesky")).Status == SocialLinkStatus.Pending);

        // Codex P1 on PR 885: a conflict of interest hides the member from the queue in every view, as in other moderation queues.
        db.StaffExclusions.Add(new StaffExclusion { StaffAccountId = supportB, SubjectAccountId = owner, Reason = "Fictional conflict", CreatedBy = admin, CreatedAt = now });
        await db.SaveChangesAsync();
        var hidden = true;
        foreach (var view in new[] { "pending", "appeals", "reported", "due", "escalated", "approved", "rejected", "removed", "all" })
            hidden &= !(await SocialLinkEndpoints.QueueAsync(db, supportB, view, null, null, null, 90, now.AddYears(1), default)).Any(r => r.AccountId == owner);
        check("D539 an excluded staff member sees none of the member's links in any view", hidden
            && (await SocialLinkEndpoints.QueueAsync(db, supportA, "all", null, null, null, 0, now, default)).Any(r => r.AccountId == owner));

        // Issue 889: the navigation badge and tab counts match the queue's views, conflicts of interest included; Total counts a
        // link once even when it is in several views.
        foreach (var (who, days, at) in new[] { (supportA, 0, now), (supportA, 90, now.AddYears(1)), (supportB, 90, now.AddYears(1)) })
        {
            var counts = await SocialLinkEndpoints.CountsAsync(db, who, days, at, default);
            var lists = new Dictionary<string, List<StaffSocialLinkView>>();
            foreach (var view in new[] { "pending", "appeals", "reported", "due", "escalated" }) lists[view] = await SocialLinkEndpoints.QueueAsync(db, who, view, null, null, null, days, at, default);
            check($"Issue 889 counts match the views ({days} days)", (counts.Waiting, counts.Appeals, counts.Reported, counts.Due, counts.Escalated)
                == (lists["pending"].Count, lists["appeals"].Count, lists["reported"].Count, lists["due"].Count, lists["escalated"].Count));
            check($"Issue 889 total counts each link once ({days} days)", counts.Total == lists.Values.SelectMany(l => l).Select(r => r.Id).Distinct().Count()
                && (who != supportA || counts.Total > 0));
        }

        // Codex P2 on PR 885: views and search run before the 500-row limit. 528 older decided links can't push out a report or a match.
        var filler = new List<Guid>();
        for (var i = 0; i < 44; i++)
        {
            var id = Guid.NewGuid(); filler.Add(id);
            db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "social-filler-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            foreach (var platform in SocialLinkPolicy.Platforms)
                db.SocialLinks.Add(new SocialLink { Id = Guid.NewGuid(), AccountId = id, Platform = platform.Id, Url = $"https://filler-{i}-{platform.Id}.example.org/", Status = SocialLinkStatus.Removed,
                    Revision = 1, SubmittedAt = now.AddYears(-2), UpdatedAt = now.AddYears(-2) });
        }
        await db.SaveChangesAsync();
        check("D539 more than 500 links exist", await db.SocialLinks.CountAsync() > 500);
        check("D539 a report beyond the first 500 links is still in Reported",
            (await SocialLinkEndpoints.QueueAsync(db, supportA, "reported", null, null, null, 0, now, default)).Any(r => r.Id == site.Id));
        check("D539 search beyond the first 500 links still finds the address",
            (await SocialLinkEndpoints.QueueAsync(db, supportA, "all", null, null, "fictional-owner.example", 0, now, default)).Any(r => r.Id == site.Id));
        check("D539 search treats % and _ literally", (await SocialLinkEndpoints.QueueAsync(db, supportA, "all", null, null, "%", 0, now, default)).Count == 0);
        db.Accounts.RemoveRange(await db.Accounts.Where(a => filler.Contains(a.Id)).ToListAsync());
        await db.SaveChangesAsync();

        // Everything goes with the account.
        check("D539 a restriction and decision for the matrix member", await SocialLinkEndpoints.DisableAsync(db, A, cells, "x", new("scam", null), now, default) is null);
        var cellLink = (await Link(cells, "x")).Id;
        db.ChangeTracker.Clear();
        db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == cells));
        await db.SaveChangesAsync();
        check("D539 links, modes, decisions and restrictions go with the account", !await db.SocialLinks.AnyAsync(l => l.AccountId == cells) && !await db.SocialLinkDecisions.AnyAsync(d => d.AccountId == cells)
            && !await db.SocialPlatformRestrictions.AnyAsync(r => r.AccountId == cells) && !await db.SocialLinkModes.AnyAsync(m => m.LinkId == cellLink));
        check("D539 the database refuses a non-https destination", await Throws(async () =>
        {
            await using var raw = new SwoovrDbContext(options);
            raw.SocialLinks.Add(new SocialLink { Id = Guid.NewGuid(), AccountId = stranger, Platform = "custom", Url = "http://x", Status = SocialLinkStatus.Pending, SubmittedAt = now, UpdatedAt = now });
            await raw.SaveChangesAsync();
        }));
        check("D539 the database refuses an approval of another revision", await Throws(async () =>
        {
            await using var raw = new SwoovrDbContext(options);
            raw.SocialLinks.Add(new SocialLink { Id = Guid.NewGuid(), AccountId = verifiedStranger, Platform = "x", Url = "https://x.com/a", Revision = 2, ApprovedRevision = 1, Status = SocialLinkStatus.Approved, SubmittedAt = now, UpdatedAt = now });
            await raw.SaveChangesAsync();
        }));
    }

    private static async Task<bool> Throws(Func<Task> action)
    {
        try { await action(); return false; } catch (DbUpdateException) { return true; }
    }
}
