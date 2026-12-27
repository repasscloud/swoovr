using System.Text;
using Microsoft.EntityFrameworkCore;
using Swoovr.Domain;

namespace Swoovr.Infrastructure.Persistence;

/// <summary>
/// The application database (DEFAULT PostgreSQL). Holds what Keycloak does not (D55):
/// accounts keyed by (issuer, subject), roles, invitations, profile flags, age details, beta
/// enrolments (D62), founder places and tokens (D65), connection modes and members' mode settings (D92), badge order
/// and bot mode authorisations (Q11), markets with their areas, modes and bot assignments (D125)
/// and the audit log. Names are snake_case; enums are stored as their names
/// so a reordered enum can never change stored meaning.
/// </summary>
public sealed class SwoovrDbContext(DbContextOptions<SwoovrDbContext> options) : DbContext(options)
{
    public DbSet<TrustedContact> TrustedContacts => Set<TrustedContact>();
    public DbSet<MeetingSafetySession> MeetingSafetySessions => Set<MeetingSafetySession>();
    public DbSet<MeetingSafetyRecipient> MeetingSafetyRecipients => Set<MeetingSafetyRecipient>();
    public DbSet<MeetingSafetyLink> MeetingSafetyLinks => Set<MeetingSafetyLink>();
    public DbSet<MeetingSafetyCheckIn> MeetingSafetyCheckIns => Set<MeetingSafetyCheckIn>();
    public DbSet<MeetingSafetyEvent> MeetingSafetyEvents => Set<MeetingSafetyEvent>();
    public DbSet<MeetingSafetyOutbox> MeetingSafetyOutbox => Set<MeetingSafetyOutbox>();
    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<EmailRetirementOperation> EmailRetirementOperations => Set<EmailRetirementOperation>();
    public DbSet<EmailRetirementReview> EmailRetirementReviews => Set<EmailRetirementReview>();
    public DbSet<BannedIdentifier> BannedIdentifiers => Set<BannedIdentifier>();
    public DbSet<BanDispositionReview> BanDispositionReviews => Set<BanDispositionReview>();
    public DbSet<BanDisposition> BanDispositions => Set<BanDisposition>();
    public DbSet<BanTransition> BanTransitions => Set<BanTransition>();
    public DbSet<BanCaseNote> BanCaseNotes => Set<BanCaseNote>();
    public DbSet<BanCheckAttempt> BanCheckAttempts => Set<BanCheckAttempt>();
    public DbSet<RoleGrant> RoleGrants => Set<RoleGrant>();
    public DbSet<AccountLock> AccountLocks => Set<AccountLock>();
    public DbSet<VerificationOverride> VerificationOverrides => Set<VerificationOverride>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<MemberProfile> MemberProfiles => Set<MemberProfile>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<BetaEnrolment> BetaEnrolments => Set<BetaEnrolment>();
    public DbSet<FounderPlace> FounderPlaces => Set<FounderPlace>();
    public DbSet<FounderToken> FounderTokens => Set<FounderToken>();
    public DbSet<ConnectionMode> ConnectionModes => Set<ConnectionMode>();
    public DbSet<ModeIntention> ModeIntentions => Set<ModeIntention>();
    public DbSet<MemberMode> MemberModes => Set<MemberMode>();
    public DbSet<MemberModeIntention> MemberModeIntentions => Set<MemberModeIntention>();
    public DbSet<BadgeDefinition> BadgeDefinitions => Set<BadgeDefinition>();
    public DbSet<BotModeAuthorisation> BotModeAuthorisations => Set<BotModeAuthorisation>();
    public DbSet<ConnectionRequest> ConnectionRequests => Set<ConnectionRequest>();
    public DbSet<Block> Blocks => Set<Block>();
    public DbSet<GeoCity> GeoCities => Set<GeoCity>();
    public DbSet<GeoCityName> GeoCityNames => Set<GeoCityName>();
    public DbSet<Market> Markets => Set<Market>();
    public DbSet<MarketArea> MarketAreas => Set<MarketArea>();
    public DbSet<MarketMode> MarketModes => Set<MarketMode>();
    public DbSet<BotMarket> BotMarkets => Set<BotMarket>();
    public DbSet<BotProfileDetails> BotProfileDetails => Set<BotProfileDetails>();
    public DbSet<MarketInterest> MarketInterests => Set<MarketInterest>();
    public DbSet<Trip> Trips => Set<Trip>();
    public DbSet<HomeCityDay> HomeCityDays => Set<HomeCityDay>();
    public DbSet<HomeCityCheck> HomeCityChecks => Set<HomeCityCheck>();
    public DbSet<MemberLocation> MemberLocations => Set<MemberLocation>();
    public DbSet<MemberAvailability> MemberAvailabilities => Set<MemberAvailability>();
    public DbSet<DobReview> DobReviews => Set<DobReview>();
    public DbSet<DobReviewIdView> DobReviewIdViews => Set<DobReviewIdView>();
    public DbSet<AccountEscalation> AccountEscalations => Set<AccountEscalation>();
    public DbSet<SiteBanner> SiteBanners => Set<SiteBanner>();
    public DbSet<SwoovrPlace> SwoovrPlaces => Set<SwoovrPlace>();
    public DbSet<SwoovrPlacePhoto> SwoovrPlacePhotos => Set<SwoovrPlacePhoto>();
    public DbSet<VenueOrganisation> VenueOrganisations => Set<VenueOrganisation>();
    public DbSet<PlaceClaim> PlaceClaims => Set<PlaceClaim>();
    public DbSet<MemberFavourite> MemberFavourites => Set<MemberFavourite>();
    public DbSet<Broadcast> Broadcasts => Set<Broadcast>();
    public DbSet<NameChangeReview> NameChangeReviews => Set<NameChangeReview>();
    public DbSet<SocialLink> SocialLinks => Set<SocialLink>();
    public DbSet<SocialLinkMode> SocialLinkModes => Set<SocialLinkMode>();
    public DbSet<SocialLinkDecision> SocialLinkDecisions => Set<SocialLinkDecision>();
    public DbSet<SocialPlatformRestriction> SocialPlatformRestrictions => Set<SocialPlatformRestriction>();
    public DbSet<DobChangeGrant> DobChangeGrants => Set<DobChangeGrant>();
    public DbSet<DobChangeHistory> DobChangeHistories => Set<DobChangeHistory>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageHide> MessageHides => Set<MessageHide>();
    public DbSet<ConversationHide> ConversationHides => Set<ConversationHide>();
    public DbSet<ConversationArchive> ConversationArchives => Set<ConversationArchive>();
    public DbSet<BotTurn> BotTurns => Set<BotTurn>();
    public DbSet<BotConversationState> BotConversationStates => Set<BotConversationState>();
    public DbSet<BotCard> BotCards => Set<BotCard>();
    public DbSet<BotFlow> BotFlows => Set<BotFlow>();
    public DbSet<BotFlowVersion> BotFlowVersions => Set<BotFlowVersion>();
    public DbSet<BotFlowAssignment> BotFlowAssignments => Set<BotFlowAssignment>();
    public DbSet<BotHandoff> BotHandoffs => Set<BotHandoff>();
    /// <summary>D527 (#860): a handoff's thread after the question (member follow-ups and staff replies), copies that go with the handoff.</summary>
    public DbSet<BotHandoffMessage> BotHandoffMessages => Set<BotHandoffMessage>();
    public DbSet<BotInsightDay> BotInsightDays => Set<BotInsightDay>();
    public DbSet<Meetup> Meetups => Set<Meetup>();
    /// <summary>Issue 839 (D543): private post-meet-up safety feedback.</summary>
    public DbSet<MeetupFeedback> MeetupFeedback => Set<MeetupFeedback>();
    public DbSet<ConversationRead> ConversationReads => Set<ConversationRead>();
    public DbSet<Itinerary> Itineraries => Set<Itinerary>();
    public DbSet<IdVerificationAttempt> IdVerificationAttempts => Set<IdVerificationAttempt>();
    public DbSet<PhotoVerificationAttempt> PhotoVerificationAttempts => Set<PhotoVerificationAttempt>();
    public DbSet<PhotoVerificationMatch> PhotoVerificationMatches => Set<PhotoVerificationMatch>();
    public DbSet<PhotoReverificationRequest> PhotoReverificationRequests => Set<PhotoReverificationRequest>();
    public DbSet<MediaReviewFlag> MediaReviewFlags => Set<MediaReviewFlag>();
    public DbSet<DiditWebhookEvent> DiditWebhookEvents => Set<DiditWebhookEvent>();
    public DbSet<ReportCategory> ReportCategories => Set<ReportCategory>();
    public DbSet<SafetyHandoff> SafetyHandoffs => Set<SafetyHandoff>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<ModerationCase> ModerationCases => Set<ModerationCase>();
    public DbSet<CaseEvidence> CaseEvidence => Set<CaseEvidence>();
    public DbSet<CaseSignOff> CaseSignOffs => Set<CaseSignOff>();
    public DbSet<ReportAttachment> ReportAttachments => Set<ReportAttachment>();
    public DbSet<Sanction> Sanctions => Set<Sanction>();
    public DbSet<Appeal> Appeals => Set<Appeal>();
    public DbSet<MemberNotice> MemberNotices => Set<MemberNotice>();
    public DbSet<StaffMemberLink> StaffMemberLinks => Set<StaffMemberLink>();
    public DbSet<Entitlement> Entitlements => Set<Entitlement>();
    public DbSet<BillingCustomer> BillingCustomers => Set<BillingCustomer>();
    public DbSet<BillingSubscription> BillingSubscriptions => Set<BillingSubscription>();
    public DbSet<BillingOperation> BillingOperations => Set<BillingOperation>();
    public DbSet<BillingEvent> BillingEvents => Set<BillingEvent>();
    public DbSet<BillingJob> BillingJobs => Set<BillingJob>();
    public DbSet<FinancialEntry> FinancialEntries => Set<FinancialEntry>();
    public DbSet<RefundRequest> RefundRequests => Set<RefundRequest>();
    public DbSet<BillingAuditEntry> BillingAudit => Set<BillingAuditEntry>();
    public DbSet<ProfileOption> ProfileOptions => Set<ProfileOption>();
    public DbSet<MemberIdentity> MemberIdentities => Set<MemberIdentity>();
    /// <summary>Issue 448 (D457): optional profile details, one row per member and detail, published per mode.</summary>
    public DbSet<ProfileAttributeValue> ProfileAttributeValues => Set<ProfileAttributeValue>();
    /// <summary>D473: consent to sensitive identity and background details (no values; kept at most 24 months after it ends).</summary>
    public DbSet<RestrictedDetailConsent> RestrictedDetailConsents => Set<RestrictedDetailConsent>();
    public DbSet<ModeFilter> ModeFilters => Set<ModeFilter>();
    public DbSet<FilterPreset> FilterPresets => Set<FilterPreset>();
    public DbSet<DataExport> DataExports => Set<DataExport>();
    public DbSet<TerminatedEmailHold> TerminatedEmailHolds => Set<TerminatedEmailHold>();
    public DbSet<MemberPhone> MemberPhones => Set<MemberPhone>();
    public DbSet<PhoneCode> PhoneCodes => Set<PhoneCode>();
    public DbSet<ContactHistory> ContactHistories => Set<ContactHistory>();
    public DbSet<LegalHold> LegalHolds => Set<LegalHold>();
    public DbSet<LegalHoldScope> LegalHoldScopes => Set<LegalHoldScope>();
    public DbSet<EvidenceItem> EvidenceItems => Set<EvidenceItem>();
    public DbSet<CustodyEvent> CustodyEvents => Set<CustodyEvent>();
    public DbSet<EvidenceExport> EvidenceExports => Set<EvidenceExport>();
    public DbSet<Disclosure> Disclosures => Set<Disclosure>();
    public DbSet<VerifiedIdentity> VerifiedIdentities => Set<VerifiedIdentity>();
    public DbSet<IdentityAccess> IdentityAccesses => Set<IdentityAccess>();
    public DbSet<TerminatedPhoneHold> TerminatedPhoneHolds => Set<TerminatedPhoneHold>();
    public DbSet<LeCase> LeCases => Set<LeCase>();
    public DbSet<LeRequest> LeRequests => Set<LeRequest>();
    public DbSet<LeCasePerson> LeCasePeople => Set<LeCasePerson>();
    public DbSet<LeNotification> LeNotifications => Set<LeNotification>();
    public DbSet<LeTransfer> LeTransfers => Set<LeTransfer>();
    public DbSet<EvidenceRedaction> EvidenceRedactions => Set<EvidenceRedaction>();
    public DbSet<AccessGrant> AccessGrants => Set<AccessGrant>();
    public DbSet<SensitiveAccess> SensitiveAccessLog => Set<SensitiveAccess>();
    public DbSet<StaffExclusion> StaffExclusions => Set<StaffExclusion>();
    public DbSet<ExportApproval> ExportApprovals => Set<ExportApproval>();
    public DbSet<SecurityIncident> SecurityIncidents => Set<SecurityIncident>();
    public DbSet<SearchEvent> SearchEvents => Set<SearchEvent>();
    public DbSet<ProfileVersion> ProfileVersions => Set<ProfileVersion>();
    public DbSet<MediaEscalationDelivery> MediaEscalationDeliveries => Set<MediaEscalationDelivery>();
    public DbSet<MediaItem> MediaItems => Set<MediaItem>();
    public DbSet<MediaPlacement> MediaPlacements => Set<MediaPlacement>();
    public DbSet<MediaReviewView> MediaReviewViews => Set<MediaReviewView>();
    public DbSet<PhotoAlbum> PhotoAlbums => Set<PhotoAlbum>();
    public DbSet<PhotoAlbumItem> PhotoAlbumItems => Set<PhotoAlbumItem>();
    public DbSet<PhotoAlbumMode> PhotoAlbumModes => Set<PhotoAlbumMode>();
    public DbSet<AlbumShare> AlbumShares => Set<AlbumShare>();
    public DbSet<AlbumShareItem> AlbumShareItems => Set<AlbumShareItem>();
    public DbSet<AlbumRequest> AlbumRequests => Set<AlbumRequest>();
    public DbSet<ExplicitMediaPreference> ExplicitMediaPreferences => Set<ExplicitMediaPreference>();
    /// <summary>D525 (Q208, #449): the modes a member's voice introduction shows in.</summary>
    public DbSet<VoiceIntroMode> VoiceIntroModes => Set<VoiceIntroMode>();
    public DbSet<SafetyCountry> SafetyCountries => Set<SafetyCountry>();
    public DbSet<SafetyResource> SafetyResources => Set<SafetyResource>();
    public DbSet<SafetyRevision> SafetyRevisions => Set<SafetyRevision>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationDelivery> NotificationDeliveries => Set<NotificationDelivery>();
    public DbSet<NotificationSettings> NotificationSettings => Set<NotificationSettings>();
    public DbSet<NotificationModeMute> NotificationModeMutes => Set<NotificationModeMute>();
    public DbSet<PushDevice> PushDevices => Set<PushDevice>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Account>(account =>
        {
            account.HasIndex(a => new { a.Issuer, a.Subject }).IsUnique();
            // One live account per verified address within a realm; never used to merge (D38).
            account.HasIndex(a => new { a.Realm, a.Email });
            account.Property(a => a.Issuer).HasMaxLength(512);
            account.Property(a => a.Subject).HasMaxLength(255);
            account.Property(a => a.Email).HasMaxLength(254);
            account.Property(a => a.RegisteredFirstName).HasMaxLength(RegisteredNamePolicy.MaximumLength);
            account.Property(a => a.RegisteredLastName).HasMaxLength(RegisteredNamePolicy.MaximumLength);
            account.Property(a => a.StatusReason).HasMaxLength(64);
            // The purge job finds due deletions and expired tombstones (D170).
            account.HasIndex(a => new { a.Status, a.DeletionDueAt });
        });
        model.Entity<EmailRetirementOperation>(operation =>
        {
            // Restricted intent survives source deletion; no cascading destruction of uncertain provider work.
            operation.HasIndex(o => o.AccountId).IsUnique();
            operation.HasIndex(o => new { o.State, o.NextAttemptAt });
            operation.HasIndex(o => o.CaseId);
            operation.HasOne<BannedIdentifier>().WithMany().HasForeignKey(o=>o.RegistryId).OnDelete(DeleteBehavior.Restrict);
            operation.HasOne<ModerationCase>().WithMany().HasForeignKey(o=>o.CaseId).OnDelete(DeleteBehavior.Restrict);
            operation.Property(o => o.Outcome).HasMaxLength(32);
        });
        model.Entity<EmailRetirementReview>(review =>
        {
            review.HasOne<EmailRetirementOperation>().WithMany().HasForeignKey(r=>r.OperationId).OnDelete(DeleteBehavior.Restrict);
            review.HasIndex(r=>new{r.OperationId,r.ReviewedAt});
            review.Property(r=>r.Reason).HasMaxLength(BannedIdentifierPolicy.ReasonMax);
        });
        model.Entity<DataExport>(export =>
        {
            export.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            export.HasIndex(e => e.TokenHash).IsUnique();
            export.HasIndex(e => new { e.AccountId, e.CreatedAt });
        });
        model.Entity<MemberPhone>(phone =>
        {
            phone.HasKey(p => p.AccountId);
            phone.HasOne<Account>().WithOne().HasForeignKey<MemberPhone>(p => p.AccountId).OnDelete(DeleteBehavior.Cascade);
            phone.Property(p => p.Number).HasMaxLength(16);
            // DEFAULT (D181): one member account per verified number.
            phone.HasIndex(p => p.Number).IsUnique();
        });
        model.Entity<ContactHistory>(history =>
        {
            // D187: no foreign key, so a terminated member's history can outlive the tombstone's retention if needed.
            history.HasIndex(h => new { h.ContactType, h.LookupHmac });
            history.HasIndex(h => h.AccountId);
            history.HasIndex(h => h.RetainUntil);
            history.Property(h => h.ChangeReason).HasMaxLength(32);
        });
        // D189 (policy §3): legal holds and the restricted evidence store. No foreign keys to accounts or conversations,
        // so preserved evidence outlives its source; release resumes the independent review/police retention schedule.
        model.Entity<LegalHold>(hold =>
        {
            hold.HasIndex(h => h.SourceMediaId).IsUnique().HasFilter("source_media_id IS NOT NULL");
            hold.Property(h => h.Reason).HasMaxLength(LegalHoldPolicy.TextMax);
            hold.Property(h => h.ReleaseConditions).HasMaxLength(LegalHoldPolicy.TextMax);
            hold.Property(h => h.ReleaseReason).HasMaxLength(LegalHoldPolicy.TextMax);
            // Restricted append-only JSON-line disposition notes; each entry is validated to the text limit.
            hold.Property(h => h.Source).HasMaxLength(32);
            hold.HasIndex(h => new { h.Status, h.ReviewDue });
            hold.HasIndex(h => h.CaseId);
            hold.HasIndex(h => h.RetentionCaseIds).HasMethod("gin");
            hold.HasIndex(h => h.RelatedAccountIds).HasMethod("gin");
        });
        model.Entity<LegalHoldScope>(scope =>
        {
            scope.HasKey(s => new { s.HoldId, s.Kind, s.TargetId });
            scope.HasOne<LegalHold>().WithMany().HasForeignKey(s => s.HoldId).OnDelete(DeleteBehavior.Cascade);
            scope.HasIndex(s => s.TargetId);
        });
        model.Entity<EvidenceItem>(item =>
        {
            item.HasOne<LegalHold>().WithMany().HasForeignKey(i => i.HoldId).OnDelete(DeleteBehavior.Cascade);
            item.Property(i => i.Kind).HasMaxLength(32);
            item.Property(i => i.Source).HasMaxLength(64);
            item.Property(i => i.RecordId).HasMaxLength(64);
            item.HasIndex(i => new { i.HoldId, i.Kind, i.RecordId });
            // Q206 (D521): a report's sealed evidence has no hold; it belongs to its case and report and goes with them.
            item.HasOne<ModerationCase>().WithMany().HasForeignKey(i => i.CaseId).OnDelete(DeleteBehavior.Cascade);
            item.HasOne<Report>().WithMany().HasForeignKey(i => i.ReportId).OnDelete(DeleteBehavior.Cascade);
            item.HasIndex(i => i.CaseId);
            item.ToTable(t => t.HasCheckConstraint("ck_evidence_items_owner", "hold_id IS NOT NULL OR (case_id IS NOT NULL AND report_id IS NOT NULL)"));
        });
        model.Entity<CustodyEvent>(custody =>
        {
            custody.HasKey(c => c.Sequence);
            custody.Property(c => c.Sequence).UseIdentityAlwaysColumn();
            custody.HasOne<LegalHold>().WithMany().HasForeignKey(c => c.HoldId).OnDelete(DeleteBehavior.Restrict);
            custody.Property(c => c.Action).HasMaxLength(32);
            custody.Property(c => c.Detail).HasMaxLength(256);
            custody.HasIndex(c => new { c.HoldId, c.Sequence });
        });
        model.Entity<EvidenceExport>(export =>
        {
            export.HasOne<LegalHold>().WithMany().HasForeignKey(e => e.HoldId).OnDelete(DeleteBehavior.Restrict);
            export.HasIndex(e => e.TokenHash).IsUnique();
            export.Property(e => e.Purpose).HasMaxLength(LegalHoldPolicy.TextMax);
        });
        model.Entity<Disclosure>(disclosure =>
        {
            disclosure.HasOne<LegalHold>().WithMany().HasForeignKey(d => d.HoldId).OnDelete(DeleteBehavior.Restrict);
            disclosure.Property(d => d.Agency).HasMaxLength(200);
            disclosure.Property(d => d.Officer).HasMaxLength(200);
            disclosure.Property(d => d.Reference).HasMaxLength(200);
            disclosure.Property(d => d.LegalBasis).HasMaxLength(32);
            disclosure.Property(d => d.VerifiedHow).HasMaxLength(200);
        });
        model.Entity<LegalHold>(hold =>
        {
            hold.Property(h => h.LawfulBasis).HasMaxLength(LawEnforcementPolicy.ShortMax);
            hold.Property(h => h.RequestingBody).HasMaxLength(LawEnforcementPolicy.ShortMax);
            hold.Property(h => h.Kind).HasMaxLength(32);
            hold.HasIndex(h => h.LeCaseId);
        });
        model.Entity<EvidenceExport>(export =>
        {
            export.Property(e => e.CorrectionReason).HasMaxLength(LegalHoldPolicy.TextMax);
            export.HasIndex(e => e.LeCaseId);
        });
        // D195 (procedure §14): restricted law-enforcement case management, in the `restricted` schema beside the identity
        // store (a separate database role when hosted, #89). No foreign keys to accounts, so records outlive deletion.
        model.Entity<LeCase>(item =>
        {
            item.ToTable("le_cases", "restricted");
            item.HasIndex(c => c.Reference).IsUnique();
            item.HasIndex(c => new { c.Status, c.ReceivedAt });
            item.HasIndex(c => c.RetainUntil);
            foreach (var name in new[] { nameof(LeCase.Reference), nameof(LeCase.Channel), nameof(LeCase.AgencyCountry), nameof(LeCase.VerificationSource), nameof(LeCase.LegalInstrument) })
                item.Property(name).HasMaxLength(32);
            foreach (var name in new[] { nameof(LeCase.Agency), nameof(LeCase.AgencyReference), nameof(LeCase.OfficerName), nameof(LeCase.OfficerRank),
                         nameof(LeCase.OfficerServiceNumber), nameof(LeCase.OfficerEmail), nameof(LeCase.OfficerPhone) })
                item.Property(name).HasMaxLength(LawEnforcementPolicy.ShortMax);
            foreach (var name in new[] { nameof(LeCase.VerificationEvidence), nameof(LeCase.LegalAssessment), nameof(LeCase.App65Note),
                         nameof(LeCase.ConfidentialityAssessment), nameof(LeCase.ClosureNote) })
                item.Property(name).HasMaxLength(LawEnforcementPolicy.TextMax);
        });
        model.Entity<LeRequest>(request =>
        {
            request.ToTable("le_requests", "restricted");
            request.HasOne<LeCase>().WithMany().HasForeignKey(r => r.CaseId).OnDelete(DeleteBehavior.Cascade);
            request.Property(r => r.Kind).HasMaxLength(32);
            request.Property(r => r.Status).HasMaxLength(32);
            request.Property(r => r.Description).HasMaxLength(LawEnforcementPolicy.TextMax);
            request.Property(r => r.DecisionReason).HasMaxLength(LawEnforcementPolicy.TextMax);
            request.Property(r => r.RetrospectiveNote).HasMaxLength(LawEnforcementPolicy.TextMax);
        });
        model.Entity<LeCasePerson>(person =>
        {
            person.ToTable("le_case_people", "restricted");
            person.HasKey(p => new { p.CaseId, p.AccountId });
            person.HasOne<LeCase>().WithMany().HasForeignKey(p => p.CaseId).OnDelete(DeleteBehavior.Cascade);
            person.Property(p => p.Kind).HasMaxLength(32);
            person.HasIndex(p => p.AccountId);
        });
        model.Entity<LeNotification>(notice =>
        {
            notice.ToTable("le_notifications", "restricted");
            notice.HasOne<LeCase>().WithMany().HasForeignKey(n => n.CaseId).OnDelete(DeleteBehavior.Cascade);
            notice.Property(n => n.Decision).HasMaxLength(16);
            notice.Property(n => n.Reason).HasMaxLength(LawEnforcementPolicy.TextMax);
            notice.HasIndex(n => new { n.CaseId, n.AccountId });
            notice.HasIndex(n => n.ReconsiderAt);
        });
        model.Entity<LeTransfer>(transfer =>
        {
            transfer.ToTable("le_transfers", "restricted");
            transfer.HasOne<LeCase>().WithMany().HasForeignKey(t => t.CaseId).OnDelete(DeleteBehavior.Cascade);
            transfer.Property(t => t.Recipient).HasMaxLength(LawEnforcementPolicy.ShortMax);
            transfer.Property(t => t.Method).HasMaxLength(32);
            transfer.Property(t => t.ReceiptReference).HasMaxLength(LawEnforcementPolicy.ShortMax);
        });
        // #88 (policy §11, §15): elevated access, the append-only sensitive-access log (a trigger refuses update and delete,
        // see the StaffAccess migration), conflict-of-interest exclusions and bulk export approvals. No foreign keys to accounts.
        model.Entity<AccessGrant>(grant =>
        {
            grant.Property(g => g.Capability).HasMaxLength(32);
            grant.Property(g => g.Purpose).HasMaxLength(StaffAccessPolicy.PurposeMax);
            grant.Property(g => g.RevokedReason).HasMaxLength(32);
            grant.HasIndex(g => new { g.AccountId, g.Capability, g.ExpiresAt });
        });
        model.Entity<SensitiveAccess>(entry =>
        {
            entry.ToTable("sensitive_access_log");
            entry.HasKey(e => e.Sequence);
            entry.Property(e => e.Sequence).UseIdentityAlwaysColumn();
            entry.Property(e => e.Action).HasMaxLength(16);
            entry.Property(e => e.Resource).HasMaxLength(32);
            entry.Property(e => e.ResourceId).HasMaxLength(64);
            entry.HasIndex(e => new { e.ActorAccountId, e.At });
            entry.HasIndex(e => new { e.Resource, e.ResourceId });
        });
        model.Entity<BanCheckAttempt>(attempt =>
        {
            attempt.HasIndex(a => new { a.CallerHash, a.KeyVersion, a.IdentifierType, a.At });
            attempt.HasIndex(a => new { a.AddressHash, a.KeyVersion, a.At });
            attempt.HasIndex(a => a.At);
            attempt.HasIndex(a => a.MatchedBanIds).HasMethod("gin");
            attempt.ToTable(t => t.HasCheckConstraint("ck_ban_attempt_hash", "octet_length(caller_hash) = 32 AND (address_hash IS NULL OR octet_length(address_hash) = 32) AND key_version > 0"));
        });
        model.Entity<BannedIdentifier>(ban =>
        {
            ban.Property(b => b.BanReasonCode).HasMaxLength(64);
            ban.HasIndex(b => new { b.IdentifierType, b.KeyVersion, b.IdentifierHash });
            ban.HasIndex(b => new { b.Status, b.BanExpiresAt });
            ban.HasIndex(b => b.CaseId);
            // Opaque case provenance survives ordinary member deletion; no cascading account relationship.
            ban.HasOne<ModerationCase>().WithMany().HasForeignKey(b => b.CaseId).OnDelete(DeleteBehavior.Restrict);
            ban.ToTable(t =>
            {
                t.HasCheckConstraint("ck_ban_hash", "octet_length(identifier_hash) = 32 AND key_version > 0");
                t.HasCheckConstraint("ck_ban_kind", "identifier_type IN ('Email', 'Mobile') AND status IN ('Active', 'Revoked', 'Expired')");
                t.HasCheckConstraint("ck_ban_reason", "ban_reason_code ~ '^[a-z][a-z0-9-]{1,63}$'");
                t.HasCheckConstraint("ck_ban_count", "match_count >= 0");
                t.HasCheckConstraint("ck_ban_revoked", "status <> 'Revoked' OR (revoked_at IS NOT NULL AND revoked_by IS NOT NULL AND ban_expires_at IS NOT NULL)");
                t.HasCheckConstraint("ck_ban_expired", "status <> 'Expired' OR ban_expires_at IS NOT NULL");
            });
        });
        model.Entity<BanDispositionReview>(review=>
        {
            review.HasOne<BanDisposition>().WithMany().HasForeignKey(r=>r.DispositionId).OnDelete(DeleteBehavior.Restrict);
            review.Property(r=>r.Reason).HasMaxLength(BannedIdentifierPolicy.ReasonMax);
            review.HasIndex(r=>new{r.CaseId,r.At});
            review.ToTable(t=>t.HasCheckConstraint("ck_ban_disposition_review_reason","length(btrim(reason)) BETWEEN 1 AND 1000"));
        });
        model.Entity<BanDisposition>(receipt =>
        {
            receipt.HasOne<ModerationCase>().WithMany().HasForeignKey(r=>r.CaseId).OnDelete(DeleteBehavior.Restrict);
            receipt.HasIndex(r=>new{r.CaseId,r.IdentifierType});
            receipt.ToTable(t=>
            {
                t.HasCheckConstraint("ck_ban_disposition_kind","identifier_type IN ('Email','Mobile') AND status IN ('Revoked','Expired')");
                t.HasCheckConstraint("ck_ban_disposition_clock","history_until >= ((effective_end AT TIME ZONE 'UTC') + interval '24 months') AT TIME ZONE 'UTC' AND disposed_at >= history_until");
            });
        });
        model.Entity<BanTransition>(entry =>
        {
            entry.Property(e => e.Action).HasMaxLength(32);
            entry.Property(e => e.Reason).HasMaxLength(BannedIdentifierPolicy.ReasonMax);
            entry.Property(e => e.OldValues).HasColumnType("jsonb");
            entry.Property(e => e.NewValues).HasColumnType("jsonb");
            entry.HasOne<BannedIdentifier>().WithMany().HasForeignKey(e => e.BannedIdentifierId).OnDelete(DeleteBehavior.Restrict);
            entry.HasIndex(e => new { e.CaseId, e.At });
            entry.ToTable(t => t.HasCheckConstraint("ck_ban_transition_reason", "length(btrim(reason)) BETWEEN 1 AND 1000"));
        });
        model.Entity<BanCaseNote>(note =>
        {
            note.Property(n => n.Text).HasMaxLength(BannedIdentifierPolicy.ReasonMax);
            note.HasOne<BanTransition>().WithMany().HasForeignKey(n => n.TransitionId).OnDelete(DeleteBehavior.Restrict);
            note.HasIndex(n => n.TransitionId).IsUnique();
            note.HasIndex(n => new { n.CaseId, n.At });
        });
        model.Entity<StaffExclusion>(exclusion =>
        {
            exclusion.HasKey(e => new { e.StaffAccountId, e.SubjectAccountId });
            exclusion.Property(e => e.Reason).HasMaxLength(StaffAccessPolicy.PurposeMax);
            exclusion.HasIndex(e => e.SubjectAccountId);
        });
        model.Entity<ExportApproval>(approval =>
        {
            approval.HasOne<LegalHold>().WithMany().HasForeignKey(a => a.HoldId).OnDelete(DeleteBehavior.Restrict);
            approval.Property(a => a.Purpose).HasMaxLength(LegalHoldPolicy.TextMax);
        });
        // #90: search events (a day, for the hourly limits); #91: profile versions for moderation and holds.
        model.Entity<SearchEvent>(search =>
        {
            search.Property(s => s.Kind).HasMaxLength(16);
            search.HasIndex(s => new { s.AccountId, s.Kind, s.At });
            search.HasIndex(s => s.At);
        });
        model.Entity<ProfileVersion>(version =>
        {
            version.Property(v => v.ModeId).HasMaxLength(32);
            version.Property(v => v.ContentJson).HasMaxLength(8000);
            version.HasIndex(v => new { v.AccountId, v.ModeId, v.CapturedAt });
            // Issue 835 (D542): `origin` (who made the change, stored as its name like every enum) is null for versions captured before D542.
        });
        // D201, D203 (policy §5, §6): photos in quarantine, where they show, and staff views of uncertain ones. No foreign
        // keys to accounts, so a held or blocked item outlives the account it came from.
        model.Entity<MediaItem>(item =>
        {
            item.Property(i => i.ObjectKey).HasMaxLength(64);
            item.Property(i => i.Caption).HasMaxLength(PhotoCaptionPolicy.Max);
            item.Property(i => i.PreservationSourceKey).HasMaxLength(64);
            item.Property(i => i.PreservationError).HasMaxLength(32);
            item.Property(i => i.ContentType).HasMaxLength(32);
            item.Property(i => i.LastScreenError).HasMaxLength(32);
            item.Property(i => i.Screener).HasMaxLength(32);
            item.Property(i => i.PolicyVersion).HasMaxLength(32);
            item.Property(i => i.Signals).HasMaxLength(2000);
            item.Property(i => i.ReviewReason).HasMaxLength(MediaPolicy.ReasonMax);
            item.Property(i => i.ReviewReasonCode).HasMaxLength(64);
            item.HasIndex(i => new { i.AccountId, i.CreatedAt });
            item.HasIndex(i => new { i.Status, i.NextScreenAt });
            item.HasIndex(i => i.Sha256);
            item.Property(i => i.Purpose).HasMaxLength(16);
            item.HasIndex(i => i.ConversationId);
            item.Property(i => i.AlbumOnly).HasDefaultValue(false);
            // Issue 431 (D389): Standard unless a reviewer marks it explicit.
            item.Property(i => i.ContentRating).HasConversion<string>().HasMaxLength(16).HasDefaultValue(ContentRating.Standard).HasSentinel(ContentRating.Standard);
        });
        model.Entity<MediaEscalationDelivery>(delivery =>
        {
            delivery.HasKey(d => new { d.MediaId, d.Slot });
            delivery.Property(d => d.Slot).HasMaxLength(16);
            delivery.Property(d => d.Status).HasMaxLength(24);
            delivery.Property(d => d.ResolutionActor).HasMaxLength(32);
            delivery.Property(d => d.ResolutionNote).HasMaxLength(2000);
            delivery.HasOne<MediaItem>().WithMany().HasForeignKey(d => d.MediaId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MediaPlacement>(placement =>
        {
            placement.HasKey(p => new { p.AccountId, p.Scope, p.Position });
            placement.Property(p => p.Scope).HasMaxLength(32);
            placement.Property(p => p.IsMain).HasDefaultValue(false);
            placement.HasIndex(p => new { p.AccountId, p.Scope }, "ix_media_placements_one_main").IsUnique().HasFilter("is_main = true");
            placement.HasOne<MediaItem>().WithMany().HasForeignKey(p => p.MediaId).OnDelete(DeleteBehavior.Cascade);
            placement.HasIndex(p => p.MediaId);
        });
        // #231: private albums (8 for Premium, otherwise 4; 10 photos each) and the per-mode "Receive explicit media" choice.
        model.Entity<PhotoAlbum>(album =>
        {
            album.Property(a => a.Name).HasMaxLength(PhotoAlbumPolicy.NameMax);
            album.HasIndex(a => new { a.AccountId, a.CreatedAt });
        });
        model.Entity<PhotoAlbumItem>(entry =>
        {
            entry.HasKey(e => new { e.AlbumId, e.MediaId });
            entry.HasOne<PhotoAlbum>().WithMany().HasForeignKey(e => e.AlbumId).OnDelete(DeleteBehavior.Cascade);
            entry.HasOne<MediaItem>().WithMany().HasForeignKey(e => e.MediaId).OnDelete(DeleteBehavior.Cascade);
            entry.HasIndex(e => e.MediaId);
        });
        model.Entity<PhotoAlbumMode>(mode =>
        {
            mode.HasKey(m => new { m.AlbumId, m.ModeId });
            mode.Property(m => m.ModeId).HasMaxLength(32);
            mode.HasOne<PhotoAlbum>().WithMany().HasForeignKey(m => m.AlbumId).OnDelete(DeleteBehavior.Cascade);
        });
        // D470 (#653, F4): a whole album shared in a chat, with the snapshot of its photos. Gone with the album, the chat or its card.
        model.Entity<AlbumShare>(share =>
        {
            share.Property(s => s.ModeId).HasMaxLength(32);
            share.Property(s => s.AlbumName).HasMaxLength(PhotoAlbumPolicy.NameMax);
            share.HasOne<PhotoAlbum>().WithMany().HasForeignKey(s => s.AlbumId).OnDelete(DeleteBehavior.Cascade);
            share.HasOne<Conversation>().WithMany().HasForeignKey(s => s.ConversationId).OnDelete(DeleteBehavior.Cascade);
            share.HasOne<Message>().WithMany().HasForeignKey(s => s.MessageId).OnDelete(DeleteBehavior.Cascade);
            share.HasIndex(s => s.MessageId).IsUnique();
            share.HasIndex(s => new { s.AlbumId, s.StoppedAt });
            share.HasIndex(s => s.ConversationId);
        });
        model.Entity<AlbumShareItem>(item =>
        {
            item.HasOne<AlbumShare>().WithMany().HasForeignKey(i => i.ShareId).OnDelete(DeleteBehavior.Cascade);
            item.HasIndex(i => new { i.ShareId, i.MediaId }).IsUnique();
            item.HasIndex(i => i.MediaId);
        });
        // D479 (#569): "Ask to see albums". The pair index serves the 30-day limit; gone with the chat or its card.
        model.Entity<AlbumRequest>(request =>
        {
            request.Property(r => r.Answer).HasMaxLength(AlbumRequestPolicy.AnswerMax);
            request.HasOne<Conversation>().WithMany().HasForeignKey(r => r.ConversationId).OnDelete(DeleteBehavior.Cascade);
            request.HasOne<Message>().WithMany().HasForeignKey(r => r.MessageId).OnDelete(DeleteBehavior.Cascade);
            request.HasIndex(r => r.MessageId).IsUnique();
            request.HasIndex(r => new { r.PairLow, r.PairHigh, r.CreatedAt });
        });
        model.Entity<ExplicitMediaPreference>(preference =>
        {
            preference.HasKey(p => new { p.AccountId, p.ModeId });
            preference.Property(p => p.ModeId).HasMaxLength(32);
        });
        // D525 (Q208, #449): where a voice introduction shows. Deleted with the profile (MediaPipeline.RemoveAllAsync).
        model.Entity<VoiceIntroMode>(mode =>
        {
            mode.HasKey(m => new { m.AccountId, m.ModeId });
            mode.Property(m => m.ModeId).HasMaxLength(32);
        });
        model.Entity<MediaReviewView>(view =>
        {
            view.Property(v => v.Purpose).HasMaxLength(MediaPolicy.PurposeMax);
            view.HasIndex(v => new { v.MediaId, v.At });
        });
        // #49: the notification centre (ids only), deliveries per channel, settings, muted modes and push devices.
        model.Entity<Notification>(notification =>
        {
            notification.Property(n => n.ModeId).HasMaxLength(32);
            notification.Property(n => n.DedupeKey).HasMaxLength(64);
            notification.HasOne<Account>().WithMany().HasForeignKey(n => n.AccountId).OnDelete(DeleteBehavior.Cascade);
            notification.HasIndex(n => new { n.AccountId, n.UpdatedAt });
            notification.HasIndex(n => new { n.AccountId, n.DedupeKey }).IsUnique().HasFilter("dedupe_key IS NOT NULL");
        });
        model.Entity<NotificationDelivery>(delivery =>
        {
            delivery.Property(d => d.Channel).HasMaxLength(16);
            delivery.Property(d => d.Status).HasMaxLength(16);
            delivery.HasOne<Notification>().WithMany().HasForeignKey(d => d.NotificationId).OnDelete(DeleteBehavior.Cascade);
            delivery.HasIndex(d => d.NotificationId);
        });
        model.Entity<NotificationSettings>(settings =>
        {
            settings.HasKey(s => s.AccountId);
            settings.Property(s => s.TimeZone).HasMaxLength(64);
            // #300 (D380): Off (null, the default for new and existing rows) or 3, 5 or 10 consecutive unanswered messages.
            settings.ToTable(t => t.HasCheckConstraint("ck_notification_settings_unanswered_limit", "unanswered_limit IS NULL OR unanswered_limit IN (3, 5, 10)"));
            // Issue 835 (D542): profile review reminders are on for new and existing rows; false is saved as false.
            settings.Property(s => s.ProfileReminders).HasDefaultValue(true).HasSentinel(true);
            // Issue 839 (D543): "After a meet-up", on by default for every account.
            settings.Property(s => s.MeetupFeedback).HasDefaultValue(true).HasSentinel(true);
            // Issue 831 (D545): "Reminders while I'm away", on by default.
            settings.Property(s => s.InactivityReminders).HasDefaultValue(true).HasSentinel(true);
            // Issue 841 (D554): quiet hours follow the device by default; the migration fixes the zone for rows that chose another one.
            settings.Property(s => s.ZoneFollowsDevice).HasDefaultValue(true).HasSentinel(true);
            settings.Property(s => s.DeviceTimeZone).HasMaxLength(64);
            settings.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<NotificationModeMute>(mute =>
        {
            mute.HasKey(m => new { m.AccountId, m.ModeId });
            mute.Property(m => m.ModeId).HasMaxLength(32);
            // Issue 841 (D554): which channels the mode still allows. Rows from before D554 are muted modes: both false.
            mute.Property(m => m.Push).HasDefaultValue(false);
            mute.Property(m => m.Email).HasDefaultValue(false);
            mute.HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
            mute.HasOne<ConnectionMode>().WithMany().HasForeignKey(m => m.ModeId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<PushDevice>(device =>
        {
            device.Property(d => d.Platform).HasMaxLength(16);
            device.Property(d => d.Token).HasMaxLength(NotificationPolicy.TokenMax);
            device.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
            device.HasIndex(d => new { d.AccountId, d.Token }).IsUnique();
            device.HasIndex(d => d.InstallationId).IsUnique().HasFilter("installation_id IS NOT NULL");
        });
        // #103: country-aware Safety & Support resources as data, with an immutable revision trail.
        model.Entity<SafetyCountry>(country =>
        {
            country.HasKey(c => c.Code);
            country.Property(c => c.Code).HasMaxLength(2);
            country.Property(c => c.Name).HasMaxLength(SafetyPolicy.NameMax);
            country.Property(c => c.Owner).HasMaxLength(SafetyPolicy.NameMax);
            country.Property(c => c.Notes).HasMaxLength(SafetyPolicy.NotesMax);
            country.HasData(SafetySeed.Countries);
        });
        model.Entity<SafetyResource>(resource =>
        {
            resource.HasOne<SafetyCountry>().WithMany().HasForeignKey(r => r.CountryCode).OnDelete(DeleteBehavior.Restrict);
            resource.Property(r => r.CountryCode).HasMaxLength(2);
            resource.Property(r => r.RegionCode).HasMaxLength(10);
            resource.Property(r => r.LanguageCode).HasMaxLength(8);
            resource.Property(r => r.Name).HasMaxLength(SafetyPolicy.NameMax);
            resource.Property(r => r.Description).HasMaxLength(SafetyPolicy.DescriptionMax);
            resource.Property(r => r.Phone).HasMaxLength(SafetyPolicy.PhoneMax);
            resource.Property(r => r.PhoneDisplay).HasMaxLength(SafetyPolicy.PhoneMax);
            resource.Property(r => r.WebsiteUrl).HasMaxLength(SafetyPolicy.UrlMax);
            resource.Property(r => r.SourceUrl).HasMaxLength(SafetyPolicy.UrlMax);
            resource.HasIndex(r => new { r.CountryCode, r.Enabled, r.DisplayOrder });
            resource.HasData(SafetySeed.Resources);
        });
        model.Entity<SafetyRevision>(revision =>
        {
            revision.Property(r => r.CountryCode).HasMaxLength(2);
            revision.Property(r => r.Action).HasMaxLength(32);
            revision.Property(r => r.SnapshotJson).HasMaxLength(4000);
            revision.HasIndex(r => new { r.CountryCode, r.At });
        });
        // #89 (policy §12): security incidents with severity levels and the NDB assessment.
        model.Entity<SecurityIncident>(incident =>
        {
            incident.Property(i => i.Kind).HasMaxLength(32);
            incident.Property(i => i.Summary).HasMaxLength(SecurityOperationsPolicy.SummaryMax);
            incident.Property(i => i.AssessmentReason).HasMaxLength(SecurityOperationsPolicy.SummaryMax);
            incident.HasIndex(i => new { i.Status, i.Severity });
            incident.HasIndex(i => new { i.Kind, i.SubjectStaffId, i.DetectedAt });
        });
        model.Entity<EvidenceRedaction>(redaction =>
        {
            redaction.HasOne<EvidenceExport>().WithMany().HasForeignKey(r => r.ExportId).OnDelete(DeleteBehavior.Restrict);
            redaction.Property(r => r.Fields).HasMaxLength(500);
            redaction.Property(r => r.Reason).HasMaxLength(LegalHoldPolicy.TextMax);
            redaction.HasIndex(r => r.ExportId);
        });
        // D191 (policy §2.3, §16): the verified identity store lives in its own `restricted` schema, ready for a separate
        // database role when hosted (#89). No foreign key, so a terminated member's record can outlive the tombstone.
        model.Entity<VerifiedIdentity>(identity =>
        {
            identity.ToTable("verified_identities", "restricted");
            identity.HasKey(i => i.AccountId);
            identity.Property(i => i.SessionId).HasMaxLength(64);
            identity.Property(i => i.Method).HasMaxLength(32);
            identity.Property(i => i.Decision).HasMaxLength(16);
            identity.Property(i => i.IssuingCountry).HasMaxLength(8);
            identity.HasIndex(i => i.MatchHmac);
            identity.HasIndex(i => i.RetainUntil);
        });
        model.Entity<IdentityAccess>(access =>
        {
            access.ToTable("identity_accesses", "restricted");
            access.Property(a => a.Purpose).HasMaxLength(VerifiedIdentityPolicy.PurposeMax);
            access.Property(a => a.ReasonCode).HasMaxLength(64);
            access.HasIndex(a => new { a.AccountId, a.At });
        });
        model.Entity<DobChangeGrant>(grant =>
        {
            grant.ToTable("dob_change_grants", "restricted",table=>table.HasCheckConstraint("ck_dob_grant_window","expires_at = created_at + interval '24 hours'"));
            grant.Property(g => g.Reason).HasMaxLength(500);
            grant.HasIndex(g => new { g.AccountId, g.CreatedAt });
            grant.HasIndex(g=>g.AccountId).IsUnique().HasFilter("consumed_at IS NULL AND revoked_at IS NULL");
        });
        model.Entity<DobChangeHistory>(history =>
        {
            history.ToTable("dob_change_histories", "restricted");
            history.HasIndex(h => new { h.AccountId, h.ChangedAt });
            history.HasIndex(h => h.RetainUntil);
        });
        model.Entity<PhoneCode>(code =>
        {
            code.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
            code.Property(c => c.Number).HasMaxLength(16);
            code.HasIndex(c => new { c.AccountId, c.Number, c.CreatedAt });
            code.HasIndex(c => new { c.Number, c.CreatedAt });
            code.HasIndex(c => new { c.IpHash, c.CreatedAt });
        });
        model.Entity<TerminatedEmailHold>(hold =>
        {
            hold.HasKey(h => h.EmailHash);
            hold.HasIndex(h => h.ExpiresAt);
        });
        model.Entity<TerminatedPhoneHold>(hold =>
        {
            hold.HasKey(h => h.PhoneHash);
            hold.HasIndex(h => h.ExpiresAt);
        });
        // #190, D323: sign-in locks and verification overrides are append-only history for the account detail page.
        model.Entity<AccountLock>(item =>
        {
            item.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
            item.Property(l => l.ReasonCode).HasMaxLength(48);
            item.Property(l => l.CaseReference).HasMaxLength(AccountLockPolicy.ReferenceMax);
            item.Property(l => l.Note).HasMaxLength(AccountLockPolicy.NoteMax);
            item.Property(l => l.RemovedReason).HasMaxLength(48);
            item.HasIndex(l => new { l.AccountId, l.CreatedAt });
        });
        model.Entity<VerificationOverride>(item =>
        {
            item.HasOne<Account>().WithMany().HasForeignKey(o => o.AccountId).OnDelete(DeleteBehavior.Cascade);
            item.Property(o => o.ReasonCode).HasMaxLength(48);
            item.Property(o => o.Note).HasMaxLength(1000);
            item.HasIndex(o => new { o.AccountId, o.At });
        });
        model.Entity<MfaElevation>(e =>
        {
            e.HasKey(r => r.Id);
            e.Property(r => r.ChallengeDigest).HasMaxLength(64);
            e.Property(r => r.SessionDigest).HasMaxLength(64);
            e.Property(r => r.ClientId).HasMaxLength(100);
            e.HasIndex(r => r.ChallengeDigest).IsUnique();
            e.HasIndex(r => new { r.AccountId, r.SessionDigest, r.ExpiresAt });
            e.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<RoleGrant>(grant =>
        {
            grant.HasOne<Account>().WithMany().HasForeignKey(g => g.AccountId).OnDelete(DeleteBehavior.Cascade);
            grant.HasIndex(g => new { g.AccountId, g.Role, g.VenueId }).IsUnique().AreNullsDistinct(false);
            grant.Property(g => g.Source).HasMaxLength(16);
            // #797 (D567): stored as names, like every other enum, and only ever on a Billing grant.
            grant.ToTable(t => t.HasCheckConstraint("ck_role_grants_billing", "billing_permissions IS NULL OR role = 'Billing'"));
        });
        model.Entity<Invitation>(invitation =>
        {
            invitation.Property(i => i.Email).HasMaxLength(254);
            invitation.HasIndex(i => new { i.Realm, i.Email });
        });
        model.Entity<MemberProfile>(profile =>
        {
            // D468 (#644): existing members read metric, as before.
            profile.Property(p => p.Units).HasMaxLength(8).HasDefaultValue(MeasurementUnits.Metric);
            // D500 (#573): both nullable; null is the default order and no accent.
            profile.Property(p => p.ProfileAccent).HasMaxLength(ProfileLayout.AccentMax);
            profile.HasKey(p => p.AccountId);
            profile.HasOne<Account>().WithOne().HasForeignKey<MemberProfile>(p => p.AccountId).OnDelete(DeleteBehavior.Cascade);
            profile.HasIndex(p => p.FounderPlace).IsUnique().HasFilter("founder_place IS NOT NULL");
            // Existing rows get one too; PostgreSQL 13+ has gen_random_uuid() built in.
            profile.Property(p => p.PublicId).HasDefaultValueSql("gen_random_uuid()");
            profile.HasIndex(p => p.PublicId).IsUnique();
            profile.Property(p => p.DisplayName).HasMaxLength(ProfileTextPolicy.DisplayNameMax);
            profile.Property(p => p.About).HasMaxLength(ProfileTextPolicy.AboutMax);
            profile.HasOne<GeoCity>().WithMany().HasForeignKey(p => p.HomeGeoNameId).OnDelete(DeleteBehavior.Restrict);
            // D146: the derived home market; a market that is removed leaves the member outside every market.
            profile.Property(p => p.HomeMarketId).HasMaxLength(32);
            profile.Property(p => p.HomeMarketMovedTo).HasMaxLength(32);
            profile.HasOne<Market>().WithMany().HasForeignKey(p => p.HomeMarketId).OnDelete(DeleteBehavior.SetNull);
            profile.HasIndex(p => p.HomeMarketId);
            profile.HasIndex(p => p.FounderEligibleAt).HasFilter("founder_eligible_at IS NOT NULL AND founder_place IS NULL");
            // Issue 389 (D382): the text picture and the first-sign-in onboarding progress.
            profile.Property(p => p.PictureText).HasMaxLength(PictureTextPolicy.Max);
            // D494 (issue 735): a bot's fixed welcome message; null for every member.
            profile.Property(p => p.BotWelcome).HasMaxLength(BotProfiles.WelcomeMax);
        });
        // D92: four modes with stable ids; labels, order and availability are data. Q16: forty intention chips with
        // fixed ids (IntentionChips, D113).
        model.Entity<ConnectionMode>(mode =>
        {
            mode.Property(m => m.Id).HasMaxLength(32);
            mode.Property(m => m.Label).HasMaxLength(40);
            mode.HasData(
                new ConnectionMode { Id = ConnectionModeIds.Dating, Label = "Dating", SortOrder = 1, Available = true },
                new ConnectionMode { Id = ConnectionModeIds.Friends, Label = "Friends", SortOrder = 2, Available = true },
                new ConnectionMode { Id = ConnectionModeIds.Activities, Label = "Activities", SortOrder = 3, Available = true },
                new ConnectionMode { Id = ConnectionModeIds.Business, Label = "Business", SortOrder = 4, Available = true });
        });
        model.Entity<ModeIntention>(intention =>
        {
            intention.Property(i => i.ModeId).HasMaxLength(32);
            intention.Property(i => i.Label).HasMaxLength(40);
            intention.HasOne<ConnectionMode>().WithMany().HasForeignKey(i => i.ModeId).OnDelete(DeleteBehavior.Restrict);
            intention.HasData(IntentionChips.All);
        });
        model.Entity<MemberMode>(setting =>
        {
            setting.HasKey(m => new { m.AccountId, m.ModeId });
            setting.Property(m => m.DisplayName).HasMaxLength(ProfileTextPolicy.DisplayNameMax);
            setting.Property(m => m.About).HasMaxLength(ProfileTextPolicy.AboutMax);
            setting.Property(m => m.ModeId).HasMaxLength(32);
            setting.HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
            setting.HasOne<ConnectionMode>().WithMany().HasForeignKey(m => m.ModeId).OnDelete(DeleteBehavior.Restrict);
            setting.HasIndex(m => new { m.ModeId, m.Enabled, m.Visible });
        });
        model.Entity<MemberModeIntention>(chosen =>
        {
            chosen.HasKey(m => new { m.AccountId, m.ModeId, m.IntentionId });
            chosen.Property(m => m.ModeId).HasMaxLength(32);
            chosen.HasOne<MemberMode>().WithMany().HasForeignKey(m => new { m.AccountId, m.ModeId }).OnDelete(DeleteBehavior.Cascade);
            chosen.HasOne<ModeIntention>().WithMany().HasForeignKey(m => m.IntentionId).OnDelete(DeleteBehavior.Cascade);
        });
        // Q11 rule 61: badge order is data, seeded in the D74 order.
        model.Entity<BadgeDefinition>(badge =>
        {
            badge.HasKey(b => b.Badge);
            badge.HasData(BadgePolicy.DefaultOrder.Select((b, i) => new BadgeDefinition { Badge = b, SortOrder = i + 1 }));
        });
        model.Entity<BotModeAuthorisation>(authorised =>
        {
            authorised.HasKey(b => new { b.AccountId, b.ModeId });
            authorised.Property(b => b.ModeId).HasMaxLength(32);
            authorised.HasOne<Account>().WithMany().HasForeignKey(b => b.AccountId).OnDelete(DeleteBehavior.Cascade);
            authorised.HasOne<ConnectionMode>().WithMany().HasForeignKey(b => b.ModeId).OnDelete(DeleteBehavior.Restrict);
        });
        // D112: requests per pair and mode. At most one pending and one accepted per pair and mode, either direction.
        model.Entity<ConnectionRequest>(request =>
        {
            request.Property(r => r.ModeId).HasMaxLength(32);
            // D533 (issue 838): the optional introduction, at most RequestIntroductionPolicy.Max characters.
            request.Property(r => r.Introduction).HasMaxLength(RequestIntroductionPolicy.Max);
            request.HasOne<Account>().WithMany().HasForeignKey(r => r.FromAccountId).OnDelete(DeleteBehavior.Cascade);
            request.HasOne<Account>().WithMany().HasForeignKey(r => r.ToAccountId).OnDelete(DeleteBehavior.Cascade);
            request.HasOne<ConnectionMode>().WithMany().HasForeignKey(r => r.ModeId).OnDelete(DeleteBehavior.Restrict);
            request.HasOne<Trip>().WithMany().HasForeignKey(r => r.TripId).OnDelete(DeleteBehavior.SetNull);
            request.HasIndex(r => new { r.PairLow, r.PairHigh, r.ModeId }, "ix_connection_requests_one_pending").IsUnique().HasFilter("status = 'Pending'");
            request.HasIndex(r => new { r.PairLow, r.PairHigh, r.ModeId }, "ix_connection_requests_one_accepted").IsUnique().HasFilter("status = 'Accepted'");
            request.HasIndex(r => new { r.ToAccountId, r.Status });
            request.HasIndex(r => new { r.FromAccountId, r.CreatedAt });
            request.ToTable(t => t.HasCheckConstraint("ck_connection_requests_not_self", "from_account_id <> to_account_id"));
        });
        model.Entity<Block>(block =>
        {
            block.HasKey(b => new { b.BlockerAccountId, b.BlockedAccountId });
            block.HasOne<Account>().WithMany().HasForeignKey(b => b.BlockerAccountId).OnDelete(DeleteBehavior.Cascade);
            block.HasOne<Account>().WithMany().HasForeignKey(b => b.BlockedAccountId).OnDelete(DeleteBehavior.Cascade);
            block.HasIndex(b => b.BlockedAccountId);
            block.ToTable(t => t.HasCheckConstraint("ck_blocks_not_self", "blocker_account_id <> blocked_account_id"));
        });
        // D111: GeoNames cities and their searchable spellings (prefix search on a folded key).
        model.Entity<GeoCity>(city =>
        {
            city.HasKey(c => c.GeoNameId);
            city.Property(c => c.GeoNameId).ValueGeneratedNever();
            city.Property(c => c.Name).HasMaxLength(200);
            city.Property(c => c.AsciiName).HasMaxLength(200);
            city.Property(c => c.CountryCode).HasMaxLength(2);
            city.Property(c => c.CountryName).HasMaxLength(200);
            city.Property(c => c.Admin1Code).HasMaxLength(20);
            city.Property(c => c.Admin1Name).HasMaxLength(200);
            city.Property(c => c.TimeZone).HasMaxLength(40);
        });
        model.Entity<GeoCityName>(name =>
        {
            name.HasKey(n => new { n.Key, n.GeoNameId });
            name.Property(n => n.Key).HasMaxLength(200);
            name.HasIndex(n => n.Key, "ix_geo_city_names_key_prefix").HasOperators("text_pattern_ops");
            name.HasOne<GeoCity>().WithMany().HasForeignKey(n => n.GeoNameId).OnDelete(DeleteBehavior.Cascade);
        });
        // D110, D125: markets are rows with a status, areas and modes; Adelaide (one 50 km area around GeoNames 2078025,
        // D124) is the only one, a beta market offering all four modes.
        model.Entity<Market>(market =>
        {
            market.Property(m => m.Id).HasMaxLength(32);
            market.Property(m => m.Name).HasMaxLength(80);
            market.Ignore(m => m.Open);
            market.HasData(new Market { Id = "adelaide", Name = "Adelaide", Status = MarketStatus.Beta });
        });
        model.Entity<MarketArea>(area =>
        {
            area.HasKey(a => new { a.MarketId, a.CentreGeoNameId });
            area.Property(a => a.MarketId).HasMaxLength(32);
            area.HasOne<Market>().WithMany().HasForeignKey(a => a.MarketId).OnDelete(DeleteBehavior.Cascade);
            area.ToTable(t => t.HasCheckConstraint("ck_market_areas_radius", "radius_km > 0 AND radius_km <= 1000"));
            area.HasData(new MarketArea { MarketId = "adelaide", CentreGeoNameId = 2078025, RadiusKm = 50 });
        });
        model.Entity<MarketMode>(mode =>
        {
            mode.HasKey(m => new { m.MarketId, m.ModeId });
            mode.Property(m => m.MarketId).HasMaxLength(32);
            mode.Property(m => m.ModeId).HasMaxLength(32);
            mode.HasOne<Market>().WithMany().HasForeignKey(m => m.MarketId).OnDelete(DeleteBehavior.Cascade);
            mode.HasOne<ConnectionMode>().WithMany().HasForeignKey(m => m.ModeId).OnDelete(DeleteBehavior.Restrict);
            mode.HasData(ConnectionModeIds.All.Select(id => new MarketMode { MarketId = "adelaide", ModeId = id }));
        });
        // Issue 763 (D505): an official bot's profile details, one row per bot account, gone with the account.
        model.Entity<BotProfileDetails>(details =>
        {
            details.ToTable("bot_profile_details");
            details.HasKey(d => d.AccountId);
            details.Property(d => d.Headline).HasMaxLength(BotProfileDetailsPolicy.HeadlineMax);
            details.Property(d => d.ShortBio).HasMaxLength(BotProfileDetailsPolicy.ShortBioMax);
            details.Property(d => d.Description).HasMaxLength(BotProfileDetailsPolicy.DescriptionMax);
            details.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        // `*` (every open market) has no market row, so this table has no foreign key to markets; the admin route checks ids.
        model.Entity<BotMarket>(bot =>
        {
            bot.HasKey(b => new { b.AccountId, b.MarketId });
            bot.Property(b => b.MarketId).HasMaxLength(32);
            bot.HasOne<Account>().WithMany().HasForeignKey(b => b.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MarketInterest>(interest =>
        {
            interest.HasKey(i => i.AccountId);
            interest.HasOne<Account>().WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
            interest.HasOne<GeoCity>().WithMany().HasForeignKey(i => i.GeoNameId).OnDelete(DeleteBehavior.Restrict);
            interest.HasIndex(i => i.GeoNameId);
        });
        model.Entity<Itinerary>(itinerary =>
        {
            itinerary.HasOne<Account>().WithMany().HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
            itinerary.HasIndex(i => i.AccountId);
        });
        model.Entity<Trip>(trip =>
        {
            trip.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
            trip.HasOne<GeoCity>().WithMany().HasForeignKey(t => t.GeoNameId).OnDelete(DeleteBehavior.Restrict);
            trip.HasOne<Itinerary>().WithMany().HasForeignKey(t => t.ItineraryId).OnDelete(DeleteBehavior.SetNull);
            trip.HasIndex(t => new { t.AccountId, t.Arrival });
            trip.HasIndex(t => new { t.GeoNameId, t.Departure });
            trip.ToTable(t => t.HasCheckConstraint("ck_trips_dates", "departure >= arrival"));
            // D149: arrival keeps the time, the market and the method; never coordinates.
            trip.Property(t => t.ArrivalMarketId).HasMaxLength(32);
            trip.HasOne<Market>().WithMany().HasForeignKey(t => t.ArrivalMarketId).OnDelete(DeleteBehavior.SetNull);
        });
        // D166: manual date-of-birth reviews; at most one open per member. Ids and outcomes only, never a date.
        model.Entity<DobReview>(review =>
        {
            review.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            review.HasOne<IdVerificationAttempt>().WithMany().HasForeignKey(r => r.AttemptId).OnDelete(DeleteBehavior.Cascade);
            review.Property(r => r.Reason).HasMaxLength(32);
            review.Property(r => r.ResolutionNote).HasMaxLength(1000);
            review.HasIndex(r => r.AccountId, "ix_dob_reviews_one_open").IsUnique().HasFilter("resolved_at IS NULL");
            review.HasIndex(r => r.CreatedAt);
        });
        // Issue 488 (D413): who was shown the ID for a review; staff ids aren't foreign keys, as in the audit.
        model.Entity<DobReviewIdView>(view =>
        {
            view.HasOne<DobReview>().WithMany().HasForeignKey(v => v.ReviewId).OnDelete(DeleteBehavior.Cascade);
            view.HasIndex(v => new { v.ReviewId, v.ActorAccountId, v.At });
        });
        // Issue 455 (D404): one open escalation per account. Staff ids aren't foreign keys, as in the audit.
        // Issue 588 (D445): site-wide banners. History is kept; only switching on is limited to one per placement.
        // Issue 588 (D446): notifications to every member. The text lives here; each centre item holds only its id.
        model.Entity<Broadcast>(broadcast =>
        {
            broadcast.Property(b => b.Title).HasMaxLength(BroadcastPolicy.TitleMax);
            broadcast.Property(b => b.Body).HasMaxLength(BroadcastPolicy.BodyMax);
            broadcast.HasIndex(b => b.SentAt);
        });
        // Issue 572 (D448): private favourites; gone with either account.
        model.Entity<MemberFavourite>(favourite =>
        {
            favourite.HasKey(f => new { f.AccountId, f.TargetAccountId });
            favourite.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Cascade);
            favourite.HasOne<Account>().WithMany().HasForeignKey(f => f.TargetAccountId).OnDelete(DeleteBehavior.Cascade);
            favourite.HasIndex(f => f.TargetAccountId);
        });
        // D491 (issue 712): Swoovr places for meet-ups.
        model.Entity<SwoovrPlace>(place =>
        {
            place.Property(p => p.Name).HasMaxLength(SwoovrPlacePolicy.NameMax);
            place.Property(p => p.NameKey).HasMaxLength(SwoovrPlacePolicy.NameMax);
            place.Property(p => p.Kind).HasConversion<string>().HasMaxLength(16);
            place.Property(p => p.AddressLine1).HasMaxLength(SwoovrPlacePolicy.LineMax);
            place.Property(p => p.AddressLine2).HasMaxLength(SwoovrPlacePolicy.LineMax);
            place.Property(p => p.Suburb).HasMaxLength(SwoovrPlacePolicy.SuburbMax);
            place.Property(p => p.SuburbKey).HasMaxLength(SwoovrPlacePolicy.SuburbMax);
            place.Property(p => p.State).HasMaxLength(SwoovrPlacePolicy.StateMax);
            place.Property(p => p.Postcode).HasMaxLength(SwoovrPlacePolicy.PostcodeMax);
            place.Property(p => p.CountryCode).HasMaxLength(2).IsFixedLength();
            place.Property(p => p.Phone).HasMaxLength(SwoovrPlacePolicy.PhoneMax);
            place.Property(p => p.Website).HasMaxLength(SwoovrPlacePolicy.WebsiteMax);
            place.Property(p => p.Status).HasConversion<string>().HasMaxLength(16);
            // D528 (issue 823): structured details, all nullable so existing places keep working. Hours are one jsonb
            // document (weekday, state, intervals); unknown is no value, never closed or free.
            place.Property(p => p.DependentLocality).HasMaxLength(PlaceDetailsPolicy.DependentLocalityMax);
            place.Property(p => p.RegionName).HasMaxLength(PlaceDetailsPolicy.RegionNameMax);
            place.Property(p => p.PhoneE164).HasMaxLength(16);
            place.Property(p => p.PhoneCountryCode).HasMaxLength(8);
            place.Property(p => p.PhoneAreaCode).HasMaxLength(8);
            place.Property(p => p.PhoneSubscriber).HasMaxLength(SwoovrPlacePolicy.PhoneMax);
            place.Property(p => p.PhoneExtension).HasMaxLength(16);
            place.Property(p => p.OpeningHours).HasColumnType("jsonb").HasConversion(PlaceHoursJson.Converter, PlaceHoursJson.Comparer);
            place.Property(p => p.TimeZone).HasMaxLength(PlaceDetailsPolicy.TimeZoneMax);
            // The enum convention at the end of OnModelCreating makes it varchar(32), as every enum column (PR 869 review).
            place.Property(p => p.PriceLevel).HasConversion<string>();
            place.HasIndex(p => new { p.Status, p.NameKey });
            place.HasIndex(p => p.ClaimedByVenueId);
            // D530 (issue 825): the Google Place ID is unique where set (one Swoovr place per provider place); the check outcome
            // and per-field sources are small metadata (source words only, never values); the row version is PostgreSQL's
            // xmin system column, so a stale re-run apply or link is refused without a new column.
            place.Property(p => p.GooglePlaceId).HasMaxLength(PlaceProvenance.PlaceIdMax);
            place.HasIndex(p => p.GooglePlaceId, "ix_swoovr_places_google_place_id").IsUnique().HasFilter("google_place_id IS NOT NULL");
            place.Property(p => p.FieldSources).HasColumnType("jsonb").HasConversion(PlaceFieldSourcesJson.Converter, PlaceFieldSourcesJson.Comparer);
            place.Property(p => p.Revision).IsRowVersion().HasColumnName("xmin");
            // D531 (issue 826): the owner must be a real organisation (the migration clears any stray hook first).
            place.HasOne<VenueOrganisation>().WithMany().HasForeignKey(p => p.ClaimedByVenueId).OnDelete(DeleteBehavior.Restrict);
        });
        // D531 (issue 826): organisations that can own places, and their claims. One approved claim per place (the partial
        // unique index makes a concurrent second approval fail), and one open pending claim per organisation and place.
        model.Entity<VenueOrganisation>(organisation =>
        {
            organisation.Property(o => o.Name).HasMaxLength(PlaceOwnershipPolicy.OrganisationNameMax);
            organisation.Property(o => o.NameKey).HasMaxLength(PlaceOwnershipPolicy.OrganisationNameMax);
            organisation.HasIndex(o => o.NameKey).IsUnique();
        });
        model.Entity<PlaceClaim>(claim =>
        {
            claim.HasOne<SwoovrPlace>().WithMany().HasForeignKey(c => c.PlaceId).OnDelete(DeleteBehavior.Restrict);
            claim.HasOne<VenueOrganisation>().WithMany().HasForeignKey(c => c.OrganisationId).OnDelete(DeleteBehavior.Restrict);
            claim.Property(c => c.Status).HasConversion<string>(); // varchar(32) by the enum convention below
            claim.Property(c => c.Reference).HasMaxLength(PlaceOwnershipPolicy.ReferenceMax);
            claim.Property(c => c.EndReason).HasMaxLength(16);
            claim.HasIndex(c => c.PlaceId, "ix_place_claims_one_owner").IsUnique().HasFilter("status = 'Approved'");
            claim.HasIndex(c => new { c.PlaceId, c.OrganisationId }, "ix_place_claims_one_pending").IsUnique().HasFilter("status = 'Pending'");
            claim.HasIndex(c => new { c.OrganisationId, c.Status });
        });
        // D532 (issue 828): place photos. The image and its moderation live in media_items (purpose place-cover); this row holds
        // the place, source, credit, alt text and state. At most one cover per place. No provider name or address is stored.
        model.Entity<SwoovrPlacePhoto>(photo =>
        {
            photo.HasOne<SwoovrPlace>().WithMany().HasForeignKey(p => p.PlaceId).OnDelete(DeleteBehavior.Cascade);
            photo.Property(p => p.Source).HasConversion<string>().HasMaxLength(16);
            photo.Property(p => p.State).HasConversion<string>().HasMaxLength(16);
            photo.Property(p => p.Attribution).HasMaxLength(PlacePhotoPolicy.CreditMax);
            photo.Property(p => p.AltText).HasMaxLength(PlacePhotoPolicy.AltMax);
            photo.HasIndex(p => p.PlaceId, "ix_swoovr_place_photos_one_cover").IsUnique().HasFilter("is_cover = true");
            photo.HasIndex(p => new { p.PlaceId, p.State });
            photo.HasIndex(p => p.MediaId).IsUnique();
        });
        model.Entity<SiteBanner>(banner =>
        {
            banner.Property(b => b.Text).HasMaxLength(SiteBannerPolicy.TextMax);
            banner.Property(b => b.Tone).HasConversion<string>().HasMaxLength(16);
            banner.HasIndex(b => new { b.Enabled, b.UpdatedAt });
        });
        model.Entity<AccountEscalation>(escalation =>
        {
            escalation.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            escalation.HasOne<DobReview>().WithMany().HasForeignKey(e => e.DobReviewId).OnDelete(DeleteBehavior.SetNull);
            escalation.Property(e => e.Reason).HasMaxLength(EscalationPolicy.TextMax);
            escalation.Property(e => e.ResolutionNote).HasMaxLength(EscalationPolicy.TextMax);
            escalation.HasIndex(e => e.AccountId, "ix_account_escalations_one_open").IsUnique().HasFilter("resolved_at IS NULL");
            escalation.HasIndex(e => e.CreatedAt);
        });
        // Q125 A (D317): staff review of an ID-verified member's registered name change; one open review per account.
        model.Entity<NameChangeReview>(review =>
        {
            review.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            review.Property(r => r.ResolutionNote).HasMaxLength(1000);
            review.HasIndex(r => r.AccountId, "ix_name_change_reviews_one_open").IsUnique().HasFilter("resolved_at IS NULL");
            review.HasIndex(r => r.CreatedAt);
        });
        // D143: one open conversation per pair; a block closes it and a later reconnection opens a new one.
        model.Entity<Conversation>(conversation =>
        {
            conversation.Property(c => c.OriginModeId).HasMaxLength(32);
            conversation.Property(c => c.ClosedReason).HasMaxLength(16);
            conversation.HasOne<Account>().WithMany().HasForeignKey(c => c.PairLow).OnDelete(DeleteBehavior.Cascade);
            conversation.HasOne<Account>().WithMany().HasForeignKey(c => c.PairHigh).OnDelete(DeleteBehavior.Cascade);
            conversation.HasIndex(c => new { c.PairLow, c.PairHigh }, "ix_conversations_one_open").IsUnique().HasFilter("closed_at IS NULL");
            conversation.HasIndex(c => c.PairHigh);
            conversation.ToTable(t => t.HasCheckConstraint("ck_conversations_pair", "pair_low < pair_high"));
        });
        model.Entity<Message>(message =>
        {
            message.HasOne<Conversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            message.HasOne<Account>().WithMany().HasForeignKey(m => m.SenderAccountId).OnDelete(DeleteBehavior.Cascade);
            message.Property(m => m.Body).HasMaxLength(MessagingPolicy.TextMax);
            message.Property(m => m.Links).HasMaxLength(StaffQuickLinks.StoredMax);
            message.HasIndex(m => new { m.ConversationId, m.SentAt });
            message.HasIndex(m => new { m.SenderAccountId, m.SentAt });
            message.HasIndex(m => m.MediaId);
        });
        // Issue 545 (D430): private meet-up proposals; they go with the conversation, the message that carried them, and either member.
        model.Entity<Meetup>(meetup =>
        {
            meetup.HasOne<Conversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
            meetup.HasOne<Message>().WithMany().HasForeignKey(m => m.MessageId).OnDelete(DeleteBehavior.Cascade);
            meetup.HasOne<Account>().WithMany().HasForeignKey(m => m.ProposerAccountId).OnDelete(DeleteBehavior.Cascade);
            meetup.HasOne<Account>().WithMany().HasForeignKey(m => m.RecipientAccountId).OnDelete(DeleteBehavior.Cascade);
            meetup.Property(m => m.ModeId).HasMaxLength(32);
            meetup.Property(m => m.Category).HasMaxLength(32);
            meetup.Property(m => m.Venue).HasMaxLength(MeetupPolicy.VenueMax);
            // D491 (issue 712): the chosen Swoovr place; places are retired, not deleted, but a removed row leaves the copy.
            meetup.HasOne<SwoovrPlace>().WithMany().HasForeignKey(m => m.PlaceId).OnDelete(DeleteBehavior.SetNull);
            meetup.Property(m => m.PlaceAddress).HasMaxLength(MeetupPolicy.PlaceAddressMax);
            meetup.HasIndex(m => new { m.ConversationId, m.Status });
            meetup.HasIndex(m => m.ProposerAccountId);
            meetup.HasIndex(m => m.RecipientAccountId);
            meetup.HasIndex(m => m.MessageId).IsUnique();
        });
        // Issue 839 (D543): one private answer per member per meet-up. The meet-up may go with its message (SET NULL); the
        // answer then keeps its conversation, mode and the other member as ids. The author's account deletion takes it (cascade).
        model.Entity<MeetupFeedback>(feedback =>
        {
            feedback.ToTable("meetup_feedback");
            feedback.HasOne<Meetup>().WithMany().HasForeignKey(f => f.MeetupId).OnDelete(DeleteBehavior.SetNull);
            feedback.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Cascade);
            feedback.Property(f => f.ModeId).HasMaxLength(32);
            feedback.Property(f => f.Choice).HasConversion<string>().HasMaxLength(16);
            feedback.Property(f => f.Note).HasMaxLength(MeetupFeedbackPolicy.NoteMax);
            feedback.Property(f => f.ReviewOutcome).HasMaxLength(16);
            feedback.HasIndex(f => new { f.MeetupId, f.AccountId }).IsUnique();
            feedback.HasIndex(f => f.AccountId);
            feedback.HasIndex(f => f.AboutAccountId);
            feedback.HasIndex(f => new { f.Choice, f.ReviewedAt, f.CreatedAt });
        });
        model.Entity<MessageHide>(hide =>
        {
            hide.HasKey(h => new { h.MessageId, h.AccountId });
            hide.HasOne<Message>().WithMany().HasForeignKey(h => h.MessageId).OnDelete(DeleteBehavior.Cascade);
            hide.HasOne<Account>().WithMany().HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ConversationHide>(hide =>
        {
            hide.HasKey(h => new { h.ConversationId, h.AccountId });
            hide.HasOne<Conversation>().WithMany().HasForeignKey(h => h.ConversationId).OnDelete(DeleteBehavior.Cascade);
            hide.HasOne<Account>().WithMany().HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        // D498 (#41): one member's archive of one conversation (their own list only).
        model.Entity<ConversationArchive>(archive =>
        {
            archive.HasKey(a => new { a.ConversationId, a.AccountId });
            archive.HasOne<Conversation>().WithMany().HasForeignKey(a => a.ConversationId).OnDelete(DeleteBehavior.Cascade);
            archive.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        // D506 (#764): one member message waiting for a bot's answer; it goes with the message, the conversation and either account.
        model.Entity<BotTurn>(turn =>
        {
            turn.HasOne<Conversation>().WithMany().HasForeignKey(t => t.ConversationId).OnDelete(DeleteBehavior.Cascade);
            turn.HasOne<Message>().WithMany().HasForeignKey(t => t.TriggerMessageId).OnDelete(DeleteBehavior.Cascade);
            turn.HasOne<Account>().WithMany().HasForeignKey(t => t.BotAccountId).OnDelete(DeleteBehavior.Cascade);
            turn.HasOne<Account>().WithMany().HasForeignKey(t => t.MemberAccountId).OnDelete(DeleteBehavior.Cascade);
            turn.HasIndex(t => t.TriggerMessageId).IsUnique();
            turn.HasIndex(t => new { t.ConversationId, t.CreatedAt });
            turn.HasIndex(t => t.NextAttemptAt, "ix_bot_turns_due").HasFilter("status = 'Pending'");
            turn.Property(t => t.Outcome).HasMaxLength(32);
            turn.Property(t => t.FailureCode).HasMaxLength(64);
            turn.Property(t => t.OptionId).HasMaxLength(BotCardPolicy.IdMax);
        });
        // D511 (#769): daily bot counts (no member id, no text); kept 13 months.
        model.Entity<BotInsightDay>(day =>
        {
            day.HasKey(d => new { d.Day, d.BotAccountId, d.ModeId, d.FlowVersionId, d.Topic, d.Metric });
            day.HasOne<Account>().WithMany().HasForeignKey(d => d.BotAccountId).OnDelete(DeleteBehavior.Cascade);
            day.Property(d => d.ModeId).HasMaxLength(32);
            day.Property(d => d.Topic).HasMaxLength(64);
            day.Property(d => d.Metric).HasMaxLength(32);
            day.ToTable(t => t.HasCheckConstraint("ck_bot_insight_days_count", "count > 0"));
        });
        // D510 (#768): a question handed to the Swoovr team with the member's consent; one open per chat.
        model.Entity<BotHandoff>(handoff =>
        {
            handoff.HasOne<Conversation>().WithMany().HasForeignKey(h => h.ConversationId).OnDelete(DeleteBehavior.Cascade);
            handoff.HasOne<Account>().WithMany().HasForeignKey(h => h.BotAccountId).OnDelete(DeleteBehavior.Cascade);
            handoff.HasOne<Account>().WithMany().HasForeignKey(h => h.MemberAccountId).OnDelete(DeleteBehavior.Cascade);
            handoff.HasOne<Account>().WithMany().HasForeignKey(h => h.AssigneeId).OnDelete(DeleteBehavior.SetNull);
            handoff.HasIndex(h => h.ConversationId, "ix_bot_handoffs_one_open").IsUnique().HasFilter("status IN ('Pending', 'Assigned')");
            handoff.HasIndex(h => new { h.Status, h.CreatedAt });
            handoff.HasIndex(h => h.MemberAccountId);
            handoff.Property(h => h.Status).HasConversion<string>().HasMaxLength(16);
            handoff.Property(h => h.ModeId).HasMaxLength(32);
            handoff.Property(h => h.NodeId).HasMaxLength(64);
            handoff.Property(h => h.Reason).HasMaxLength(16);
            handoff.Property(h => h.CancelReason).HasMaxLength(16);
            handoff.Property(h => h.Question).HasMaxLength(MessagingPolicy.TextMax);
        });
        // D527 (#860): the thread goes with its handoff (account deletion deletes the handoff, so its thread goes too).
        model.Entity<BotHandoffMessage>(message =>
        {
            message.HasOne<BotHandoff>().WithMany().HasForeignKey(m => m.HandoffId).OnDelete(DeleteBehavior.Cascade);
            message.HasIndex(m => new { m.HandoffId, m.SentAt });
            message.HasIndex(m => m.MessageId).IsUnique().HasFilter("message_id IS NOT NULL");
            message.Property(m => m.Text).HasMaxLength(MessagingPolicy.TextMax);
            message.Property(m => m.Links).HasMaxLength(StaffQuickLinks.StoredMax);
            // D556 (#893): a member's photo in the thread; at most one copy names a photo.
            message.HasIndex(m => m.MediaId).IsUnique().HasFilter("media_id IS NOT NULL");
        });
        // D508 (#766): versioned conversation flows. A published version never changes (trigger in migration BotFlows).
        model.Entity<BotFlow>(flow =>
        {
            flow.HasIndex(f => f.Key).IsUnique();
            flow.Property(f => f.Key).HasMaxLength(64);
            flow.Property(f => f.ModeId).HasMaxLength(32);
            flow.Property(f => f.Name).HasMaxLength(80);
            flow.HasOne<ConnectionMode>().WithMany().HasForeignKey(f => f.ModeId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<BotFlowVersion>(version =>
        {
            version.HasOne<BotFlow>().WithMany().HasForeignKey(v => v.FlowId).OnDelete(DeleteBehavior.Cascade);
            version.HasIndex(v => new { v.FlowId, v.Number }).IsUnique();
            version.HasIndex(v => v.FlowId, "ix_bot_flow_versions_one_draft").IsUnique().HasFilter("status = 'Draft'");
            version.HasIndex(v => v.FlowId, "ix_bot_flow_versions_one_published").IsUnique().HasFilter("status = 'Published'");
            version.Property(v => v.Status).HasConversion<string>().HasMaxLength(16);
            version.Property(v => v.Graph).HasColumnType("jsonb");
            version.Property(v => v.SeedHash).HasMaxLength(64);
        });
        model.Entity<BotFlowAssignment>(assignment =>
        {
            assignment.HasKey(a => new { a.BotAccountId, a.ModeId });
            assignment.Property(a => a.ModeId).HasMaxLength(32);
            assignment.HasOne<Account>().WithMany().HasForeignKey(a => a.BotAccountId).OnDelete(DeleteBehavior.Cascade);
            assignment.HasOne<BotFlow>().WithMany().HasForeignKey(a => a.FlowId).OnDelete(DeleteBehavior.Cascade);
        });
        // D507 (#765): a bot's card of choices; it goes with its message. Only the newest open card in a chat can be answered.
        model.Entity<BotCard>(card =>
        {
            card.HasKey(c => c.MessageId);
            card.HasOne<Message>().WithMany().HasForeignKey(c => c.MessageId).OnDelete(DeleteBehavior.Cascade);
            card.HasOne<Conversation>().WithMany().HasForeignKey(c => c.ConversationId).OnDelete(DeleteBehavior.Cascade);
            card.HasIndex(c => new { c.ConversationId, c.CreatedAt });
            card.Property(c => c.Prompt).HasMaxLength(BotCardPolicy.PromptMax);
            card.Property(c => c.Options).HasColumnType("jsonb");
            card.Property(c => c.NodeId).HasMaxLength(64);
            card.Property(c => c.ChosenOptionId).HasMaxLength(BotCardPolicy.IdMax);
        });
        // D506: where one bot conversation stands (mode, pinned flow version and step); it goes with the conversation.
        model.Entity<BotConversationState>(state =>
        {
            state.HasKey(s => s.ConversationId);
            state.HasOne<Conversation>().WithMany().HasForeignKey(s => s.ConversationId).OnDelete(DeleteBehavior.Cascade);
            state.HasOne<Account>().WithMany().HasForeignKey(s => s.BotAccountId).OnDelete(DeleteBehavior.Cascade);
            state.HasIndex(s => s.BotAccountId);
            state.Property(s => s.ModeId).HasMaxLength(32);
            state.Property(s => s.NodeId).HasMaxLength(64);
        });
        // Issue 541: the member's own read position per conversation (unread counts only; never a read receipt).
        model.Entity<ConversationRead>(read =>
        {
            read.HasKey(r => new { r.ConversationId, r.AccountId });
            read.HasIndex(r => r.AccountId);
            read.HasOne<Conversation>().WithMany().HasForeignKey(r => r.ConversationId).OnDelete(DeleteBehavior.Cascade);
            read.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        // D150, D153: home-location consistency checks keep the outcome only; never coordinates, IP addresses or places.
        // D348, #278: one sealed Near me reading per member, deleted with the account; never a history.
        model.Entity<MemberLocation>(location =>
        {
            location.ToTable("member_locations");
            location.HasKey(l => l.AccountId);
            location.HasOne<Account>().WithMany().HasForeignKey(l => l.AccountId).OnDelete(DeleteBehavior.Cascade);
            location.Property(l => l.MarketId).HasMaxLength(32);
            location.Property(l => l.SealedCell).HasMaxLength(256);
            location.HasIndex(l => new { l.MarketId, l.ObservedAt });
            location.HasIndex(l => l.ObservedAt);
        });
        // D526 (Q210, #59): one "Available for…" status per member, replaced on each set, deleted with the account and by the
        // sweep once it has ended (readers ignore it from its end on).
        model.Entity<MemberAvailability>(status =>
        {
            status.ToTable("member_availability");
            status.HasKey(a => a.AccountId);
            status.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
            status.Property(a => a.Choice).HasConversion<string>();
            status.Property(a => a.TimeZone).HasMaxLength(64);
            status.HasIndex(a => a.Until);
            status.ToTable(t => t.HasCheckConstraint("ck_member_availability_modes", "cardinality(modes) >= 1"));
        });
        // D349, #281: one derived outcome per member per local day (no coordinates or places), kept 35 days.
        model.Entity<HomeCityDay>(day =>
        {
            day.ToTable("home_city_days");
            day.HasKey(d => new { d.AccountId, d.Day });
            day.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
            day.Property(d => d.Outcome).HasConversion<string>().HasMaxLength(16);
            day.HasIndex(d => d.Day);
        });
        // D349: count-only check results, kept 12 months. One result per member and period.
        model.Entity<HomeCityCheck>(check =>
        {
            check.ToTable("home_city_checks");
            check.HasOne<Account>().WithMany().HasForeignKey(c => c.AccountId).OnDelete(DeleteBehavior.Cascade);
            check.Property(c => c.Result).HasConversion<string>().HasMaxLength(16);
            check.Property(c => c.Suppression).HasConversion<string>().HasMaxLength(24);
            check.Property(c => c.TicketState).HasConversion<string>().HasMaxLength(16);
            check.Property(c => c.FailureCode).HasMaxLength(64);
            check.HasIndex(c => new { c.AccountId, c.PeriodStart }).IsUnique();
            check.HasIndex(c => new { c.TicketState, c.NextAttemptAt });
            check.HasIndex(c => c.CheckedAt);
        });
        // D128: one row per Didit session, outcome and operational metadata only. At most one open attempt per member.
        model.Entity<IdVerificationAttempt>(attempt =>
        {
            attempt.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
            attempt.Property(a => a.SessionId).HasMaxLength(64);
            attempt.Property(a => a.WorkflowId).HasMaxLength(64);
            attempt.Property(a => a.ProviderStatus).HasMaxLength(32);
            attempt.Property(a => a.Url).HasMaxLength(512);
            attempt.HasIndex(a => a.SessionId).IsUnique();
            attempt.HasIndex(a => a.AccountId, "ix_id_verification_attempts_one_open").IsUnique()
                .HasFilter("state IN ('Created', 'InProgress', 'InReview')");
        });
        // D424/D427 (#530): Photo Verified requests (one open per member) and the photos an approval matched.
        model.Entity<PhotoVerificationAttempt>(attempt =>
        {
            attempt.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
            attempt.Property(a => a.Code).HasMaxLength(PhotoVerificationPolicy.CodeLength);
            attempt.Property(a => a.ProfilePhotos).HasMaxLength(4000);
            attempt.Property(a => a.Reason).HasMaxLength(64);
            attempt.HasIndex(a => new { a.AccountId, a.IssuedAt });
            attempt.HasIndex(a => a.AccountId, "ix_photo_verification_attempts_one_open").IsUnique().HasFilter("state IN ('Issued', 'Submitted')");
            attempt.HasIndex(a => a.MediaId);
        });
        model.Entity<PhotoVerificationMatch>(match =>
        {
            match.HasKey(m => new { m.AccountId, m.MediaId });
            match.HasOne<Account>().WithMany().HasForeignKey(m => m.AccountId).OnDelete(DeleteBehavior.Cascade);
            match.HasIndex(m => m.MediaId);
        });
        // D546 (issue 836): staff requests to verify photos again (one open per member) and staff flags that send a published
        // photo to the review queue (one open per photo). Both go with the account; a flag goes with its photo.
        model.Entity<PhotoReverificationRequest>(request =>
        {
            request.ToTable("photo_reverification_requests");
            request.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
            request.Property(r => r.ReasonCode).HasMaxLength(32);
            request.Property(r => r.State).HasConversion<string>().HasMaxLength(16);
            request.Property(r => r.AppealStatus).HasConversion<string>().HasMaxLength(16);
            request.Property(r => r.AppealText).HasMaxLength(PhotoReverificationPolicy.AppealMax);
            request.HasIndex(r => r.AccountId, "ix_photo_reverification_requests_one_open").IsUnique().HasFilter("state = 'Open'");
            request.HasIndex(r => new { r.State, r.DueAt });
            request.HasIndex(r => r.ClosedAt);
        });
        model.Entity<MediaReviewFlag>(flag =>
        {
            flag.ToTable("media_review_flags");
            flag.HasOne<MediaItem>().WithMany().HasForeignKey(f => f.MediaId).OnDelete(DeleteBehavior.Cascade);
            flag.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Cascade);
            flag.Property(f => f.Reason).HasMaxLength(16);
            flag.Property(f => f.Outcome).HasMaxLength(16);
            flag.HasIndex(f => f.MediaId, "ix_media_review_flags_one_open").IsUnique().HasFilter("resolved_at IS NULL");
            flag.HasIndex(f => f.AccountId);
            flag.HasIndex(f => f.ResolvedAt);
        });
        // D152: durable webhook dedupe on Didit's event id.
        model.Entity<DiditWebhookEvent>(webhook =>
        {
            webhook.HasKey(w => w.EventId);
            webhook.Property(w => w.EventId).ValueGeneratedNever();
            webhook.Property(w => w.WebhookType).HasMaxLength(48);
            webhook.Property(w => w.SessionId).HasMaxLength(64);
            webhook.Property(w => w.Outcome).HasMaxLength(32);
        });
        // D131: report categories are data with priorities; threats and suspected underage are urgent. D190: the Serious
        // Safety Incident categories (all urgent) are offered only in their own pathway; "threats" moved there.
        model.Entity<ReportCategory>(category =>
        {
            category.Property(c => c.Id).HasMaxLength(32);
            category.Property(c => c.Label).HasMaxLength(80);
            category.HasData(
                new ReportCategory { Id = "threats", Label = "Threats to my safety", Priority = ReportPriority.Urgent, SortOrder = 1, Serious = true },
                new ReportCategory { Id = "sexual-assault", Label = "Sexual assault", Priority = ReportPriority.Urgent, SortOrder = 11, Serious = true },
                new ReportCategory { Id = "violence", Label = "Physical violence", Priority = ReportPriority.Urgent, SortOrder = 12, Serious = true },
                new ReportCategory { Id = "stalking", Label = "Stalking or being followed", Priority = ReportPriority.Urgent, SortOrder = 13, Serious = true },
                new ReportCategory { Id = "coercion", Label = "Coercion, extortion or sextortion", Priority = ReportPriority.Urgent, SortOrder = 14, Serious = true },
                new ReportCategory { Id = "child-exploitation", Label = "Child sexual exploitation or a suspected minor", Priority = ReportPriority.Urgent, SortOrder = 15, Serious = true },
                new ReportCategory { Id = "danger", Label = "Other immediate danger", Priority = ReportPriority.Urgent, SortOrder = 16, Serious = true },
                new ReportCategory { Id = "underage", Label = "Might be under 18", Priority = ReportPriority.Urgent, SortOrder = 2 },
                new ReportCategory { Id = "harassment", Label = "Harassment or bullying", Priority = ReportPriority.High, SortOrder = 3 },
                new ReportCategory { Id = "hate", Label = "Hate or discrimination", Priority = ReportPriority.High, SortOrder = 4 },
                new ReportCategory { Id = "sexual", Label = "Unwanted sexual content or behaviour", Priority = ReportPriority.High, SortOrder = 5 },
                new ReportCategory { Id = "scam", Label = "Scam, fraud or selling", Priority = ReportPriority.High, SortOrder = 6 },
                // Issue 840 (D537): dedicated impersonation reasons after "scam"; "fake" keeps its id, now for fake profiles alone.
                // Sort orders run on from the serious ones (11 to 16) so no two reasons share one.
                new ReportCategory { Id = "impersonating-me", Label = "Pretending to be me", Priority = ReportPriority.High, SortOrder = 17 },
                new ReportCategory { Id = "my-photos", Label = "Using my photos", Priority = ReportPriority.High, SortOrder = 18 },
                new ReportCategory { Id = "impersonating-other", Label = "Pretending to be someone else or a public figure", Priority = ReportPriority.Normal, SortOrder = 19 },
                new ReportCategory { Id = "fake", Label = "Fake profile", Priority = ReportPriority.Normal, SortOrder = 20 },
                new ReportCategory { Id = "spam", Label = "Spam", Priority = ReportPriority.Normal, SortOrder = 21 },
                new ReportCategory { Id = "inappropriate", Label = "Inappropriate profile content", Priority = ReportPriority.Normal, SortOrder = 22 },
                new ReportCategory { Id = "other", Label = "Something else", Priority = ReportPriority.Normal, SortOrder = 23 });
        });
        model.Entity<ModerationCase>(item =>
        {
            item.HasOne<Account>().WithMany().HasForeignKey(c => c.SubjectAccountId).OnDelete(DeleteBehavior.Cascade);
            // D465: an empty list on existing cases; the migration backfills the returning-member cases from their flag.
            item.Property(c => c.MatchSignals).HasDefaultValueSql("'{}'::text[]");
            // One open case per subject account: new reports join it (D131: duplicates consolidated).
            item.HasIndex(c => c.SubjectAccountId, "ix_moderation_cases_one_open").IsUnique().HasFilter("status IN ('Open', 'UnderReview')");
            item.HasIndex(c => new { c.Queue, c.Status, c.Priority });
            item.Property(c => c.SystemFlag).HasMaxLength(64);
        });
        model.Entity<Report>(report =>
        {
            report.HasOne<Account>().WithMany().HasForeignKey(r => r.ReporterAccountId).OnDelete(DeleteBehavior.Cascade);
            report.HasOne<Account>().WithMany().HasForeignKey(r => r.SubjectAccountId).OnDelete(DeleteBehavior.Cascade);
            report.HasOne<ReportCategory>().WithMany().HasForeignKey(r => r.CategoryId).OnDelete(DeleteBehavior.Restrict);
            report.HasOne<ModerationCase>().WithMany().HasForeignKey(r => r.CaseId).OnDelete(DeleteBehavior.Cascade);
            report.Property(r => r.SubjectRef).HasMaxLength(64);
            report.Property(r => r.CategoryId).HasMaxLength(32);
            report.Property(r => r.Text).HasMaxLength(ReportPolicy.TextMax);
            report.HasIndex(r => new { r.ReporterAccountId, r.CreatedAt });
            report.HasIndex(r => r.CaseId);
            report.Property(r => r.SupportReference).HasMaxLength(9);
            report.HasIndex(r => r.SupportReference).IsUnique().HasFilter("support_reference IS NOT NULL");
            report.ToTable(t => t.HasCheckConstraint("ck_reports_not_self", "reporter_account_id <> subject_account_id"));
        });
        // Issue 188 (D420): ids, state and a failure code; gone with its report.
        model.Entity<SafetyHandoff>(handoff =>
        {
            handoff.ToTable("safety_handoffs");
            handoff.HasOne<Report>().WithMany().HasForeignKey(h => h.ReportId).OnDelete(DeleteBehavior.Cascade);
            handoff.HasIndex(h => h.ReportId).IsUnique();
            handoff.Property(h => h.CategoryId).HasMaxLength(32);
            handoff.Property(h => h.State).HasConversion<string>().HasMaxLength(16);
            handoff.Property(h => h.FailureCode).HasMaxLength(64);
            handoff.HasIndex(h => new { h.State, h.NextAttemptAt });
        });
        // D499 (#86): an image a reporter attached to a report. Keyed by the image, so it belongs to one report only; it goes with
        // its report, and with its media row once retention removes that.
        model.Entity<ReportAttachment>(attachment =>
        {
            attachment.HasKey(a => a.MediaId);
            attachment.HasOne<Report>().WithMany().HasForeignKey(a => a.ReportId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasOne<MediaItem>().WithMany().HasForeignKey(a => a.MediaId).OnDelete(DeleteBehavior.Cascade);
            attachment.HasIndex(a => new { a.ReportId, a.Position }).IsUnique();
            attachment.ToTable(t => t.HasCheckConstraint("ck_report_attachments_position", "position >= 0 AND position < 3"));
        });
        model.Entity<CaseSignOff>(signOff =>
        {
            signOff.HasOne<ModerationCase>().WithMany().HasForeignKey(s => s.CaseId).OnDelete(DeleteBehavior.Cascade);
            signOff.Property(s => s.Action).HasMaxLength(16);
            // PR 858 review: text, not a fixed size; a valid request with non-ASCII reason and note JSON-escapes past 8192 characters.
            signOff.Property(s => s.Request).HasColumnType("text");
            // Q207 (D522): one open proposal per case.
            signOff.Property(s => s.State).HasConversion<string>().HasMaxLength(16);
            signOff.HasIndex(s => s.CaseId, "ix_case_sign_offs_one_proposed").IsUnique().HasFilter("state = 'Proposed'");
            signOff.HasIndex(s => s.State);
        });
        model.Entity<CaseEvidence>(evidence =>
        {
            evidence.HasOne<ModerationCase>().WithMany().HasForeignKey(e => e.CaseId).OnDelete(DeleteBehavior.Cascade);
            evidence.HasOne<Report>().WithMany().HasForeignKey(e => e.ReportId).OnDelete(DeleteBehavior.Cascade);
            evidence.Property(e => e.Kind).HasMaxLength(32);
            evidence.Property(e => e.Snapshot).HasMaxLength(8192);
            evidence.HasIndex(e => e.MediaIds).HasMethod("gin");
            // Q206 (D521): either a plain snapshot (legacy, content-removal markers) or a reference to its sealed copy.
            evidence.HasOne<EvidenceItem>().WithMany().HasForeignKey(e => e.EvidenceItemId).OnDelete(DeleteBehavior.Cascade);
            evidence.ToTable(t => t.HasCheckConstraint("ck_case_evidence_content", "snapshot IS NOT NULL OR evidence_item_id IS NOT NULL"));
        });
        model.Entity<Sanction>(sanction =>
        {
            sanction.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            sanction.HasOne<ModerationCase>().WithMany().HasForeignKey(s => s.CaseId).OnDelete(DeleteBehavior.SetNull);
            sanction.Property(s => s.Reason).HasMaxLength(ModerationPolicy.ReasonMax);
            sanction.Property(s => s.ReasonCode).HasMaxLength(48);
            sanction.Property(s => s.InternalNote).HasMaxLength(ModerationPolicy.ReasonMax);
            sanction.HasIndex(s => new { s.AccountId, s.LiftedAt });
            sanction.ToTable(t => t.HasCheckConstraint("ck_sanctions_dates", "ends_at IS NULL OR ends_at > starts_at"));
        });
        model.Entity<Appeal>(appeal =>
        {
            appeal.HasOne<Sanction>().WithMany().HasForeignKey(a => a.SanctionId).OnDelete(DeleteBehavior.Cascade);
            appeal.HasOne<Account>().WithMany().HasForeignKey(a => a.AccountId).OnDelete(DeleteBehavior.Cascade);
            appeal.HasIndex(a => a.SanctionId).IsUnique(); // D135: one appeal per action
            appeal.Property(a => a.Text).HasMaxLength(ReportPolicy.TextMax);
        });
        model.Entity<MemberNotice>(notice =>
        {
            notice.HasOne<Account>().WithMany().HasForeignKey(n => n.AccountId).OnDelete(DeleteBehavior.Cascade);
            notice.HasOne<Sanction>().WithMany().HasForeignKey(n => n.SanctionId).OnDelete(DeleteBehavior.Cascade);
            notice.HasIndex(n => new { n.AccountId, n.CreatedAt });
        });
        model.Entity<StaffMemberLink>(link =>
        {
            link.HasKey(l => l.StaffAccountId);
            link.HasOne<Account>().WithMany().HasForeignKey(l => l.StaffAccountId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne<Account>().WithMany().HasForeignKey(l => l.MemberAccountId).OnDelete(DeleteBehavior.Cascade);
            link.HasIndex(l => l.MemberAccountId).IsUnique();
        });
        model.Entity<Entitlement>(entitlement =>
        {
            entitlement.HasOne<Account>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.Cascade);
            entitlement.Property(e => e.Reason).HasMaxLength(EntitlementPolicy.ReasonMax);
            entitlement.Property(e => e.Note).HasMaxLength(500);
            entitlement.Property(e => e.RevokedReason).HasMaxLength(48);
            entitlement.HasIndex(e => new { e.AccountId, e.RevokedAt });
            entitlement.HasIndex(e => e.BillingSubscriptionId).IsUnique();
            entitlement.ToTable(t => t.HasCheckConstraint("ck_entitlements_dates", "ends_at IS NULL OR ends_at > starts_at"));
            // D571: a paid plan always has its subscription and an end, and nothing else has one.
            entitlement.ToTable(t => t.HasCheckConstraint("ck_entitlements_paid", "(source = 'Paid') = (billing_subscription_id IS NOT NULL) AND (source <> 'Paid' OR ends_at IS NOT NULL)"));
        });
        // D138: gender and orientation option lists are data with stable ids.
        model.Entity<ProfileOption>(option =>
        {
            option.HasKey(o => new { o.Kind, o.Id });
            option.Property(o => o.Kind).HasMaxLength(16);
            option.Property(o => o.Id).HasMaxLength(32);
            option.Property(o => o.Label).HasMaxLength(60);
            option.HasData(
                // Issue 389 (D382): Trans man and Trans woman join the list (sentence case, matching the others).
                new ProfileOption { Kind = "gender", Id = "man", Label = "Man", SortOrder = 1 },
                new ProfileOption { Kind = "gender", Id = "woman", Label = "Woman", SortOrder = 2 },
                new ProfileOption { Kind = "gender", Id = MatchPolicy.TransMan, Label = "Trans man", SortOrder = 3 },
                new ProfileOption { Kind = "gender", Id = MatchPolicy.TransWoman, Label = "Trans woman", SortOrder = 4 },
                new ProfileOption { Kind = "gender", Id = "non-binary", Label = "Non-binary", SortOrder = 5 },
                new ProfileOption { Kind = "gender", Id = "another", Label = "Another gender", SortOrder = 6 },
                new ProfileOption { Kind = "gender", Id = "unsaid", Label = "Prefer not to say", SortOrder = 7 },
                // D382: the pronoun list; "self" keeps the member's own words (up to 50 characters).
                new ProfileOption { Kind = "pronoun", Id = "he-him", Label = "He/Him", SortOrder = 1 },
                new ProfileOption { Kind = "pronoun", Id = "she-her", Label = "She/Her", SortOrder = 2 },
                new ProfileOption { Kind = "pronoun", Id = "they-them", Label = "They/Them", SortOrder = 3 },
                new ProfileOption { Kind = "pronoun", Id = "he-they", Label = "He/They", SortOrder = 4 },
                new ProfileOption { Kind = "pronoun", Id = "she-they", Label = "She/They", SortOrder = 5 },
                new ProfileOption { Kind = "pronoun", Id = "any", Label = "Any pronouns", SortOrder = 6 },
                new ProfileOption { Kind = "pronoun", Id = "name", Label = "Use my name", SortOrder = 7 },
                new ProfileOption { Kind = "pronoun", Id = MatchPolicy.SelfDescribe, Label = "Self-describe", SortOrder = 8 },
                new ProfileOption { Kind = "pronoun", Id = MatchPolicy.PreferNotToSay, Label = "Prefer not to say", SortOrder = 9 },
                new ProfileOption { Kind = "orientation", Id = "straight", Label = "Straight (heterosexual)", SortOrder = 1 },
                new ProfileOption { Kind = "orientation", Id = "gay", Label = "Gay", SortOrder = 2 },
                new ProfileOption { Kind = "orientation", Id = "lesbian", Label = "Lesbian", SortOrder = 3 },
                new ProfileOption { Kind = "orientation", Id = "bisexual", Label = "Bisexual", SortOrder = 4 },
                new ProfileOption { Kind = "orientation", Id = "pansexual", Label = "Pansexual", SortOrder = 5 },
                new ProfileOption { Kind = "orientation", Id = "asexual", Label = "Asexual", SortOrder = 6 },
                new ProfileOption { Kind = "orientation", Id = "queer", Label = "Queer", SortOrder = 7 },
                new ProfileOption { Kind = "orientation", Id = "questioning", Label = "Questioning", SortOrder = 8 },
                new ProfileOption { Kind = "orientation", Id = "another", Label = "Another orientation", SortOrder = 9 });
        });
        // Issue 448 (D457): a detail's value (canonical JSON) and the modes it's published in; it goes with the account.
        model.Entity<ProfileAttributeValue>(value =>
        {
            value.HasKey(v => new { v.AccountId, v.AttributeId });
            value.HasOne<Account>().WithMany().HasForeignKey(v => v.AccountId).OnDelete(DeleteBehavior.Cascade);
            value.Property(v => v.AttributeId).HasMaxLength(32);
            value.Property(v => v.Value).HasColumnType("jsonb");
            // D473: a restricted value is sealed; its plain column then holds only the JSON null.
            value.ToTable(table =>
            {
                table.HasCheckConstraint("ck_profile_attribute_values_sealed", "sealed_value IS NULL OR value = 'null'::jsonb");
                // D473 part 2: only a sealed (restricted) value can be connections only; in practice an intimate one.
                table.HasCheckConstraint("ck_profile_attribute_values_connections_only", "NOT connections_only OR sealed_value IS NOT NULL");
            });
        });
        model.Entity<RestrictedDetailConsent>(consent =>
        {
            // No foreign key: the minimal record outlives the account for up to 24 months (notice 0.23), never its values.
            consent.Property(c => c.Category).HasMaxLength(32);
            consent.Property(c => c.NoticeVersion).HasMaxLength(64);
            consent.Property(c => c.WithdrawnReason).HasMaxLength(32);
            consent.HasIndex(c => new { c.AccountId, c.Category }).IsUnique().HasFilter("withdrawn_at IS NULL");
            consent.HasIndex(c => c.WithdrawnAt);
            consent.ToTable(table => table.HasCheckConstraint("ck_restricted_detail_consents_withdrawal", "(withdrawn_at IS NULL) = (withdrawn_reason IS NULL)"));
        });
        model.Entity<MemberIdentity>(identity =>
        {
            identity.HasKey(i => i.AccountId);
            identity.HasOne<Account>().WithOne().HasForeignKey<MemberIdentity>(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
            identity.Property(i => i.GenderId).HasMaxLength(32);
            identity.Property(i => i.OrientationId).HasMaxLength(32);
            identity.Property(i => i.GenderDescription).HasMaxLength(MatchPolicy.TextMax);
            identity.Property(i => i.PronounId).HasMaxLength(32);
            identity.Property(i => i.Pronouns).HasMaxLength(MatchPolicy.PronounsMax);
        });
        model.Entity<ModeFilter>(filter =>
        {
            filter.HasKey(f => new { f.AccountId, f.ModeId });
            filter.Property(f => f.ModeId).HasMaxLength(32);
            filter.HasOne<Account>().WithMany().HasForeignKey(f => f.AccountId).OnDelete(DeleteBehavior.Cascade);
            filter.HasOne<ConnectionMode>().WithMany().HasForeignKey(f => f.ModeId).OnDelete(DeleteBehavior.Restrict);
            filter.ToTable(t => t.HasCheckConstraint("ck_mode_filters_ages", "(min_age IS NULL OR min_age >= 18) AND (max_age IS NULL OR max_age <= 120) AND (min_age IS NULL OR max_age IS NULL OR min_age <= max_age)"));
            // D472 (#682): detail criteria, checked by the API against the catalogue; always a JSON array.
            filter.Property(f => f.DetailCriteria).HasColumnType("jsonb").HasDefaultValueSql("'[]'::jsonb");
            filter.ToTable(t => t.HasCheckConstraint("ck_mode_filters_detail_criteria", "jsonb_typeof(detail_criteria) = 'array'"));
        });
        // D538 (DEFAULT, #837): private filter presets. The database holds the limit (slot 1–5, unique per account and
        // mode) and the unique name per mode (ignoring case); the snapshot is always a JSON object.
        model.Entity<FilterPreset>(preset =>
        {
            preset.HasKey(p => p.Id);
            preset.Property(p => p.Id).ValueGeneratedNever();
            preset.Property(p => p.ModeId).HasMaxLength(32);
            preset.Property(p => p.Name).HasMaxLength(FilterPresetPolicy.NameMax);
            preset.Property(p => p.NameKey).HasMaxLength(FilterPresetPolicy.NameMax);
            preset.Property(p => p.Snapshot).HasColumnType("jsonb");
            preset.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Cascade);
            preset.HasOne<ConnectionMode>().WithMany().HasForeignKey(p => p.ModeId).OnDelete(DeleteBehavior.Restrict);
            preset.HasIndex(p => new { p.AccountId, p.ModeId, p.Slot }).IsUnique();
            preset.HasIndex(p => new { p.AccountId, p.ModeId, p.NameKey }).IsUnique();
            preset.ToTable(t => t.HasCheckConstraint("ck_filter_presets_slot", $"slot >= 1 AND slot <= {FilterPresetPolicy.MaxPerMode}"));
            preset.ToTable(t => t.HasCheckConstraint("ck_filter_presets_snapshot", "jsonb_typeof(snapshot) = 'object'"));
            preset.ToTable(t => t.HasCheckConstraint("ck_filter_presets_revision", "revision >= 1"));
        });
        model.Entity<FounderPlace>(place =>
        {
            place.HasKey(p => p.Place);
            place.Property(p => p.Place).ValueGeneratedNever();
            // D130: never more than 1,000 places, whatever the configuration says.
            place.ToTable(t => t.HasCheckConstraint("ck_founder_places_place", "place >= 1 AND place <= 1000"));
        });
        // Founder tokens hold no email and no account id, so they survive account deletion (D65).
        model.Entity<FounderToken>(token =>
        {
            token.Property(t => t.Code).HasMaxLength(96);
            token.HasIndex(t => t.Code).IsUnique();
            token.HasIndex(t => t.Place);
            token.Property(t => t.InvalidatedReason).HasMaxLength(32);
            token.HasOne<FounderPlace>().WithMany().HasForeignKey(t => t.Place).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<MemberAppearance>(appearance=>
        {
            appearance.ToTable("member_appearances",t=>t.HasCheckConstraint("ck_member_appearance_revision","revision>0 AND last_change_id<>'00000000-0000-0000-0000-000000000000'::uuid"));
            appearance.HasKey(a=>a.AccountId);
            appearance.Property(a=>a.Scheme).HasMaxLength(32);appearance.Property(a=>a.Mode).HasMaxLength(16);
            appearance.HasOne<Account>().WithOne().HasForeignKey<MemberAppearance>(a=>a.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<BetaEnrolment>(enrolment =>
        {
            enrolment.Property(e => e.Email).HasMaxLength(254);
            enrolment.Property(e=>e.InvitationState).HasMaxLength(24).HasDefaultValue("not-queued");
            enrolment.Property(e=>e.InvitationAttempts).HasDefaultValue(0);
            enrolment.Property(e=>e.InvitationOutcomeCode).HasMaxLength(48);
            enrolment.HasIndex(e=>new{e.InvitationState,e.InvitationNextAttemptAt});
            enrolment.ToTable(t=>t.HasCheckConstraint("ck_beta_invitation","invitation_state IN ('not-queued','pending','dispatching','accepted','rejected','unknown','cancelled','expired') AND invitation_attempts BETWEEN 0 AND 3 AND ((invitation_state='not-queued' AND invitation_queued_at IS NULL AND invitation_attempts=0) OR (invitation_state<>'not-queued' AND invitation_queued_at IS NOT NULL))"));
            enrolment.Property(e=>e.IosDistributionState).HasMaxLength(24).HasDefaultValue("not-recorded");
            enrolment.Property(e=>e.IosDistributionRevision).HasDefaultValue(0L);
            enrolment.ToTable(t=>t.HasCheckConstraint("ck_beta_ios_record","ios_distribution_state IN ('not-recorded','not-invited','invited','accepted','removed') AND ios_distribution_revision>=0 AND ((ios_distribution_revision=0 AND ios_distribution_changed_at IS NULL AND ios_distribution_changed_by IS NULL) OR (ios_distribution_revision>0 AND ios_distribution_changed_at IS NOT NULL AND ios_distribution_changed_by IS NOT NULL))"));
            // One live enrolment per address; a revoked one can be added again later.
            enrolment.HasIndex(e => e.Email).IsUnique().HasFilter("revoked_at IS NULL");
            enrolment.HasIndex(e => e.AccountId);
        });
        model.Entity<TrustedContact>(c=>
        {
            c.Property(x=>x.DisplayName).HasMaxLength(80);c.Property(x=>x.PreferredFirstName).HasMaxLength(50);c.Property(x=>x.Channel).HasMaxLength(8);c.Property(x=>x.InvitationStatus).HasMaxLength(24);
            c.ToTable(t=>{t.HasCheckConstraint("ck_trusted_contact_hash","octet_length(destination_lookup_hash)=32 AND octet_length(destination_encrypted)>=29 AND (consent_token_hash IS NULL OR octet_length(consent_token_hash)=32) AND (management_token_hash IS NULL OR octet_length(management_token_hash)=32)");t.HasCheckConstraint("ck_trusted_contact_channel","channel IN ('email','sms')");});
            c.HasIndex(x=>new{x.MemberId,x.CreatedAt});c.HasIndex(x=>x.DestinationLookupHash);
            c.HasIndex(x=>x.ConsentTokenHash).IsUnique().HasFilter("consent_token_hash IS NOT NULL");
            c.HasIndex(x=>x.ManagementTokenHash).IsUnique().HasFilter("management_token_hash IS NOT NULL");
        });
        model.Entity<MeetingSafetySession>(s=>
        {
            s.Property(x=>x.PreferredFirstName).HasMaxLength(50);s.Property(x=>x.TimeZoneId).HasMaxLength(100);
            s.Property(x=>x.VenueOrArea).HasMaxLength(160);s.Property(x=>x.MemberNote).HasMaxLength(500);s.Property(x=>x.PrivateFeedback).HasMaxLength(1000);
            s.ToTable(t=>t.HasCheckConstraint("ck_meeting_safety_clocks","final_check_in_at>starts_at AND ((closed_at IS NULL AND purge_after IS NULL) OR (closed_at IS NOT NULL AND purge_after=closed_at+interval '720 hours'))"));
            s.HasIndex(x=>new{x.MemberId,x.CreatedAt});s.HasIndex(x=>new{x.ClosedAt,x.FinalCheckInAt});s.HasIndex(x=>x.PurgeAfter);
            // Issue 839 (D543): the accepted meet-up a session was started from, if any.
            s.HasOne<Meetup>().WithMany().HasForeignKey(x=>x.MeetupId).OnDelete(DeleteBehavior.SetNull);s.HasIndex(x=>x.MeetupId);
        });
        model.Entity<MeetingSafetyRecipient>(r=>
        {
            r.HasIndex(x=>new{x.SessionId,x.TrustedContactId}).IsUnique();r.Property(x=>x.NotificationStatus).HasMaxLength(24);
            r.HasOne<MeetingSafetySession>().WithMany().HasForeignKey(x=>x.SessionId).OnDelete(DeleteBehavior.Cascade);
            r.HasOne<TrustedContact>().WithMany().HasForeignKey(x=>x.TrustedContactId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<MeetingSafetyLink>(l=>
        {
            l.ToTable(t=>t.HasCheckConstraint("ck_meeting_safety_token","octet_length(token_hash)=32 AND expires_at>created_at AND expires_at<=created_at+interval '720 hours'"));
            l.HasIndex(x=>x.TokenHash).IsUnique();l.HasIndex(x=>x.ExpiresAt);
            l.HasOne<MeetingSafetyRecipient>().WithMany().HasForeignKey(x=>x.RecipientId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MeetingSafetyCheckIn>(c=>
        {
            c.ToTable(t=>t.HasCheckConstraint("ck_meeting_safety_grace","grace_ends_at=due_at+interval '30 minutes' AND (escalated_at IS NULL OR escalated_at>=grace_ends_at)"));
            c.Property(x=>x.Response).HasMaxLength(24);c.HasIndex(x=>new{x.SessionId,x.DueAt}).IsUnique();c.HasIndex(x=>new{x.GraceEndsAt,x.EscalatedAt});
            c.HasOne<MeetingSafetySession>().WithMany().HasForeignKey(x=>x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MeetingSafetyEvent>(e=>
        {
            e.Property(x=>x.Kind).HasMaxLength(32);e.HasIndex(x=>new{x.SessionId,x.Id});
            e.HasIndex(x=>new{x.SessionId,x.CommandId}).IsUnique().HasFilter("command_id IS NOT NULL");
            e.HasOne<MeetingSafetySession>().WithMany().HasForeignKey(x=>x.SessionId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<MeetingSafetyOutbox>(o=>
        {
            o.Property(x=>x.Kind).HasMaxLength(32);o.Property(x=>x.Status).HasMaxLength(24);o.Property(x=>x.DedupeKey).HasMaxLength(200);
            o.HasIndex(x=>x.DedupeKey).IsUnique();o.HasIndex(x=>new{x.Status,x.NextAttemptAt});o.HasIndex(x=>x.MemberId);
        });
        model.Entity<MeetingSafetyContactChallenge>(c=>
        {
            c.HasOne<MeetingSafetyRecipient>().WithMany().HasForeignKey(x=>x.RecipientId).OnDelete(DeleteBehavior.Cascade);
            c.HasIndex(x=>new{x.RecipientId,x.CreatedAt});c.HasIndex(x=>new{x.DestinationHash,x.CreatedAt});
            c.ToTable(t=>t.HasCheckConstraint("ck_meeting_contact_challenge","octet_length(destination_hash)=32 AND octet_length(code_hash)=32 AND expires_at>created_at AND expires_at<=created_at+interval '5 minutes' AND failed_attempts BETWEEN 0 AND 5"));
        });
        model.Entity<MeetingSafetyContactReadGrant>(g=>
        {
            g.HasOne<MeetingSafetyRecipient>().WithMany().HasForeignKey(x=>x.RecipientId).OnDelete(DeleteBehavior.Cascade);
            g.HasIndex(x=>x.TokenHash).IsUnique();g.HasIndex(x=>x.RecipientId);
            g.ToTable(t=>t.HasCheckConstraint("ck_meeting_contact_read_grant","octet_length(token_hash)=32 AND expires_at>created_at AND expires_at<=created_at+interval '4 hours'"));
        });
        model.AddReportOutcomes();
        model.AddModerationTransparency();
        model.AddPolicyNotices();
        model.Entity<BetaJourneyDay>(b=>
        {
            b.ToTable("beta_journey_days");b.HasKey(x=>new{x.AccountId,x.Day,x.Dataset});b.Property(x=>x.Dataset).HasMaxLength(24);
            b.HasOne<Account>().WithMany().HasForeignKey(x=>x.AccountId).OnDelete(DeleteBehavior.Cascade);b.HasIndex(x=>x.Day);
            b.ToTable(t=>t.HasCheckConstraint("ck_beta_journey_day","dataset IN ('unknown','local-synthetic','production') AND (NOT explore_has_peer OR explore_succeeded)"));
        });
        var acceptance=model.Entity<PolicyAcceptance>();acceptance.ToTable("policy_acceptances");acceptance.HasKey(a=>new{a.AccountId,a.Version});
        acceptance.Property(a=>a.Version).HasMaxLength(40);acceptance.Property(a=>a.ContentSha256).HasMaxLength(64);
        acceptance.HasOne<Account>().WithMany().HasForeignKey(a=>a.AccountId).OnDelete(DeleteBehavior.Cascade);
        acceptance.ToTable(t=>t.HasCheckConstraint("ck_policy_acceptance","version ~ '^[A-Za-z0-9][A-Za-z0-9.-]{0,39}$' AND content_sha256 ~ '^[0-9a-f]{64}$'"));
        model.AddModerationInspectionTotals();
        model.Entity<TextHarmIntent>(i=>
        {
            i.Property(x=>x.ModeId).HasMaxLength(32);i.Property(x=>x.Result).HasMaxLength(32);
            i.HasIndex(x=>new{x.ProcessedAt,x.CreatedAt});i.HasIndex(x=>x.AccountId);
            i.HasIndex(x=>new{x.AccountId,x.Source,x.SourceId,x.Revision}).IsUnique();
            i.ToTable(t=>t.HasCheckConstraint("ck_text_harm_intent","(processed_at IS NULL AND sealed_text IS NOT NULL AND octet_length(sealed_text)>=29 AND result IS NULL) OR (processed_at IS NOT NULL AND sealed_text IS NULL AND result IS NOT NULL)"));
        });
        model.Entity<TextHarmReview>(r=>
        {
            r.Property(x=>x.ModeId).HasMaxLength(32);r.Property(x=>x.SourceRevision).HasMaxLength(36);
            r.Property(x=>x.DetectorVersion).HasMaxLength(80);r.Property(x=>x.Outcome).HasMaxLength(32);
            r.HasIndex(x=>x.IntentId).IsUnique();r.HasIndex(x=>x.CaseId);r.HasIndex(x=>x.SubjectAccountId);
            r.HasOne<ModerationCase>().WithMany().HasForeignKey(x=>x.CaseId).OnDelete(DeleteBehavior.Restrict);
            r.ToTable(t=>t.HasCheckConstraint("ck_text_harm_review","(sealed_evidence IS NOT NULL AND octet_length(sealed_evidence)>=29 AND evidence_disposed_at IS NULL) OR (sealed_evidence IS NULL AND evidence_disposed_at IS NOT NULL)"));
        });
        model.Entity<ContentRemoval>(r=>
        {
            r.Property(x=>x.Field).HasMaxLength(24);r.Property(x=>x.ModeId).HasMaxLength(32);r.Property(x=>x.Target).HasMaxLength(64);
            r.HasIndex(x=>x.CaseId);r.HasIndex(x=>x.SubjectAccountId);r.HasIndex(x=>x.MessageId);
            r.HasOne<ModerationCase>().WithMany().HasForeignKey(x=>x.CaseId).OnDelete(DeleteBehavior.Restrict);
            r.HasOne<Report>().WithMany().HasForeignKey(x=>x.ReportId).OnDelete(DeleteBehavior.Restrict);
            r.ToTable(t=>t.HasCheckConstraint("ck_content_removal_evidence","(sealed_snapshot IS NOT NULL AND octet_length(snapshot_hash)=32 AND octet_length(sealed_snapshot)>=29 AND evidence_disposed_at IS NULL) OR (sealed_snapshot IS NULL AND octet_length(snapshot_hash)=0 AND evidence_disposed_at IS NOT NULL AND evidence_disposed_at>=removed_at)"));
        });
        model.Entity<AuditEntry>(audit =>
        {
            audit.Property(a => a.Actor).HasMaxLength(16);
            audit.Property(a => a.Action).HasMaxLength(64);
            audit.Property(a => a.TargetType).HasMaxLength(32);
            audit.Property(a => a.TargetId).HasMaxLength(64);
            audit.Property(a => a.Detail).HasMaxLength(512);
            audit.HasIndex(a => new { a.ActorAccountId, a.Action, a.At });
        });

        model.AddPhotoReviewWorkflows();
        model.AddSocialLinks();
        model.AddTicketing();
        model.AddBilling();
        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(Snake(entity.GetTableName()!));
            foreach (var property in entity.GetProperties())
            {
                // D530: PostgreSQL's xmin row version keeps its system column name.
                if (property.GetColumnName() != "xmin") property.SetColumnName(Snake(property.Name));
                var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
                if (type.IsEnum) property.SetProviderClrType(typeof(string));
                // Several flags are stored together, so they need more room than one name.
                if (type.IsEnum) property.SetMaxLength(type == typeof(BillingPermission) ? 160 : 32);
            }
            foreach (var key in entity.GetKeys()) key.SetName(Snake(key.GetName()!));
            foreach (var foreignKey in entity.GetForeignKeys()) foreignKey.SetConstraintName(Snake(foreignKey.GetConstraintName()!));
            foreach (var index in entity.GetIndexes()) index.SetDatabaseName(Snake(index.GetDatabaseName()!));
        }
    }

    private static string Snake(string name)
    {
        var builder = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0 && name[i - 1] != '_' && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1])))
                builder.Append('_');
            builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }
}
