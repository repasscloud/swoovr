namespace Swoovr.Domain;

/// <summary>Verification statuses from identity, trust and safety; only Verified shows a badge.</summary>
public enum VerificationStatus { NotStarted, Pending, Verified, NeedsAction, Rejected, Expired }

/// <summary>
/// Age status is application-owned (D40). Unconfirmed: no 18+ confirmation recorded yet. Attested: only the Keycloak "I'm 18 or over" box.
/// SelfDeclaredAdult: an 18+ date of birth or age was entered; this is never "age verified".
/// Underage: an under-18 date of birth or age; the account is locked. NeedsVerification: a
/// review asked for an age check. Verified: an identity provider confirmed adulthood (Q04).
/// AdultOverride: support/admin confirmed adulthood (D40).
/// </summary>
public enum AgeStatus { Unconfirmed, Attested, SelfDeclaredAdult, Underage, NeedsVerification, Verified, AdultOverride }

/// <summary>
/// The member's profile flags (D55, docs/product/08-PROFILE-FLAGS-AND-MODES.md) and age
/// details, one row per members-realm account. Flags are set only by the application.
/// </summary>
public sealed class MemberProfile
{
    public Guid AccountId { get; set; }
    /// <summary>Optional (owner, 23 October 2026). When present it decides the age.</summary>
    public DateOnly? DateOfBirth { get; set; }
    /// <summary>Optional age entered instead of a date of birth, with the day it was entered.</summary>
    public int? DeclaredAge { get; set; }
    public DateOnly? DeclaredOn { get; set; }
    public AgeStatus AgeStatus { get; set; }
    public DateTimeOffset? AgeStatusAt { get; set; }

    public bool FoundingMember { get; set; }
    /// <summary>When the founding place was first granted; a restore keeps it (D65: no new free period).</summary>
    public DateTimeOffset? FoundingSince { get; set; }
    /// <summary>The founding place this account holds; one live account per place.</summary>
    public int? FounderPlace { get; set; }
    public VerificationStatus PhotoStatus { get; set; }
    public DateTimeOffset? PhotoCheckedAt { get; set; }
    /// <summary>D427 (#530): when Photo Verified from the staff photo check ends (12 months); null for a manual one.</summary>
    public DateTimeOffset? PhotoVerifiedUntil { get; set; }
    public VerificationStatus IdStatus { get; set; }
    public DateTimeOffset? IdCheckedAt { get; set; }
    /// <summary>#190 §3 (D323): the current Photo Verified / ID Verified state was set by a staff override, not a provider
    /// check. A manual ID Verified never claims a Didit result and never verifies the date of birth.</summary>
    public bool PhotoManual { get; set; }
    public bool IdManual { get; set; }
    /// <summary>
    /// D128: starts true, false once a self-service ID check starts; an admin may set it again (D129). IsIdVerified is
    /// <see cref="IdStatus"/> == Verified.
    /// </summary>
    public bool CanRequestIdVerification { get; set; } = true;
    /// <summary>
    /// Owner answer to Q53 (D158): true when an approved ID check reported the same date of birth as the profile's. A
    /// different date leaves it false; the document's date is compared and dropped, never stored. Changing the profile's
    /// date clears it.
    /// </summary>
    public bool DateOfBirthVerified { get; set; }
    public DateTimeOffset? DateOfBirthVerifiedAt { get; set; }
    /// <summary>D166: a correction or a manual review open after an approved ID check whose date differed.</summary>
    public DobCheck DobCheck { get; set; }
    public DateTimeOffset? DobCheckAt { get; set; }
    /// <summary>Issue 533 (D429): the registered name against an approved ID: none, the one-time correction, or an admin's review.</summary>
    public NameCheck NameCheck { get; set; }
    public DateTimeOffset? NameCheckAt { get; set; }
    /// <summary>D130: when the member first met every founding condition (FounderEligibility); never moves once set.</summary>
    public DateTimeOffset? FounderEligibleAt { get; set; }
    /// <summary>D130: when the founding benefits start, kept apart from the allocation time (<see cref="FoundingSince"/>).</summary>
    public DateTimeOffset? FounderEntitlementFrom { get; set; }
    /// <summary>D562 (issue 944): when the free founding Plus ends (FoundingPlus). Null for a founder from before D562 who hasn't had the 7-day notice yet.</summary>
    public DateTimeOffset? FoundingPlusEndsAt { get; set; }
    /// <summary>Backend only, never a badge and never implies ID verified (D58).</summary>
    public bool AdminVerified { get; set; }
    public DateTimeOffset? AdminVerifiedAt { get; set; }
    public bool Bot { get; set; }
    /// <summary>
    /// D494 (issue 735): an official bot's fixed welcome, set by an Admin in Admin → Bots (BotProfiles.WelcomeMax). Posted by the
    /// bot as the first message when it accepts a member's request into a new chat; null means it just accepts.
    /// </summary>
    public string? BotWelcome { get; set; }
    public bool Employee { get; set; }

    /// <summary>
    /// The id other members see in profile links (D92 slice): random, never the account id, issuer or subject.
    /// </summary>
    public Guid PublicId { get; set; }
    /// <summary>Shared core profile across every connection mode (Q12 rule 16); limits in ProfileTextPolicy.</summary>
    public string? DisplayName { get; set; }
    public string? About { get; set; }
    public Guid? TextRevision { get; set; }
    /// <summary>The member's home city, a GeoNames id (D110). Decides which market they are local to; private to them.</summary>
    public int? HomeGeoNameId { get; set; }
    /// <summary>
    /// The market the home city is in, whatever its status (D146). Worked out by the server from the home city and the
    /// market areas, recomputed when either changes; never returned to clients.
    /// </summary>
    public string? HomeMarketId { get; set; }
    /// <summary>The market the member last moved their home city into, and when (Q24 rules 28 and 34).</summary>
    public string? HomeMarketMovedTo { get; set; }
    public DateTimeOffset? HomeMarketMovedAt { get; set; }
    /// <summary>
    /// D349, #281: the first day (Home City time zone) of the member's current Home City check period, set by their first
    /// accepted reading and moved on 30 days at each check. Cleared when the Home City changes or a period had no readings.
    /// </summary>
    public DateOnly? HomeCityCheckFrom { get; set; }
    /// <summary>D349: Support/Admin's "Don't suggest before" (audited). No suggestion is raised before this day.</summary>
    public DateOnly? HomeCityDontSuggestBefore { get; set; }
    /// <summary>D348: "Appear in nearby searches". Off by default for new and existing members; never inferred from OS permission.</summary>
    public bool AppearInNearby { get; set; }
    /// <summary>D348: "Show my approximate distance". Off by default; a member sees others' bands only while this is on (Q152).</summary>
    public bool ShowDistance { get; set; }
    /// <summary>Issue 499 (D410): "Show when I'm online". Off by default, and mutual (<see cref="OnlineStatusPolicy"/>).</summary>
    public bool ShowOnline { get; set; }
    /// <summary>The member's last activity, to about a minute. Kept only while <see cref="ShowOnline"/> is on and never returned to anyone else.</summary>
    public DateTimeOffset? ActiveAt { get; set; }
    /// <summary>
    /// Issue 830 (D544): "Show my recent activity". Off by default and separate from <see cref="ShowOnline"/>. While on, members
    /// who also show theirs see one broad band on this member's profile (<see cref="ActivityPolicy.Band"/>), never a time.
    /// </summary>
    public bool ShowRecentActivity { get; set; }
    /// <summary>
    /// Issue 830 (D544, CONFIRMED opt-in): "Include me in activity filters". Off by default. Only members with this on (and the
    /// matching visibility switch) can be found by Online now or Active in the last … filters; everyone stays in All.
    /// </summary>
    public bool ActivityFilters { get; set; }
    /// <summary>
    /// Issue 830 (D544): the UTC day of the member's last meaningful activity (<see cref="OnlineStatusPolicy.Counts"/>). A day,
    /// never a time; kept only while <see cref="ShowRecentActivity"/> is on, cleared when it is turned off, and never returned to
    /// anyone else.
    /// </summary>
    public DateOnly? ActiveOn { get; set; }
    /// <summary>
    /// Issue 389 (D382, Q181.5 A): "What would you like your picture to say?" (up to 100 characters,
    /// <see cref="PictureTextPolicy"/>). Drawn by the app as a text tile on Explore while no main photo is approved; never an
    /// image file. Moderated like the about (its own <see cref="TextHarmSource"/> and revision).
    /// </summary>
    public string? PictureText { get; set; }
    public Guid? PictureTextRevision { get; set; }
    /// <summary>
    /// Issue 835 (D542): when the member last made a meaningful change to what others can see (ProfileShownChange.Meaningful:
    /// shown text, details, voice, photos or the text picture in a visible mode, or gender, pronouns, age or orientation as
    /// shown). Saves that change nothing, hidden modes, staff moderation and the system's own changes never move it. Private:
    /// it drives the member's own band and review reminders; viewers get only a coarse band (ProfileFreshness), never this time.
    /// </summary>
    public DateTimeOffset? PublicContentUpdatedAt { get; set; }
    /// <summary>Issue 389 (D382): when the first-sign-in profile steps were finished. Null keeps the member in onboarding (181.7 A).</summary>
    public DateTimeOffset? OnboardingCompletedAt { get; set; }
    /// <summary>Issue 566: when the member closed the Explore notice. Once set it never shows again, on any device.</summary>
    public DateTimeOffset? ExploreNoticeDismissedAt { get; set; }
    /// <summary>D468 (#644): how this member reads and enters measurements: "metric" (default) or "imperial".</summary>
    public string Units { get; set; } = MeasurementUnits.Metric;
    /// <summary>
    /// D473 part 2 (#663 §2): "Show me intimate details" in Dating. Off by default; turning it on needs ID Verified, and it
    /// counts only while the member is ID Verified (IntimateDetailPolicy.ShowsToViewer). Separate from consenting to add
    /// their own intimate details, from Receive explicit media (D428) and from the notice acknowledgement.
    /// </summary>
    public bool ShowIntimateDetails { get; set; }
    /// <summary>
    /// D500 (#573): the member's order for their profile's cards (<see cref="ProfileLayout.Sections"/> keys). Null is the
    /// default order; a stored order is read through <see cref="ProfileLayout.Apply"/>, so cards added later still show.
    /// </summary>
    public List<string>? SectionOrder { get; set; }
    /// <summary>
    /// D500 (#573): the optional accent for the member's profile header: a personal scheme id from docs/design/themes.json,
    /// or null (none, the default). It colours only that header's decorative band, never the viewer's theme.
    /// </summary>
    public string? ProfileAccent { get; set; }
    /// <summary>D382: the optional onboarding steps the member continued past (<see cref="ProfileOnboarding.About"/>, <see cref="ProfileOnboarding.Identity"/>).</summary>
    public List<string> OnboardingSteps { get; set; } = [];
    /// <summary>
    /// D382 (Q181.4 A): the answer to "Show this in every mode until I write one for that mode" on the about step, kept
    /// until the member turns modes on in step 4, where it becomes each enabled mode's <c>share_core_about</c> (D199).
    /// </summary>
    public bool? OnboardingShareAbout { get; set; }
}

public enum Badge { Founder, PhotoVerified, IdVerified, Staff, Bot }
public sealed record ShownBadge(Badge Badge, DateTimeOffset? CheckedAt);

/// <summary>
/// The display order of public badges (Q11 rule 61, D108): one row per badge in `badge_definitions`, so the order is
/// configuration, not code. Seeded founder, photo, ID, staff, bot (D74).
/// </summary>
public sealed class BadgeDefinition
{
    public Badge Badge { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>
/// The badges a viewer sees (D55, Q11): clients draw only what this returns, for the member themselves and for others.
/// Several show at once (rule 57), each from its own record (rule 58). Admin verified never shows (D58, rule 15).
/// Official bots carry only the bot badge: no Photo or ID badge and no founding recognition (rules 54, 59). Staff and
/// bot badges are mandatory while the record is active (rules 34, 47); there is no setting that hides a badge.
/// </summary>
public static class BadgePolicy
{
    public static readonly IReadOnlyList<Badge> DefaultOrder = [Badge.Founder, Badge.PhotoVerified, Badge.IdVerified, Badge.Staff, Badge.Bot];

    public static IReadOnlyList<ShownBadge> For(MemberProfile? profile, DateTimeOffset now) => For(profile, DefaultOrder, now);

    /// <summary>
    /// In the configured order; a badge missing from the configuration still shows, after the configured ones.
    /// D469 (#656): <paramref name="now"/> is the server's current time; a Photo Verified past its 12-month end never shows,
    /// whether or not the retention run has recorded the expiry yet.
    /// </summary>
    public static IReadOnlyList<ShownBadge> For(MemberProfile? profile, IReadOnlyList<Badge> order, DateTimeOffset now)
    {
        if (profile is null) return [];
        if (profile.Bot) return [new(Badge.Bot, null)];
        var badges = new List<ShownBadge>();
        if (profile.FoundingMember) badges.Add(new(Badge.Founder, null));
        if (PhotoVerificationPolicy.Current(profile, now)) badges.Add(new(Badge.PhotoVerified, profile.PhotoCheckedAt));
        // Admin verified never stands in for ID verified (D58).
        // D480 (#693): not while a name or date-of-birth review is open.
        if (IdVerificationPolicy.Current(profile)) badges.Add(new(Badge.IdVerified, profile.IdCheckedAt));
        if (profile.Employee) badges.Add(new(Badge.Staff, null));
        int Rank(Badge badge) => order.IndexOf(badge) is >= 0 and var i ? i : order.Count + (int)badge;
        return badges.OrderBy(b => Rank(b.Badge)).ToList();
    }

    private static int IndexOf(this IReadOnlyList<Badge> order, Badge badge)
    {
        for (var i = 0; i < order.Count; i++) if (order[i] == badge) return i;
        return -1;
    }
}

/// <summary>
/// A connection mode an admin authorised for one official bot (Q11 rules 48–49, D108). A bot appears in a mode only
/// with this row and its own setting switched on; removing the row hides it there at once.
/// </summary>
public sealed class BotModeAuthorisation
{
    public Guid AccountId { get; set; }
    public string ModeId { get; set; } = "";
    public DateTimeOffset AuthorisedAt { get; set; }
    public Guid? AuthorisedBy { get; set; }
}

public enum AgeChangeError { None, DateOfBirthInFuture, DateOfBirthTooOld, AgeOutOfRange }
public sealed record AgeChange(AgeChangeError Error, AgeStatus Status, bool LocksAccount, int? Age);

/// <summary>
/// Age entry rules (owner, 23 October 2026, refining D40): a date of birth, when given,
/// decides the age; otherwise an entered age is used; both may be left blank. An under-18
/// result locks the account (D40). Statuses set by verification or staff are kept unless
/// the entry is under 18.
/// </summary>
public static class AgePolicy
{
    public const int Adult = 18;
    public const int MaxAge = 120;

    /// <summary>Whole years. A 29 February birthday falls on 1 March in other years (the later, safer day).</summary>
    public static int YearsOn(DateOnly dateOfBirth, DateOnly today)
    {
        var years = today.Year - dateOfBirth.Year;
        return (today.Month, today.Day).CompareTo((dateOfBirth.Month, dateOfBirth.Day)) < 0 ? years - 1 : years;
    }

    /// <summary>The current age, if known: from the date of birth, else the declared age plus whole years since.</summary>
    public static int? CurrentAge(MemberProfile profile, DateOnly today) =>
        profile.DateOfBirth is { } dob ? YearsOn(dob, today)
        : profile.DeclaredAge is { } age && profile.DeclaredOn is { } on ? age + YearsOn(on, today)
        : null;

    public static AgeChange Evaluate(AgeStatus current, DateOnly? dateOfBirth, int? age, DateOnly today)
    {
        int? years = null;
        if (dateOfBirth is { } dob)
        {
            if (dob > today) return new(AgeChangeError.DateOfBirthInFuture, current, false, null);
            years = YearsOn(dob, today);
            if (years > MaxAge) return new(AgeChangeError.DateOfBirthTooOld, current, false, null);
        }
        else if (age is { } entered)
        {
            if (entered is < 0 or > MaxAge) return new(AgeChangeError.AgeOutOfRange, current, false, null);
            years = entered;
        }
        if (years < Adult) return new(AgeChangeError.None, AgeStatus.Underage, true, years);
        var keep = current is AgeStatus.Verified or AgeStatus.AdultOverride or AgeStatus.NeedsVerification or AgeStatus.Underage;
        var status = keep ? current : years is not null ? AgeStatus.SelfDeclaredAdult
            : current == AgeStatus.SelfDeclaredAdult ? AgeStatus.Attested : current;
        return new(AgeChangeError.None, status, false, years);
    }
}
