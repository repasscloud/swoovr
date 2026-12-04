namespace Swoovr.Contracts;

/// <summary>An intention chip a mode offers (Q16, D106): stable id and display label.</summary>
public sealed record IntentionView(Guid Id, string Label);

/// <summary>A connection mode as configured: stable id, display label, its intention chips in display order, and how many
/// a member may pick.</summary>
public sealed record ConnectionModeView(string Id, string Label, IReadOnlyList<IntentionView> Intentions, int MaxIntentions);

/// <summary>The member's own setting for one mode.</summary>
/// <param name="About">D175: this mode's own about.</param>
/// <param name="ShareCoreAbout">#91: without a mode about, the core about shows in this mode only when this is true (asked, never assumed).</param>
/// <param name="RequestsPaused">D534 (issue 833): the member paused new requests in this mode (off unless they turn it on).</param>
/// <param name="PausedAt">D535 (issue 832): when the member paused this whole mode; null while it isn't paused.</param>
public sealed record MyModeView(string Id, bool Enabled, bool Visible, IReadOnlyList<Guid> Intentions, string? About = null, bool ShareCoreAbout = false, string? DisplayName = null,
    bool RequestsPaused = false, DateTimeOffset? PausedAt = null);

/// <summary>The member's own profile: shared core fields plus every available mode's setting. HomeCity is private to the
/// member (D110, D120); it decides which market they are local to. MarketInterest says whether they asked to hear when
/// Swoovr opens where they live (D125 rule 37).</summary>
/// <param name="PictureText">Issue 389 (D382): "What would you like your picture to say?", drawn as a text tile while no main photo is approved.</param>
public sealed record MyProfileView(Guid PublicId, string? DisplayName, string? About, IReadOnlyList<MyModeView> Modes, PlaceView? HomeCity = null,
    bool MarketInterest = false, string? PictureText = null, bool ExploreNoticeDismissed = false, string Units = "metric",
    IReadOnlyList<string>? SectionOrder = null, string? Accent = null, string? Updated = null, bool ReviewSuggested = false);
// Issue 835 (D542): Updated is the member's own band (as PersonProfile.Updated, from their last meaningful update), private
// to them; ReviewSuggested says a review reminder is due (nothing changed for the reminder age).

/// <summary>
/// D500 (#573): the member's profile layout, replaced whole. SectionOrder: the profile's card keys in the order to show
/// them (only known keys, each once; any left out follow in the default order); null resets to the default. Accent: a
/// personal scheme id from themes.json for the profile header, or null for none.
/// </summary>
public sealed record ProfileLayoutUpdate(IReadOnlyList<string>? SectionOrder, string? Accent);

/// <summary>D468 (#644): "metric" or "imperial".</summary>
public sealed record UnitsUpdate(string? Units);

/// <summary>Issue 389 (D382): sets the text picture (up to 100 characters, one line, no contact details); blank removes it.</summary>
public sealed record PictureTextUpdate(string? Text);

/// <summary>A full replacement of the core profile: leaving HomeCityId out clears the home city.</summary>
public sealed record ProfileUpdate(string? DisplayName, string? About, int? HomeCityId = null);
/// <summary>A full replacement of one mode's settings. ShareCoreAbout (#91): null keeps the current answer; true lets the
/// core about show here when this mode has no about of its own. Q118 DisplayName: null/omitted keeps the override;
/// an empty or whitespace string clears it to the main public name.</summary>
public sealed record ModeUpdate(bool Enabled, bool Visible, IReadOnlyList<Guid>? Intentions, string? About = null, bool? ShareCoreAbout = null, string? DisplayName = null);

/// <summary>
/// D534 (issue 833): pause or resume new requests in one mode (PUT /api/me/modes/{mode}/requests). Separate from
/// <see cref="ModeUpdate"/>, so an older client saving the mode never changes it.
/// </summary>
public sealed record ModeRequestsUpdate(bool Paused);

/// <summary>
/// D535 (issue 832): pause or resume one whole mode (PUT /api/me/modes/{mode}/pause). No end date: only the member resumes it.
/// Separate from <see cref="ModeUpdate"/> and <see cref="ModeRequestsUpdate"/>; neither changes the other.
/// </summary>
public sealed record ModePauseUpdate(bool Paused);

/// <summary>One person in Explore for one mode, with the public badges the API decided (Q11). No age, email or account id.</summary>
/// <remarks>Age, Gender and Pronouns only as the person allows (D138, D139) and the mode does (issue 495: Dating and Friends);
/// Orientation in Dating only, when they show it. Never the date of birth.</remarks>
/// <param name="Distance">D348: a band, never a distance or coordinates.</param>
/// <param name="PictureText">Issue 389 (D382): the person's text picture, only while the tile has no approved photo.</param>
/// <param name="Favourite">D449 (Q195): the viewer's own private favourite of this person; never anyone else's.</param>
/// <param name="Available">D526 (Q210, #59): the person's "Available for…" status, only while it is active and only when they
/// picked this card's mode; null otherwise.</param>
public sealed record ProfileCard(Guid Id, string DisplayName, string? About, IReadOnlyList<string> Intentions, IReadOnlyList<BadgeView> Badges,
    int? Age = null, string? Gender = null, string? Pronouns = null, DistanceView? Distance = null, PhotoView? Photo = null, string? Visiting = null,
    string? PictureText = null, int PhotoCount = 0, string? Connection = null, bool NewMember = false,
    string? Orientation = null, bool Online = false, bool Favourite = false, AvailableView? Available = null);

/// <summary>
/// D526 (Q210, #59): an "Available for…" status as others see it. Choice is "two-hours", "until-midnight" or "this-weekend";
/// Label is its wording ("Available until midnight"); Until is when it ends (UTC), worked out on the server in the member's
/// time zone. Never which modes it was set for, or the time zone.
/// </summary>
public sealed record AvailableView(string Choice, string Label, DateTimeOffset Until);
/// <summary>D526: the member's own status. Active is false (and the rest empty) when there is none or it has ended.</summary>
/// <param name="TimeZone">The time zone "until midnight" and "this weekend" were worked out in (active trip, else Home city, else UTC).</param>
public sealed record AvailabilityView(bool Active, string? Choice, string? Label, DateTimeOffset? Until, IReadOnlyList<string> Modes, string? TimeZone);
/// <summary>D526: set (or replace) the status: a choice and at least one of the member's enabled modes.</summary>
public sealed record AvailabilityUpdate(string? Choice, IReadOnlyList<string>? Modes);

/// <summary>
/// D348: what another member may learn about distance. Band is hidden, nearby (0–2 km), within10Km, km10To20, km20To30,
/// km30To40, km40To50, over50Km or unknown. Basis is gps (Near me) or homeCity (labelled as home cities apart, never a
/// current position), and null when the band is hidden or unknown.
/// </summary>
public sealed record DistanceView(string Band, string? Basis = null);

/// <summary>D348: the member's two independent location privacy settings, both off by default.</summary>
public sealed record LocationSettingsView(bool AppearInNearby, bool ShowDistance);
public sealed record LocationSettingsUpdate(bool AppearInNearby, bool ShowDistance);

/// <summary>Issue 499 (D410): the member's own online status choice, off by default. Available: the host offers it.</summary>
/// <param name="ActivityAvailable">Issue 830 (D544): the host offers recent activity and activity filters.</param>
/// <param name="ShowRecentActivity">D544: "Show my recent activity", off by default.</param>
/// <param name="ActivityFilters">D544: "Include me in activity filters", off by default (opt-in, CONFIRMED).</param>
/// <param name="Band">D544: the broad band members who can see it get now ("day", "week", "month"), for the member's own view.</param>
public sealed record OnlineStatusView(bool Available, bool ShowOnline, bool ActivityAvailable = false, bool ShowRecentActivity = false, bool ActivityFilters = false,
    string? Band = null);
/// <summary>D544: null keeps the saved choice, so a client that predates the recent-activity switches changes only ShowOnline.</summary>
public sealed record OnlineStatusUpdate(bool ShowOnline, bool? ShowRecentActivity = null, bool? ActivityFilters = null);

/// <summary>D348, #278: after an accepted Near me reading, the open market it is in (null outside every open market) and
/// when it stops being used. Never the position.</summary>
public sealed record NearMeLocationView(string? PresentIn, DateTimeOffset FreshUntil);
/// <summary>Explore for one mode in the viewer's active location (D125, D352), named by Market. Visiting is the checked-in
/// trip's destination city while one is active; null when the home market is the active location.</summary>
/// <param name="Scope">D345: "active" (the default: the active location's market) or "nearMe" (where the member is by fresh device location).</param>
public sealed record ExploreResult(string Mode, IReadOnlyList<ProfileCard> People, string? Market = null, string? Visiting = null, string Scope = "active");

/// <summary>
/// A mode another member shares with the viewer, with that member's intentions in it and where the two stand in it:
/// Connection is "none", "sent", "received" or "connected"; RequestId is the pending request, if any (D112). CanRequest
/// says whether the viewer may start a request in this mode (D125: same market, already connected, or a local writing to
/// a visiting traveller); the API checks it again on every send.
/// </summary>
/// <param name="ArrivalRequired">The viewer is a traveller browsing this person's market (D142) and may request here once arrival is confirmed (D149).</param>
/// <param name="About">The person's about in this mode (their mode about, else their core about if they agreed to show it here, #91).</param>
/// <param name="ConnectionId">The accepted connection in this mode, for disconnecting (D176); null otherwise.</param>
/// <param name="Orientation">Issue 447, D175: Dating only, and only when the person chose to show it; null everywhere else.</param>
/// <param name="Voice">D525 (Q208): their approved voice introduction, only in a mode they chose for it.</param>
/// <param name="RequestsUnavailable">D534 (issue 833): new requests can't be sent in this mode right now. Neutral: it never
/// says why. CanRequest is false with it.</param>
/// <param name="Introduction">D533 (issue 838): the introduction on the pending request in this mode, either way; null otherwise.</param>
public sealed record SharedModeView(string Id, string Label, IReadOnlyList<string> Intentions, string Connection, Guid? RequestId, bool CanRequest = true,
    bool ArrivalRequired = false, string? About = null, Guid? ConnectionId = null, IReadOnlyList<PhotoView>? Photos = null, string? DisplayName = null, PhotoView? MainPhoto = null, string? Orientation = null,
    IReadOnlyList<ProfileDetailView>? Details = null, IReadOnlyList<string>? SharedInterests = null, VoiceIntroView? Voice = null, bool RequestsUnavailable = false,
    string? Introduction = null, IReadOnlyList<ProfileSocialLinkView>? SocialLinks = null);

/// <summary>Issue 448 (D457): one published profile detail as a viewer reads it in a mode: its labels, never option ids or unpublished values.</summary>
public sealed record ProfileDetailView(string Id, string Category, string Label, IReadOnlyList<string> Values, string CategoryLabel = "");

/// <summary>Issue 448: the detail catalogue members can use today (sensitive categories aren't listed until reviewed).</summary>
public sealed record ProfileDetailCatalogue(int Version, IReadOnlyList<ProfileDetailCategory> Categories, IReadOnlyList<ProfileDetailDefinition> Details);
public sealed record ProfileDetailCategory(string Id, string Label);
/// <summary>
/// Kind is single, multi, boolean or measure (whole numbers in Unit, between Min and Max). Modes: where it may be published.
/// Filterable (D472, D482): whether Explore detail filters may use it. Restricted (D473): "sensitive-identity" (needs the
/// member's consent first, RestrictedDetailState) or "income"; null for ordinary details. Restricted details are private
/// by default and each is published on its own.
/// </summary>
/// <remarks>D473 part 2: Restricted "intimate" for the Intimate characteristics; Help is a short definition (how a measure is taken).</remarks>
public sealed record ProfileDetailDefinition(string Id, string Category, string Label, string Kind, IReadOnlyList<ProfileDetailOption> Options, IReadOnlyList<string> Modes,
    int MaxChoices, int? Min, int? Max, string? Unit, bool Filterable = false, string? Restricted = null, string? Help = null);
public sealed record ProfileDetailOption(string Id, string Label);
/// <summary>Issue 448: a member's own saved detail: the value as JSON (an option id, a list of them, true/false or a number) and where it's shown.</summary>
/// <remarks>D473 part 2: ConnectionsOnly is true for an intimate detail shown only to Dating connections (false for every other detail).</remarks>
public sealed record ProfileDetailValue(string Id, System.Text.Json.JsonElement Value, IReadOnlyList<string> Modes, bool ConnectionsOnly = false);
/// <summary>
/// Issue 448: save a detail. Modes empty: saved but not shown to anyone. D473 part 2: ConnectionsOnly applies to intimate
/// details only; null keeps what's saved, and the first save of one is always connections only (and unpublished).
/// </summary>
public sealed record ProfileDetailUpdate(System.Text.Json.JsonElement Value, IReadOnlyList<string>? Modes, bool? ConnectionsOnly = null);

/// <summary>
/// D473 (#663, notice 0.23): whether restricted details are offered (the server's release flag) and the member's consent to
/// sensitive identity and background details. A consent given earlier still shows (and can be withdrawn) when they aren't.
/// </summary>
public sealed record RestrictedDetailState(bool Available, bool IdentityConsent, DateTimeOffset? IdentityConsentAt, string? NoticeVersion);
/// <summary>D473: Agree must be true: the member ticked the (never preselected) consent box in the consent dialog.</summary>
public sealed record RestrictedConsentRequest(bool Agree);

/// <summary>D473: a staff request to open a member's restricted details, with its recorded purpose (1–500 characters).</summary>
public sealed record RestrictedDetailsRequest(string? Purpose);
/// <summary>D473: one restricted detail as staff read it after recording a reason. Sha256 is a free-text value's source hash, for content removal.</summary>
/// <remarks>D473 part 2: ConnectionsOnly for an intimate detail (null otherwise).</remarks>
public sealed record StaffRestrictedDetail(string Id, string Category, string Label, IReadOnlyList<string> Values, IReadOnlyList<string> ShownIn, string? Sha256 = null, bool? ConnectionsOnly = null);
/// <remarks>D473 part 2: the intimate consent beside the identity one; one opening shows both kinds (Trust &amp; Safety, Legal or Admin).</remarks>
public sealed record StaffRestrictedDetails(IReadOnlyList<StaffRestrictedDetail> Details, bool IdentityConsent, DateTimeOffset? IdentityConsentAt, bool IntimateConsent = false, DateTimeOffset? IntimateConsentAt = null);

/// <summary>
/// D473 part 2 (#663 §2, notice 0.23): intimate details for the member. Available: the server's intimate flag. IdVerified:
/// ID Verified now (D480), which adding, publishing and viewing them all need. Consent: their own separate consent to adding
/// intimate details (kept, and withdrawable, while they aren't offered). ShowToMe: their "Show me intimate details" switch
/// as it counts now (on only while ID Verified); a viewing preference, never consent to anything else. ShowSaved: the switch as
/// the member saved it (PR 708 review), so they can always see and turn off a saved preference while it doesn't count.
/// </summary>
public sealed record IntimateDetailState(bool Available, bool IdVerified, bool Consent, DateTimeOffset? ConsentAt, string? NoticeVersion, bool ShowToMe, bool ShowSaved = false);
/// <summary>D473 part 2: "Show me intimate details" (Dating) on or off. On needs ID Verified; off always works.</summary>
public sealed record IntimateViewingUpdate(bool Show);

/// <summary>#91: one captured version of what others could see (Mode "core" or a mode id), as JSON.</summary>
public sealed record ProfileVersionView(string Mode, DateTimeOffset CapturedAt, string ContentJson, string Sha256);

/// <summary>#91: the subject's profile as visible when the case's first report was made (admin API only).</summary>
public sealed record ProfileAtReport(DateTimeOffset ReportedAt, List<ProfileVersionView> Versions);

/// <summary>Whether the member wants to hear when Swoovr opens where they live (D125 rule 37).</summary>
public sealed record MarketInterestUpdate(bool Interested);
public sealed record PersonProfile(Guid Id, string DisplayName, string? About, IReadOnlyList<SharedModeView> Modes, IReadOnlyList<BadgeView> Badges,
    int? Age = null, string? Gender = null, string? Pronouns = null, PhotoView? Photo = null, DistanceView? Distance = null, string? PictureText = null,
    bool Online = false, string? Updated = null, bool Favourite = false, ProfileTravelView? Travel = null,
    IReadOnlyList<string>? SectionOrder = null, string? Accent = null, PersonBotView? Bot = null, AvailableView? Available = null, string? Active = null);
// Issue 830 (D544): Active is the person's broad recent-activity band ("day", "week", "month") when both show recent activity; never a time.
// D526 (Q210, #59): Available is the person's active "Available for…" status when they picked one of the modes shown here.
/// <summary>
/// Issue 763 (D505): an official bot's public details, present only on a bot's profile (null for every person). Plain text;
/// Languages are short codes and Capabilities machine ids (clients label both). A bot's profile carries none of the human-only
/// facts: no age, distance, gender, orientation, pronouns, verification, online status, trip or profile details.
/// </summary>
public sealed record PersonBotView(string? Headline, string? ShortBio, string? Description, IReadOnlyList<string> Languages, IReadOnlyList<string> Capabilities);
// D500 (#573): SectionOrder is every card key in the person's chosen order (always the full list, so it never says which
// cards they filled in), or null for the default order. Accent is their header's scheme id, or null.

/// <summary>
/// Issue 571 (D460): the person's trip to the viewer's own area, exactly as the viewer's Who's visiting list would show it
/// (D137, D352): city and dates only, never an exact place or distance. Visiting: the stay has started.
/// </summary>
public sealed record ProfileTravelView(string City, string Country, DateOnly Arrival, DateOnly Departure, bool Visiting);
// Issue 568: Online is the D410/D422 green dot (both members chose to show it; never a time). Issue 835 (D542): Updated is a
// coarse band ("month", "3-months", "6-months" or "older") of when the member last changed what the viewer can see; never a
// date, a time or activity, and never a claim about when a photo was taken. Replaces D436's LastUpdated date.
