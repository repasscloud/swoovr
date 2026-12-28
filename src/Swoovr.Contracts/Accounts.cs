namespace Swoovr.Contracts;

/// <summary>A badge the API decided the viewer may see (D55); clients draw only these.</summary>
/// <param name="Age">D546 (issue 836): for Photo Verified, how long ago it was awarded as a band ("under-1-month", "1-3-months",
/// "3-6-months", "6-12-months"). Other members get the band and no CheckedAt; only the member's own view keeps the date.</param>
public sealed record BadgeView(string Badge, DateTimeOffset? CheckedAt, string? Age = null);

/// <summary>The signed-in member's own account. Carries no email, issuer, subject or token.</summary>
/// <param name="DateOfBirthVerified">An approved ID check reported the same date of birth (D158).</param>
/// <param name="AccountState">active, restricted, suspended or terminated (D160); anything but active shows the restricted screen;
/// pendingDeletion (D170) shows the deletion screen instead.</param>
/// <param name="DobCheck">"none", "correctionNeeded" (show the one-time prompt) or "manualReview" (D166).</param>
/// <param name="NameCheck">Issue 533 (D429): "none", "correctionNeeded" (show the one-time name prompt) or "manualReview".</param>
/// <param name="PhoneRequired">D148: a verified mobile number is required and missing; clients show the phone step first.</param>
/// <param name="SetupStep">Issue 254 (D342): the next onboarding step ("names", "phone", "policies", "dateOfBirth"), or null when
/// setup is complete. Clients keep the member in onboarding until it is null. Issue 389 (D382): then the profile steps
/// ("profile", "about", "photos", "modes", "identity", "datingShowMe") until the onboarding flag is set.</param>
public sealed record MemberAccount(
    string AgeStatus,
    int? Age,
    DateOnly? DateOfBirth,
    int? DeclaredAge,
    IReadOnlyList<BadgeView> Badges,
    bool DateOfBirthVerified = false,
    string AccountState = "active",
    string DobCheck = "none",
    bool PhoneVerified = false,
    bool PhoneRequired = false,
    string? EmailChangeProblem = null,bool PolicyRequired=false,DateTimeOffset? DateOfBirthCorrectionUntil=null,bool RegisteredNamesRequired=false,bool PhoneGateEnabled=false,
    string? StatusReference = null, IReadOnlyList<string>? RestrictionLimits = null, DateTimeOffset? RestrictedUntil = null, bool MfaAccessRequired = false,
    string? SetupStep = null, string NameCheck = "none");

/// <summary>
/// Issue 254 (D342): the member's own email address and mobile number for Account settings. Masked unless the member
/// asked to reveal them (`?reveal=true`); never another member's. Email is null when the account has none on file.
/// </summary>
public sealed record ContactView(string? Email, string? Mobile, bool Revealed);

/// <summary>Issue 254 (D342): <see cref="MemberAccount.SetupStep"/> wire values, in the order the API asks for them.</summary>
public static class SetupSteps
{
    public const string Names = "names", Phone = "phone", Policies = "policies", DateOfBirth = "dateOfBirth";
    /// <summary>D474 (#663): acknowledging the Privacy Notice in force, after account setup and before the profile steps.</summary>
    public const string PrivacyNotice = "privacyNotice";
    /// <summary>Issue 389 (D382): the profile steps that follow, until the profile's onboarding flag is set.</summary>
    public const string Profile = "profile", About = "about", Photos = "photos", Modes = "modes", Identity = "identity", DatingShowMe = "datingShowMe";

    /// <summary>D382: the first-sign-in profile steps (the web keeps the member on /welcome through these too).</summary>
    public static bool ProfileStep(string? step) => step is Profile or About or Photos or Modes or Identity or DatingShowMe;
}

/// <summary>
/// Issue 389 (D382): the member's first-sign-in profile steps. Step is the next one (null when done); Pending lists the
/// steps still to do in order. ShareAbout is the about step's "Show this in every mode until I write one for that mode",
/// which the modes step applies to each mode it turns on. Completed is set once every step is done.
/// </summary>
public sealed record OnboardingView(string? Step, IReadOnlyList<string> Pending, bool? ShareAbout, DateTimeOffset? Completed, int PhotoUploads);

/// <summary>D382: continues past an optional step (about, identity). ShareAbout is the about step's answer.</summary>
public sealed record OnboardingStepUpdate(bool? ShareAbout = null);

/// <summary>
/// The member's account deletion (D144, D170): "none" or "pending" with when it was asked for and when final deletion
/// runs. Founder says whether a founder recovery code applies (D173). Subscriptions (D576) are the plans the member still pays
/// for, from any provider; null while billing is off.
/// </summary>
public sealed record DeletionView(string State, DateTimeOffset? RequestedAt, DateTimeOffset? DueAt, bool Founder, bool DeleteFounderToken,
    bool SignedOutEverywhere = false, bool FounderCodeEmailed = false, DateTimeOffset? FinalizingAt = null,
    IReadOnlyList<MemberSubscriptionView>? Subscriptions = null);

/// <summary>Confirm must be true. Immediately skips the 30-day recovery period; DeleteFounderToken also removes the founder token (#22).</summary>
public sealed record DeletionRequest(bool Confirm, bool Immediately, bool DeleteFounderToken);

/// <summary>
/// The member's mobile number (D148): masked (country code and last three digits), whether it's verified, a number
/// waiting for its code, and which sender delivers codes ("twilio", or "simulated", which never delivers, D174).
/// </summary>
public sealed record PhoneView(string? Number, bool Verified, DateTimeOffset? VerifiedAt, string? PendingNumber, DateTimeOffset? CodeExpiresAt,
    string Sender, bool Required);

/// <summary>Sends a code to this number (Australian 04xx or international +…).</summary>
public sealed record PhoneStart(string? Number);

/// <summary>The six-digit code for the number it was sent to.</summary>
public sealed record PhoneConfirm(string? Number, string? Code);

/// <summary>A one-time export link (D172): the path works once, before ExpiresAt, for the member who asked.</summary>
public sealed record ExportTicket(string Path, DateTimeOffset ExpiresAt);

/// <summary>D166: the member's one correction of their date of birth to the one on their verified ID.</summary>
public sealed record DobCorrectionRequest(DateOnly? DateOfBirth);

/// <summary>Issue 533 (D429): the name on the member's own approved ID, read from Didit just now (never stored).</summary>
/// <param name="CanUse">False when the ID's name isn't a valid registered name as it is (a comma in "Smith, Jr."); the member
/// can then only ask Swoovr to check it.</param>
public sealed record IdNameView(string FirstName, string? LastName, bool Mononym, bool CanUse = true);

/// <summary>Issue 533 (D429): "use-id" takes the name exactly as it is on the ID (no free text); "review" asks Swoovr to check it.</summary>
public sealed record NameCorrectionRequest(string? Choice);

/// <summary>Both optional; a date of birth, when given, decides the age (owner, 23 October 2026).</summary>
public sealed record AgeUpdate(DateOnly? DateOfBirth, int? Age, bool Confirmed=false);

public sealed record DobGrantRequest(string? Reason);
public sealed record DobGrantView(Guid Id,Guid AccountId,DateTimeOffset CreatedAt,DateTimeOffset ExpiresAt,DateTimeOffset? ConsumedAt,DateTimeOffset? RevokedAt);
public sealed record DobHistoryView(Guid Id,DateOnly PreviousDateOfBirth,DateTimeOffset ChangedAt);

/// <summary>
/// #185 (D341): one of the member's own open sessions. Handle is an opaque per-session value, never Keycloak's session id.
/// Device is web, app or other (the Swoovr client signed in to); Keycloak reports no browser or device name, and no address is shown.
/// </summary>
public sealed record SignInSessionView(string Handle, string Device, DateTimeOffset Started, DateTimeOffset LastActive, bool Current);

/// <summary>#185: a linked Apple/Google sign-in: provider alias and label only. CanUnlink is false when it is the only sign-in method left.</summary>
public sealed record LinkedSignInView(string Provider, string Label, bool CanUnlink);

/// <summary>#185: Security &amp; access → Active sessions and Linked sign-ins. CurrentKnown is false when this session can't be identified.</summary>
public sealed record SignInsView(IReadOnlyList<SignInSessionView> Sessions, IReadOnlyList<LinkedSignInView> Linked, bool HasPassword, bool HasPasskey, bool CurrentKnown);

/// <summary>Problem codes the API returns in a problem response's "code" extension.</summary>
public static class ProblemCodes
{
    /// <summary>#185: removing this linked sign-in would leave no way to sign in.</summary>
    public const string LastSignInMethod="last-sign-in-method";
    /// <summary>#185: the session to end is the caller's own; use Sign out instead.</summary>
    public const string CurrentSession="current-session";
    /// <summary>#185: the members realm couldn't be read or changed; nothing was changed.</summary>
    public const string IdentityUnavailable="identity-unavailable";
    public const string RegisteredNamesRequired="registered-names-required";
    public const string DobConfirmationRequired="dob-confirmation-required";
    public const string RecordChanged="record-changed";
    public const string PolicyAcceptanceRequired="policy-acceptance-required";
    public const string IdentifierRestricted = "identifier-restricted";
    public const string IdentifierCheckUnavailable = "identifier-check-unavailable";
    public const string PersistenceUnavailable = "persistence-unavailable";
    public const string AccountLocked = "account-locked";
    public const string BetaNotEnrolled = "beta-not-enrolled";
    public const string InvalidAge = "invalid-age";
    public const string StaleSession = "stale-session";
    public const string AccountDeletionPending = "account-deletion-pending";
    public const string RecentlyDisconnected = "recently-disconnected";
    /// <summary>D534 (issue 833): new requests can't be sent to this person in this mode right now; never says why.</summary>
    public const string RequestsUnavailable = "requests-unavailable";
    /// <summary>D535 (issue 832): the member paused this mode themselves; they resume it to discover or send requests here.</summary>
    public const string ModePaused = "mode-paused";
    public const string InvalidPhone = "invalid-phone";
    public const string PhoneCodeCooldown = "phone-code-cooldown";
    public const string PhoneCodeLimit = "phone-code-limit";
    public const string PhoneCodeWrong = "phone-code-wrong";
    public const string PhoneCodeExpired = "phone-code-expired";
    public const string PhoneInUse = "phone-in-use";
    public const string PhoneAlreadyVerified = "phone-already-verified";
    public const string PhoneSendFailed = "phone-send-failed";
    public const string PhoneVerificationRequired = "phone-verification-required";
    public const string NotConnected = "not-connected";
    public const string DeletionNotAllowed = "deletion-not-allowed";
    public const string DeletionAlreadyPending = "deletion-already-pending";
    public const string DeletionNotPending = "deletion-not-pending";
    public const string ConfirmationRequired = "confirmation-required";
    public const string ExportTooSoon = "export-too-soon";
    public const string ExportUnavailable = "export-unavailable";
    public const string InvalidRequest = "invalid-request";
    /// <summary>Issue 588 (D445): another banner is already switched on for that placement.</summary>
    public const string SiteBannerPlacementTaken = "site-banner-placement-taken";
    /// <summary>D424 (#530): Photo Verified refusals.</summary>
    public const string PhotoVerificationNeedsPhoto = "photo-verification-needs-photo";
    public const string PhotoVerificationLimit = "photo-verification-limit";
    public const string PhotoVerificationCode = "photo-verification-code";
    public const string PhotoVerificationPending = "photo-verification-pending";
    public const string PhotoVerificationStale = "photo-verification-stale";
    public const string CouponInvalid = "coupon-invalid";
    public const string TooManyAttempts = "too-many-attempts";
    public const string InvalidProfile = "invalid-profile";
    public const string UnknownMode = "unknown-mode";
    public const string InvalidMode = "invalid-mode";
    public const string TooManyIntentions = "too-many-intentions";
    public const string BotModeNotAuthorised = "bot-mode-not-authorised";
    public const string NotABot = "not-a-bot";
    /// <summary>D483: a bot profile created without sign-in stays a bot; there is no person to hand the account to.</summary>
    public const string BotProfileWithoutSignIn = "bot-profile-without-sign-in";
    public const string NotAvailable = "not-available";
    public const string BotCannotInitiate = "bot-cannot-initiate";
    /// <summary>D507 (#765): the card was answered or replaced by a newer one.</summary>
    public const string BotCardStale = "bot-card-stale";
    /// <summary>D507: the card never offered that option (or it is a link, opened in the client).</summary>
    public const string BotOptionUnknown = "bot-option-unknown";
    /// <summary>Issue 763 (D505): a save named a revision that is no longer current; reload and try again.</summary>
    public const string RevisionConflict = "revision-conflict";
    /// <summary>Issue 763 (D505): only the closed lists of bot languages and capabilities.</summary>
    public const string UnknownLanguage = "unknown-language";
    public const string UnknownCapability = "unknown-capability";
    /// <summary>Issue 763 (D505): a member an Admin marked as a bot signs in and manages their own photos.</summary>
    public const string BotSignsIn = "bot-signs-in";
    public const string AlreadyConnected = "already-connected";
    public const string RequestPending = "request-pending";
    public const string RecentlyDeclined = "recently-declined";
    public const string TooManyRequests = "too-many-requests";
    public const string RequestSettled = "request-settled";
    public const string UnknownPlace = "unknown-place";
    public const string InvalidTripDates = "invalid-trip-dates";
    public const string ItineraryNotBackToBack = "itinerary-not-back-to-back";
    public const string TripOverlaps = "trip-overlaps";
    public const string TripCancelled = "trip-cancelled";
    public const string NotLocal = "not-local";
    public const string TooManyTrips = "too-many-trips";
    public const string ModeNotEnabled = "mode-not-enabled";
    public const string FounderPlacesFull = "founder-places-full";
    public const string AlreadyFounder = "already-founder";
    public const string NoVerifiedEmail = "no-verified-email";
    public const string NotConfigured = "not-configured";
    public const string HomeCityRequired = "home-city-required";
    /// <summary>Issue 389 (D382): the text picture contains an email address, link, handle or phone number.</summary>
    public const string PictureTextContact = "picture-text-contact";
    /// <summary>D382: that onboarding step can't be continued past yet (or isn't one that can be).</summary>
    public const string OnboardingStepIncomplete = "onboarding-step-incomplete";
    public const string MarketNotOpen = "market-not-open";
    public const string HomeMarketLocked = "home-market-locked";
    public const string UnknownMarket = "unknown-market";
    public const string AgeVerificationRequired = "age-verification-required";
    public const string VerificationNotConfigured = "verification-not-configured";
    public const string VerificationProviderFailed = "verification-provider-failed";
    public const string VerificationAttemptUsed = "verification-attempt-used";
    public const string AlreadyVerified = "already-verified";
    public const string FounderNotEligible = "founder-not-eligible";
    public const string AccountSuspended = "account-suspended";
    public const string AccountRestricted = "account-restricted";
    public const string Restricted = "restricted";
    public const string UnknownCategory = "unknown-category";
    public const string UnsupportedSubject = "unsupported-subject";
    public const string InvalidReport = "invalid-report";
    public const string ModerationNotPermitted = "moderation-not-permitted";
    public const string AppealNotAllowed = "appeal-not-allowed";
    public const string InvalidEntitlement = "invalid-entitlement";
    public const string DateOfBirthRequired = "date-of-birth-required";
    public const string DateOfBirthLocked = "date-of-birth-locked";
    public const string DatingDetailsRequired = "dating-details-required";
    public const string InvalidFilter = "invalid-filter";
    public const string PlusRequired = "plus-required";
    /// <summary>D538 (#837): the mode already has the most filter presets (5).</summary>
    public const string PresetLimit = "preset-limit";
    /// <summary>D538: another preset in this mode already has that name (ignoring case).</summary>
    public const string PresetNameTaken = "preset-name-taken";
    /// <summary>D142, D149: a traveller may browse a destination but not start contact there until arrival is confirmed.</summary>
    public const string ArrivalRequired = "arrival-required";
    /// <summary>D149: the trip's arrival date hasn't been reached at the destination.</summary>
    public const string ArrivalTooEarly = "arrival-too-early";
    /// <summary>D149: no usable device location (missing, stale, from the future or too inaccurate).</summary>
    public const string LocationUnusable = "location-unusable";
    /// <summary>D348, #279: Near me needs a fresh device reading first.</summary>
    public const string LocationRequired = "location-required";
    /// <summary>D149: the device location is outside the destination market.</summary>
    public const string LocationOutsideMarket = "location-outside-market";
    /// <summary>D142, D149: the trip is cancelled, over, or in a market that isn't open.</summary>
    public const string TripNotLive = "trip-not-live";
    /// <summary>D142: Traveller Search opens 14 days before arrival, while the trip is visible, and not in the member's own market.</summary>
    public const string SearchNotOpen = "search-not-open";
    /// <summary>D143: a message must be 1–2,000 characters of text.</summary>
    public const string InvalidMessage = "invalid-message";
    /// <summary>D143: delete for both only by the sender within five minutes.</summary>
    public const string DeleteWindowPassed = "delete-window-passed";
    /// <summary>D166: there's no date-of-birth correction open for this member (none was needed, or it was used).</summary>
    public const string DobCorrectionNotOpen = "dob-correction-not-open";
    public const string NameCorrectionNotOpen = "name-correction-not-open";
    /// <summary>Issue 688: the member already has an ID verification attempt they can start.</summary>
    public const string AttemptAlreadyAllowed = "attempt-already-allowed";
    /// <summary>Issue 692: a manual ID or Photo Verified needs a note of what was checked.</summary>
    public const string NoteRequired = "note-required";
    public const string NameCheckOpen = "name-check-open";
    public const string InvalidMeetup = "invalid-meetup";
    /// <summary>Issue 544 (D455): a shared location with no valid point, or a label that is too long.</summary>
    public const string InvalidLocation = "invalid-location";
    /// <summary>Issue 448 (D457): an unknown or not yet available profile detail; a value or modes it doesn't accept.</summary>
    public const string UnknownProfileDetail = "unknown-profile-detail", InvalidProfileDetail = "invalid-profile-detail";
    /// <summary>D463: free text (a profile detail or a photo caption) with a phone number, email address, link or handle.</summary>
    public const string ProfileTextContact = "profile-text-contact";
    /// <summary>D533 (issue 838): a request's introduction that is too long or has more than a few lines, or one sent to an official bot.</summary>
    public const string InvalidIntroduction = "invalid-introduction";
    /// <summary>D464 (#450): a fourth prompt answer; remove one first.</summary>
    public const string ProfilePromptLimit = "profile-prompt-limit";
    /// <summary>D473 (#663): a sensitive identity or background detail needs the member's consent first (RestrictedDetailState).</summary>
    public const string ConsentRequired = "consent-required";
    public const string MeetupPending = "meetup-pending";
    public const string MeetupNotOpen = "meetup-not-open";
    /// <summary>Issue 839 (D543): a meet-up feedback answer that isn't one of the choices, or a note too long.</summary>
    public const string InvalidMeetupFeedback = "invalid-meetup-feedback";
    /// <summary>Issue 533: the name on the ID isn't a valid registered name as it is; ask Swoovr to check it instead.</summary>
    public const string IdNameNotUsable = "id-name-not-usable";
    /// <summary>D166: the date of birth is changed through the one-time correction prompt, not the ordinary form.</summary>
    public const string DobCorrectionRequired = "dob-correction-required";
    /// <summary>D166: an admin is reviewing the date of birth; it can't be changed meanwhile.</summary>
    public const string DobUnderReview = "dob-under-review";
    /// <summary>Issue 488 (D413): the admin hasn't seen the ID since the member's date last changed.</summary>
    public const string IdNotViewed = "id-not-viewed";
    /// <summary>Issue 488 (D413): ID Verified was removed; a review never restores it.</summary>
    public const string IdBadgeRemoved = "id-badge-removed";
    /// <summary>D189: a hold needs a reason (up to 1,000 characters).</summary>
    public const string HoldReasonRequired = "hold-reason-required";
    /// <summary>D189: a hold names 1–20 existing accounts; named conversations must involve one of them; an admin's only the case's people.</summary>
    public const string HoldScopeInvalid = "hold-scope-invalid";
    /// <summary>D189: the period must run forwards and the review fall due within a year.</summary>
    public const string HoldDatesInvalid = "hold-dates-invalid";
    /// <summary>D189: an admin opens only a provisional hold, and only from a case.</summary>
    public const string HoldCaseRequired = "hold-case-required";
    /// <summary>D189: the hold has been released.</summary>
    public const string HoldReleased = "hold-released";
    /// <summary>D189: only a provisional hold can be confirmed.</summary>
    public const string HoldNotProvisional = "hold-not-provisional";
    /// <summary>D189: an export needs a purpose; a disclosure needs agency, officer, reference, a listed legal basis and how it was verified.</summary>
    public const string DisclosureInvalid = "disclosure-invalid";
    /// <summary>D189: no evidence key is configured, so nothing can be preserved.</summary>
    public const string EvidenceNotConfigured = "evidence-not-configured";
    /// <summary>D191: opening a verified identity record needs a recorded purpose.</summary>
    public const string PurposeRequired = "purpose-required";
    /// <summary>D195 (§7): a legal hold covers this record (or hold status couldn't be checked), so it can't be deleted.</summary>
    public const string HeldByLegalHold = "held-by-legal-hold";
    /// <summary>D195 (§7): release is approved only by an officer who neither placed nor confirmed the hold.</summary>
    public const string HoldReleaseNotIndependent = "hold-release-not-independent";
    /// <summary>D195 (§7): other live holds cover the same accounts; confirm they were checked before releasing.</summary>
    public const string HoldOverlapsUnchecked = "hold-overlaps-unchecked";
    /// <summary>D195: a law-enforcement case field or step is missing or invalid.</summary>
    public const string LeCaseInvalid = "le-case-invalid";
    /// <summary>D195 (§3.2): the requester hasn't been independently verified.</summary>
    public const string LeNotVerified = "le-not-verified";
    /// <summary>D195 (§3): no legal assessment recorded yet.</summary>
    public const string LeNotAssessed = "le-not-assessed";
    /// <summary>D195 (APP 6.5): relying on APP 6.2(e) needs the written note first.</summary>
    public const string LeApp65Required = "le-app65-required";
    /// <summary>D195 (§5): the approver must not be the case owner (except a break-glass emergency approval).</summary>
    public const string LeNotSeparated = "le-not-separated";
    /// <summary>D195 (§13): the case is closed.</summary>
    public const string LeCaseClosed = "le-case-closed";
    /// <summary>D195: that request was already decided.</summary>
    public const string LeAlreadyDecided = "le-already-decided";
    /// <summary>D195 (§13): the closure checklist isn't complete.</summary>
    public const string LeClosureIncomplete = "le-closure-incomplete";
    /// <summary>D195 (§7, §10): a review or reconsideration date is out of range (30 days for a temporary hold).</summary>
    public const string LeDateInvalid = "le-date-invalid";
    /// <summary>#88: this needs a time-limited elevated access grant for the capability (with a recorded purpose).</summary>
    public const string ElevatedAccessRequired = "elevated-access-required";
    /// <summary>#88: the grant has expired or was revoked; ask for a new one.</summary>
    public const string GrantExpired = "grant-expired";
    /// <summary>#88: the grant was renewed the maximum number of times; ask for a new one.</summary>
    public const string GrantRenewalLimit = "grant-renewal-limit";
    /// <summary>#88: a bulk export needs a second officer's approval; the problem carries the pending approval's id.</summary>
    public const string BulkExportApprovalRequired = "bulk-export-approval-required";
    /// <summary>#90: too many searches or filter changes in the last hour (so repeated queries can't locate anyone).</summary>
    public const string SearchLimit = "search-limit";
    /// <summary>#88 (procedure §5): a conflict of interest keeps this staff member away from that member's records.</summary>
    public const string ConflictOfInterest = "conflict-of-interest";
    /// <summary>D203: photo uploads and storage.</summary>
    public const string MediaUnavailable = "media-unavailable";
    /// <summary>Issue 543 (D456): not one of the member's own approved library photos.</summary>
    public const string PhotoNotFound = "photo-not-found";
    public const string PhotoTooBig = "photo-too-big";
    public const string PhotoUnsupported = "photo-unsupported";
    public const string PhotoInvalid = "photo-invalid";
    /// <summary>The malware scan refused the photo; nothing was stored.</summary>
    public const string PhotoRefused = "photo-refused";
    /// <summary>The photo couldn't be checked for malware right now (scanner unavailable); nothing was stored.</summary>
    public const string PhotoCheckUnavailable = "photo-check-unavailable";
    /// <summary>D525 (Q208, #449): voice introductions. Unavailable: switched off for this host, or no audio processor (never a fake success).</summary>
    public const string VoiceUnavailable = "voice-unavailable";
    public const string VoiceInvalid = "voice-invalid";
    public const string VoiceTooBig = "voice-too-big";
    public const string VoiceTooLong = "voice-too-long";
    public const string VoiceUnsupported = "voice-unsupported";
    public const string PhotoLimit = "photo-limit";
    public const string UploadLimit = "upload-limit";
    public const string UnknownPhoto = "unknown-photo";
    public const string PhotoNotApproved = "photo-not-approved";
    public const string InvalidPlacement = "invalid-placement";
    /// <summary>#231 private albums and explicit media.</summary>
    public const string AlbumLimit = "album-limit";
    public const string AlbumFull = "album-full";
    public const string UnknownAlbum = "unknown-album";
    public const string InvalidAlbum = "invalid-album";
    public const string AlbumOnlyPhoto = "album-only-photo";
    public const string IdVerificationRequired = "id-verification-required";
    /// <summary>Issue 818 (D539): social links and websites.</summary>
    public const string InvalidSocialLink = "invalid-social-link", SocialModeNotAllowed = "social-mode-not-allowed", SocialPlatformDisabled = "social-platform-disabled",
        SocialLinkStale = "social-link-stale", SocialLinkUnavailable = "social-links-unavailable";
    public const string AlbumApprovalNotAllowed = "album-approval-not-allowed";
    public const string InvalidDecision = "invalid-decision";
    /// <summary>#103: safety resources.</summary>
    public const string UnknownCountry = "unknown-country";
    public const string InvalidResource = "invalid-resource";
    /// <summary>#49: notification settings and push devices.</summary>
    public const string InvalidSettings = "invalid-settings";
    public const string InvalidDevice = "invalid-device";
    public const string DeviceLimit = "device-limit";
    /// <summary>#50: a support reference that matches no report.</summary>
    public const string UnknownReference = "unknown-reference";
    /// <summary>#41, D203: photo attachments in chat.</summary>
    public const string AttachmentLimit = "attachment-limit";
    public const string PhotosOff = "photos-off";
    /// <summary>D466 (#431 §4): an explicit album photo this person can't receive now; never says why (D423).</summary>
    public const string ExplicitNotAccepted = "explicit-not-accepted";
    /// <summary>D466: the album isn't shared in any mode the two members are connected in.</summary>
    public const string AlbumNotShared = "album-not-shared";
    /// <summary>D470 (#653): the album is already shared in this chat (stop it first), or has no approved photos to share.</summary>
    public const string AlbumAlreadyShared = "album-already-shared";
    public const string AlbumEmpty = "album-empty";
    /// <summary>D479 (#569): the pair already has an album request from the last 30 days (either way round; never how it was answered).</summary>
    public const string AlbumRequestLimit = "album-request-limit";
    public const string InvalidClosing = "invalid-closing";
    /// <summary>#300 (D380): the sender reached the recipient's unanswered-message limit; they can write again once the recipient replies.</summary>
    public const string UnansweredLimit = "unanswered-limit";
    /// <summary>D499 (#86): a report image that can't be attached (not the reporter's own report image, refused, too old or already
    /// used), and the reporter's daily report-image limit. Both read the same whatever the reason.</summary>
    public const string ReportAttachmentInvalid = "report-attachment-invalid";
    /// <summary>Q207 (D522): a case about staff needs a proposal signed off by an admin and the Trust and Safety Leader.</summary>
    public const string SignOffRequired = "sign-off-required";
    /// <summary>Q207 (D522): this person can't approve or reject this proposal (their own, already approved, or not eligible), or none is pending.</summary>
    public const string SignOffRefused = "sign-off-refused";
    /// <summary>Q218.1 A (D522): two accounts already hold Trust and Safety Leader (the owner and one deputy); remove one first.</summary>
    public const string LeaderLimit = "ts-leader-limit";
    /// <summary>#797 (D568): more than is left of the payment, or a decision that needs another person.</summary>
    public const string RefundTooMuch = "refund-too-much";
    public const string RefundNeedsAnother = "refund-needs-another-person";
    /// <summary>D575: more than one member has this email address.</summary>
    public const string BillingSharedEmail = "billing-shared-email";
    /// <summary>Q207 (D522): the case is assigned to another reviewer.</summary>
    public const string CaseAssigned = "case-assigned";
    public const string ReportAttachmentLimit = "report-attachment-limit";
}

public sealed record CouponRequest(string Code);
public sealed record FounderGrantView(int Place, bool EmailSent);
/// <summary>A founder token as staff see it: never the code itself.</summary>
public sealed record FounderTokenView(Guid Id, int Place, int SecretVersion, string Status, DateTimeOffset IssuedAt,
    DateTimeOffset? InvalidatedAt, string? InvalidatedReason);

public sealed record BetaEnrolmentRequest(string Email);
public sealed record BetaEnrolmentView(Guid Id, string Email, DateTimeOffset CreatedAt, string State, DateTimeOffset? ActivatedAt,
    string IosDistributionState="not-recorded",long IosDistributionRevision=0,DateTimeOffset? IosDistributionChangedAt=null,string IosDistributionSource="not-recorded",string InvitationState="not-queued",int InvitationAttempts=0,DateTimeOffset? InvitationQueuedAt=null,DateTimeOffset? InvitationCompletedAt=null,string? MemberName=null,string? FirstName=null,string? LastName=null);
public sealed record BetaEnrolmentPage(IReadOnlyList<BetaEnrolmentView> Items,int Total,int Page,int Size);
public sealed record IosDistributionUpdate(string State,long ExpectedRevision,bool Confirm);
/// <summary>#384 (D381): staff ask for the beta invitation email for a pending enrolment, with an explicit confirmation.</summary>
public sealed record BetaInvitationRequest(bool Confirm);

public sealed record InvitationRequest(string Email, string Role, Guid? VenueId);
public sealed record InvitationView(Guid Id, string Email, string Realm, string Role, Guid? VenueId, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, string State);

/// <summary>An account as staff see it in search results. No email, issuer or subject.</summary>
public sealed record AccountView(Guid Id, string Realm, string Status, string? StatusReason, string? AgeStatus, DateTimeOffset CreatedAt,string? RegisteredName=null);
/// <summary>D307 staff account search result: registered names, age, home city, ID verified, email and verified mobile.</summary>
public sealed record AccountSearchHit(Guid Id, string Kind, string? FirstName, string? LastName, int? Age, string? City, bool IdVerified,
    string? Email, string? Phone, string Status, string? DisplayName);
public sealed record AccountSearchResult(string Kind, IReadOnlyList<AccountSearchHit> Items, int Total);

/// <summary>Admin requests for official bots and staff affiliation (Q11, D108).</summary>
public sealed record BotClassificationRequest(bool Bot);
public sealed record BotModesRequest(IReadOnlyList<string>? Modes);
public sealed record BotModesView(IReadOnlyList<string> Modes);
/// <summary>
/// D483 (#683): Admin → Bots. SignIn is false for a bot profile created in Admin, which has no sign-in credentials and never
/// will; true for a member account an Admin reclassified as a bot. Modes and Markets are where it may be listed.
/// D494 (issue 735): Welcome is the fixed first message it posts when it accepts a member's request into a new chat (null: none).
/// </summary>
public sealed record BotProfileView(Guid Id, string? DisplayName, string Status, bool SignIn, IReadOnlyList<string> Modes, IReadOnlyList<string> Markets,
    DateTimeOffset CreatedAt, string? Welcome = null);
/// <summary>D483: "Create bot profile": a display name (up to 40 characters) and the modes and markets (`*` every open market) it is listed in.
/// D494 (issue 735): an optional welcome message, up to 1,000 characters.</summary>
public sealed record BotProfileRequest(string? DisplayName, IReadOnlyList<string>? Modes, IReadOnlyList<string>? Markets, string? Welcome = null);
/// <summary>D494 (issue 735): set (up to 1,000 characters) or clear (blank or null) a bot's welcome message. Only new chats get the change.</summary>
public sealed record BotWelcomeRequest(string? Welcome);
public sealed record BotWelcomeView(string? Welcome);
/// <summary>D483: the account page's Bot section.</summary>
public sealed record BotStateView(bool Bot, bool SignIn, IReadOnlyList<string> Modes, IReadOnlyList<string> Markets);
/// <summary>
/// Issue 763 (D505, DEFAULT): an official bot's profile details for Admin → Bots. Plain text only. Languages are short codes and
/// Capabilities machine ids, each from a closed list. Revision is what a save must name as ExpectedRevision (0 before the first
/// save). Photo is the approved photo members see (a short-lived link Admin shows through its media proxy); Pending is a new
/// photo still being checked (no link). Mode-specific greetings and personality are not here (issue 761).
/// </summary>
public sealed record BotProfileDetailsView(Guid Id, string? DisplayName, string? Headline, string? ShortBio, string? Description, IReadOnlyList<string> Languages,
    IReadOnlyList<string> Capabilities, long Revision, bool SignIn, BotPhotoView? Photo = null, BotPhotoView? Pending = null);
public sealed record BotProfileDetailsRequest(string? Headline, string? ShortBio, string? Description, IReadOnlyList<string>? Languages, IReadOnlyList<string>? Capabilities,
    long ExpectedRevision);
/// <summary>Issue 763: one bot photo. State is the member photo state (approved, checking, in-review, not-approved); Link only when approved.</summary>
public sealed record BotPhotoView(Guid Id, string State, string? Link, DateTimeOffset CreatedAt);
public sealed record StaffAffiliationRequest(bool Active, string? ReasonCode = null);

/// <summary>Admin view and replacement of one market (D125, D146): status planned, beta, active or suspended; one or more
/// areas (a GeoNames city and a radius); the modes it offers. HomeMembers counts members, never names them.</summary>
public sealed record MarketAreaView(int CentreCityId, double RadiusKm);
public sealed record MarketAdminView(string Id, string Name, string Status, IReadOnlyList<MarketAreaView> Areas, IReadOnlyList<string> Modes, int HomeMembers);
public sealed record MarketUpdate(string? Name, string? Status, IReadOnlyList<MarketAreaView>? Areas, IReadOnlyList<string>? Modes);
/// <summary>The markets an official bot is assigned to; `*` is every open market (D125 rules 38–41).</summary>
public sealed record BotMarketsRequest(IReadOnlyList<string>? Markets);
public sealed record BotMarketsView(IReadOnlyList<string> Markets);

/// <summary>
/// The member's ID verification (D126–D129): their status, the latest attempt's state, Didit's hosted link while a
/// session is open, whether they may start one (or why not), and whether this is Didit's test mode (D147; never
/// presented as a live check). AgeCheckRequired is the age-assurance gate (D127).
/// </summary>
public sealed record IdVerificationView(string IdStatus, DateTimeOffset? CheckedAt, string? AttemptState, string? Url, bool CanStart,
    string? Refusal, bool Available, bool TestMode, bool AgeCheckRequired);
/// <summary>"web" or "app": picks a configured return address, never one from the client.</summary>
public sealed record StartVerification(string Client);
/// <summary>An attempt as admins see it (D129): outcome and operational metadata only, never document data.</summary>
public sealed record IdAttemptAdminView(Guid Id, string State, string ProviderStatus, bool Started, bool SelfService, bool? Adult,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt);
public sealed record AdminVerificationView(string IdStatus, bool CanRequestIdVerification, string AgeStatus, IReadOnlyList<IdAttemptAdminView> Attempts, bool OpenDobReview = false);
public sealed record AgeAssuranceRequest(bool NeedsVerification);
/// <summary>The founder allocation job's result (D130): counts only.</summary>
public sealed record FounderAllocationView(int Stamped, int Allocated, int Skipped, int PlacesLeft);

/// <summary>
/// D495 (#197): what a <c>403 restricted</c> problem adds. <c>limit</c> names the paused feature (requests, messages,
/// photos or discovery) and <c>until</c> is when the restriction ends, or null when it has no end date.
/// </summary>
public sealed record RestrictedFeatureProblem(string? Limit, DateTimeOffset? Until)
{
    public const string LimitField = "limit";
    public const string UntilField = "until";
}
