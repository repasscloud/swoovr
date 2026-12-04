using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Swoovr.Api.Accounts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

namespace Swoovr.Api.Evidence;

/// <summary>
/// The evidence keys (D189): `Evidence:Keys:{n}` (base64, 32 bytes, versioned), or else one derived from founder secret1 with its own label, so no key is shared with contact history or the email holds. Key Vault when hosted.
/// </summary>
public sealed class EvidenceKeys(IConfiguration configuration, Founders founders)
{
    public IReadOnlyDictionary<byte, byte[]> Encryption { get; } = Read(configuration, founders);
    public byte? CurrentVersion => Encryption.Count == 0 ? null : Encryption.Keys.Max();

    private static Dictionary<byte, byte[]> Read(IConfiguration configuration, Founders founders)
    {
        var keys = new Dictionary<byte, byte[]>();
        foreach (var entry in configuration.GetSection("Evidence:Keys").GetChildren())
            if (byte.TryParse(entry.Key, out var version) && entry.Value is { Length: > 0 } value && Convert.FromBase64String(value) is { Length: 32 } key)
                keys[version] = key;
        // #89: the derived key stays version 1 (still readable) after newer versions are configured, until `keys rotate`.
        if (!keys.ContainsKey(1) && founders.DeriveLegacyKey("swoovr:evidence:encryption:v1") is { } legacy)
            keys[1] = legacy;
        return keys;
    }
}

/// <summary>
/// Legal holds and evidence preservation (policy §3, §7, §13; D189). Captures what a hold covers into the restricted
/// evidence store, keeps the hash-chained custody log, tells the purge jobs what they must leave alone, and disposes copies only after release and the applicable independent retention schedule. Nothing here writes content to logs or the audit trail.
/// </summary>
public sealed class EvidencePreservation(IServiceProvider services, EvidenceKeys keys, ContactHistoryKeys contactKeys)
{
    private SwoovrDbContext db => services.GetRequiredService<SwoovrDbContext>();

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public bool Configured => keys.CurrentVersion is not null;
    public DateTimeOffset CurrentTime => services.GetRequiredService<TimeProvider>().GetUtcNow();

    /// <summary>Live holds and their scopes, for the purge jobs and capture.</summary>
    public async Task<(List<LegalHold> Holds, List<LegalHoldScope> Scopes)> LiveAsync(CancellationToken cancellationToken)
    {
        var holds = await db.LegalHolds.Where(h => h.Status != LegalHoldStatus.Released).ToListAsync(cancellationToken);
        var ids = holds.Select(h => h.Id).ToList();
        return (holds, await db.LegalHoldScopes.Where(s => ids.Contains(s.HoldId)).ToListAsync(cancellationToken));
    }

    /// <summary>Accounts any live hold names: their tombstones, cases and contact history must not be purged.</summary>
    public async Task<HashSet<Guid>> HeldAccountsAsync(CancellationToken cancellationToken) =>
        (await (from s in db.LegalHoldScopes join h in db.LegalHolds on s.HoldId equals h.Id
                where h.Status != LegalHoldStatus.Released && s.Kind == HoldScopeKind.Account select s.TargetId).ToListAsync(cancellationToken)).ToHashSet();

    /// <summary>
    /// D195 (procedure §14): purges fail closed. These return null when hold status can't be read reliably, and every
    /// purge path then deletes nothing. `Evidence:HoldCheckUnavailable` simulates that in Development only (tests).
    /// </summary>
    public async Task<HashSet<Guid>?> TryHeldAccountsAsync(CancellationToken cancellationToken)
    {
        if (SimulatedUnavailable) return null;
        try { return await HeldAccountsAsync(cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<EvidencePreservation>>().LogError(exception, "Hold status unavailable; purging nothing.");
            return null;
        }
    }

    public async Task<(List<LegalHold> Holds, List<LegalHoldScope> Scopes)?> TryLiveAsync(CancellationToken cancellationToken)
    {
        if (SimulatedUnavailable) return null;
        try { return await LiveAsync(cancellationToken); }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            services.GetRequiredService<ILogger<EvidencePreservation>>().LogError(exception, "Hold status unavailable; purging nothing.");
            return null;
        }
    }

    private bool SimulatedUnavailable => services.GetRequiredService<IHostEnvironment>().IsDevelopment()
        && services.GetRequiredService<IConfiguration>().GetValue("Evidence:HoldCheckUnavailable", false);

    /// <summary>D195 (§7): whether a live hold names this account, for admin deletion routes. Null when unknown (refuse).</summary>
    public async Task<bool?> HeldAsync(Guid account, CancellationToken cancellationToken) =>
        await TryHeldAccountsAsync(cancellationToken) is { } held ? held.Contains(account) : null;

    /// <summary>Appends one entry to a hold's custody chain (ids and machine values only).</summary>
    public async Task CustodyAsync(Guid hold, Guid? actor, string action, string? detail, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        await using var ownedTransaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
        // Transaction lock survives until an outer transaction commits; a helper return can never expose an uncommitted predecessor.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Retention.PreservationLease.HoldNamespace}, {AccountLifecycleLease.Key(hold)})", cancellationToken);
        var previous = await db.CustodyEvents.Where(c => c.HoldId == hold).OrderByDescending(c => c.Sequence).Select(c => c.Hash).FirstOrDefaultAsync(cancellationToken) ?? [];
        var at = DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds());
        db.CustodyEvents.Add(new CustodyEvent { HoldId = hold, At = at, ActorAccountId = actor, Action = action, Detail = detail, PreviousHash = previous,
            Hash = EvidenceSeal.Chain(previous, hold, at, actor, action, detail) });
        await db.SaveChangesAsync(cancellationToken);
        if (ownedTransaction is not null) await ownedTransaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Captures everything the hold covers that isn't already preserved with the same content: accounts, profiles and
    /// per-mode presentations, identity choices, verified number and contact history, requests, conversations and their
    /// messages (deleted-for-both text while it is still kept, D167), reports, cases and their evidence, sanctions,
    /// verification outcomes and audit entries, within the hold's period. Returns how many items were added.
    /// </summary>
    public async Task<int> CaptureAsync(LegalHold hold, Guid? actor, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        await using var holdMutex = await Retention.PreservationLease.HoldAsync(db, hold.Id, cancellationToken);
        await db.Entry(hold).ReloadAsync(cancellationToken);
        if (hold.Status == LegalHoldStatus.Released) throw new InvalidOperationException("Released preservation cannot capture new source data.");
        if (keys.CurrentVersion is not { } version) throw new InvalidOperationException("Evidence keys are not configured.");
        var scopes = await db.LegalHoldScopes.Where(s => s.HoldId == hold.Id).ToListAsync(cancellationToken);
        var accounts = scopes.Where(s => s.Kind == HoldScopeKind.Account).Select(s => s.TargetId).ToList();
        var named = scopes.Where(s => s.Kind == HoldScopeKind.Conversation).Select(s => s.TargetId).ToList();
        var known = (await db.EvidenceItems.Where(i => i.HoldId == hold.Id).Select(i => new { i.Kind, i.RecordId, i.Sha256 }).ToListAsync(cancellationToken))
            .Select(i => (i.Kind, i.RecordId, Convert.ToHexString(i.Sha256))).ToHashSet();
        var capture = 1 + (await db.EvidenceItems.Where(i => i.HoldId == hold.Id).Select(i => (int?)i.Capture).MaxAsync(cancellationToken) ?? 0);
        var added = 0;
        var retentionCases = hold.RetentionCaseIds?.ToHashSet();
        var relatedAccounts = hold.RelatedAccountIds?.ToHashSet();
        void Add(string kind, string source, string recordId, Guid? account, object content)
        {
            if (account is { } owner) relatedAccounts?.Add(owner);
            switch (content)
            {
                case Conversation c: relatedAccounts?.UnionWith([c.PairLow, c.PairHigh]); break;
                case ConnectionRequest r: relatedAccounts?.UnionWith([r.FromAccountId, r.ToAccountId]); break;
                case Block b: relatedAccounts?.UnionWith([b.BlockerAccountId, b.BlockedAccountId]); break;
            }
            var reviewCase = content switch { ModerationCase c => (Guid?)c.Id, Report r => r.CaseId, CaseEvidence e => e.CaseId, Sanction s => s.CaseId, _ => null };
            if (reviewCase is { } related) retentionCases?.Add(related);
            var json = JsonSerializer.Serialize(content, Json);
            var hash = EvidenceSeal.Hash(json);
            if (!known.Add((kind, recordId, Convert.ToHexString(hash)))) return;
            db.EvidenceItems.Add(new EvidenceItem
            {
                Id = Guid.NewGuid(), HoldId = hold.Id, Capture = capture, Kind = kind, Source = source, RecordId = recordId, AccountId = account,
                CapturedAt = now, CapturedBy = actor, Sha256 = hash, Sealed = EvidenceSeal.Seal(version, keys.Encryption[version], json),
            });
            added++;
        }
        bool InPeriod(DateTimeOffset at) => LegalHoldPolicy.InPeriod(hold, at);

        foreach (var id in accounts)
        {
            if (await db.Accounts.FindAsync([id], cancellationToken) is { } account) Add("account", "accounts", id.ToString(), id, account);
            if (await db.MemberProfiles.FindAsync([id], cancellationToken) is { } profile) Add("profile", "member_profiles", id.ToString(), id, profile);
            // #91: what others could see in each mode over the period.
            foreach (var shown in await db.ProfileVersions.Where(v => v.AccountId == id).OrderBy(v => v.CapturedAt).ToListAsync(cancellationToken))
                if (InPeriod(shown.CapturedAt)) Add("profile-version", "profile_versions", shown.Id.ToString(), id, shown);
            foreach (var mode in await db.MemberModes.Where(m => m.AccountId == id).ToListAsync(cancellationToken))
                Add("mode", "member_modes", $"{id:N}:{mode.ModeId}", id, new
                {
                    Mode = mode,
                    Intentions = await db.MemberModeIntentions.Where(i => i.AccountId == id && i.ModeId == mode.ModeId).Select(i => i.IntentionId).ToListAsync(cancellationToken),
                });
            if (await db.MemberIdentities.FindAsync([id], cancellationToken) is { } identity) Add("identity", "member_identities", id.ToString(), id, identity);
            if (await db.MemberPhones.FindAsync([id], cancellationToken) is { } phone) Add("phone", "member_phones", id.ToString(), id, phone);
            foreach (var past in await db.ContactHistories.Where(h => h.AccountId == id).ToListAsync(cancellationToken))
                Add("contact-history", "contact_histories", past.Id.ToString(), id, new
                {
                    past.Id, past.AccountId, past.ContactType, past.ValidFrom, past.ValidUntil, past.ChangedBy, past.ChangeReason,
                    Value = ContactHistoryPolicy.Decrypt(contactKeys.Encryption, past.EncryptedValue),
                    ChangeEvidence=ContactHistoryPolicy.Evidence(contactKeys.Encryption,past.EncryptedValue),
                });
            foreach (var request in await db.ConnectionRequests.Where(r => r.FromAccountId == id || r.ToAccountId == id).ToListAsync(cancellationToken))
                if (InPeriod(request.CreatedAt)) Add("request", "connection_requests", request.Id.ToString(), id, request);
            foreach (var block in await db.Blocks.Where(b => b.BlockerAccountId == id || b.BlockedAccountId == id).ToListAsync(cancellationToken))
                if (InPeriod(block.CreatedAt)) Add("block", "blocks", $"{block.BlockerAccountId:N}{block.BlockedAccountId:N}", id, block);
            foreach (var conversation in await db.Conversations.Where(c => (c.PairLow == id || c.PairHigh == id) && (named.Count == 0 || named.Contains(c.Id))).ToListAsync(cancellationToken))
            {
                Add("conversation", "conversations", conversation.Id.ToString(), id, conversation);
                foreach (var message in await db.Messages.Where(m => m.ConversationId == conversation.Id).OrderBy(m => m.SentAt).ToListAsync(cancellationToken))
                    if (InPeriod(message.SentAt))
                    {
                        Add("message", "messages", message.Id.ToString(), message.SenderAccountId, new
                        {
                            Message = message,
                            HiddenBy = await db.MessageHides.Where(h => h.MessageId == message.Id).Select(h => new { h.AccountId, h.HiddenAt }).ToListAsync(cancellationToken),
                            // PR 583 review: a meet-up card's plan (place, time, category, state) lives on its own row, which the
                            // message's deletion cascades away; held evidence keeps it.
                            Meetup = message.MeetupId is { } plan ? await db.Meetups.AsNoTracking().SingleOrDefaultAsync(x => x.Id == plan, cancellationToken) : null,
                            // PR 787 review: a bot card's prompt, options and choice live on their own row, which goes with the message.
                            BotCard = message.Kind == MessageKind.BotCard ? await db.BotCards.AsNoTracking().SingleOrDefaultAsync(c => c.MessageId == message.Id, cancellationToken) : null,
                        });
                        if (message.MediaId is { } photo && await db.MediaItems.FindAsync([photo], cancellationToken) is { } attachment)
                            await AddMediaAsync(attachment, Add, cancellationToken);
                    }
            }
            foreach (var report in await db.Reports.Where(r => r.ReporterAccountId == id || r.SubjectAccountId == id).ToListAsync(cancellationToken))
            {
                if (InPeriod(report.CreatedAt))
                {
                    retentionCases?.Add(report.CaseId);
                    relatedAccounts?.UnionWith([report.ReporterAccountId, report.SubjectAccountId]);
                    Add("report", "reports", report.Id.ToString(), id, new
                    {
                        report.Id, report.ReporterAccountId, report.SubjectAccountId, report.SubjectType, report.SubjectRef, report.CategoryId, report.Priority,
                        report.Text, report.CaseId, report.CreatedAt, report.Police,
                        // D190: the reporter's police reference, opened into the sealed evidence item.
                        PoliceReference = report.PoliceReference is { } sealedReference ? EvidenceSeal.Open(keys.Encryption, sealedReference) : null,
                    });
                }
            }
            foreach (var item in await db.ModerationCases.Where(c => c.SubjectAccountId == id).ToListAsync(cancellationToken))
            {
                Add("case", "moderation_cases", item.Id.ToString(), id, item);
                foreach (var evidence in await db.CaseEvidence.Where(e => e.CaseId == item.Id).ToListAsync(cancellationToken))
                {
                    // Q206 (D521): a sealed reference is captured with its content, so the hold's copy stands on its own. The
                    // row's fields stay at the top level (caseId and reportId resolve the hold's provenance, SafetyRetention).
                    Add("case-evidence", "case_evidence", evidence.Id.ToString(), id, evidence.EvidenceItemId is null ? evidence : new
                    {
                        evidence.Id, evidence.CaseId, evidence.ReportId, evidence.Kind, evidence.CapturedAt, evidence.MediaIds, evidence.EvidenceItemId, evidence.Sha256,
                        Snapshot = await ReportEvidence.ContentAsync(db, keys, evidence, cancellationToken),
                    });
                    // PR 757 review (D499, D189): the media the evidence names (a reporter's images, a reported chat or profile
                    // photo) is sealed with it, even when its owner isn't in the hold's scope.
                    if (evidence.MediaIds is { Length: > 0 } evidenceMedia)
                        foreach (var media in await db.MediaItems.Where(m => evidenceMedia.Contains(m.Id)).ToListAsync(cancellationToken))
                            await AddMediaAsync(media, Add, cancellationToken);
                }
            }
            foreach(var removal in await db.Set<ContentRemoval>().AsNoTracking().Where(r=>r.SubjectAccountId==id||db.Reports.Any(report=>report.Id==r.ReportId&&report.ReporterAccountId==id)).ToListAsync(cancellationToken))
            {
                retentionCases?.Add(removal.CaseId);relatedAccounts?.Add(removal.SubjectAccountId);
                var original=removal.SealedSnapshot is null?null:EvidenceSeal.Open(keys.Encryption,removal.SealedSnapshot);
                if(original is not null&&!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(EvidenceSeal.Hash(original),removal.SnapshotHash))throw new InvalidOperationException("Content-removal evidence integrity unavailable.");
                Add("content-removal","content_removal",removal.Id.ToString(),removal.SubjectAccountId,new{removal.Id,removal.CaseId,removal.ReportId,removal.SubjectAccountId,removal.ActorAccountId,removal.Field,removal.ModeId,removal.MessageId,removal.RemovedAt,removal.EvidenceDisposedAt,original});
            }
            if(await db.Set<MemberAppearance>().AsNoTracking().SingleOrDefaultAsync(a=>a.AccountId==id,cancellationToken) is{}appearance)
                Add("appearance","member_appearances",id.ToString(),id,appearance);
            foreach(var enrolment in await db.BetaEnrolments.AsNoTracking().Where(e=>e.AccountId==id).ToListAsync(cancellationToken))
                Add("beta-enrolment","beta_enrolments",enrolment.Id.ToString(),id,enrolment);
            foreach(var observation in await db.Set<BetaJourneyDay>().AsNoTracking().Where(r=>r.AccountId==id).ToListAsync(cancellationToken))
                Add("beta-journey","beta_journey_days",id+"/"+observation.Day.ToString("yyyy-MM-dd")+"/"+observation.Dataset,id,observation);
            // D510 (PR 787 review): a question handed to the team, with its consent, assignment and resolution, before deletion removes it.
            foreach(var handoff in await db.BotHandoffs.AsNoTracking().Where(h=>h.MemberAccountId==id||h.BotAccountId==id).ToListAsync(cancellationToken))
            {
                if(!InPeriod(handoff.CreatedAt))continue;
                Add("bot-handoff","bot_handoffs",handoff.Id.ToString(),handoff.MemberAccountId,handoff);
                // D527 (#860): the request's thread (follow-ups and team replies) is captured with its question.
                foreach(var message in await db.BotHandoffMessages.AsNoTracking().Where(m=>m.HandoffId==handoff.Id).OrderBy(m=>m.SentAt).ToListAsync(cancellationToken))
                    Add("bot-handoff-message","bot_handoff_messages",message.Id.ToString(),handoff.MemberAccountId,message);
            }
            // Issue 839 (D543): private meet-up answers by or about a held member, before deletion or retention removes them.
            foreach(var feedback in await db.MeetupFeedback.AsNoTracking().Where(f=>f.AccountId==id||f.AboutAccountId==id).ToListAsync(cancellationToken))
                if(InPeriod(feedback.CreatedAt))Add("meetup-feedback","meetup_feedback",feedback.Id.ToString(),feedback.AccountId,feedback);
            if(await Accounts.AdviceAcknowledgements.ReadAsync(db,id,cancellationToken) is{}advice && advice.AcknowledgedAt is{}acknowledgedAt && InPeriod(acknowledgedAt))
                Add("safety-advice-acknowledgement","safety_advice_acknowledgements",id+"/"+advice.Revision,id,new{accountId=id,advice.Revision,advice.AcknowledgedAt});
            foreach(var acceptance in await db.Set<PolicyAcceptance>().AsNoTracking().Where(p=>p.AccountId==id).ToListAsync(cancellationToken))
                Add("policy-acceptance","policy_acceptances",id+"/"+acceptance.Version,id,acceptance);
            foreach(var target in await db.Set<PolicyNoticeRecipient>().AsNoTracking().Where(r=>r.AccountId==id).ToListAsync(cancellationToken))
            {
                var publication=await db.Set<PolicyNoticePublication>().AsNoTracking().SingleOrDefaultAsync(p=>p.Id==target.PublicationId,cancellationToken);
                Add("policy-notice","policy_notice_recipients",target.PublicationId+"/"+id,id,new{accountId=id,target.PublicationId,target.Status,target.CreatedAt,target.CompletedAt,publication});
            }
            foreach(var fact in await db.Set<ModerationTransparencyFact>().AsNoTracking().Where(f=>f.SubjectAccountId==id||f.SourceCaseId!=null&&db.Reports.Any(r=>r.CaseId==f.SourceCaseId&&r.ReporterAccountId==id)).ToListAsync(cancellationToken))
            {
                if(fact.SourceCaseId is{}reviewId)retentionCases?.Add(reviewId);relatedAccounts?.UnionWith([id,fact.SubjectAccountId]);
                Add("moderation-transparency","moderation_transparency_facts",fact.Id.ToString(),id,fact);
            }
            foreach(var review in await db.Set<TextHarmReview>().AsNoTracking().Where(r=>r.SubjectAccountId==id||r.RelatedAccountIds.Contains(id)).ToListAsync(cancellationToken))
            {
                retentionCases?.Add(review.CaseId);relatedAccounts?.UnionWith(review.RelatedAccountIds);
                var original=review.SealedEvidence is null?null:EvidenceSeal.Open(keys.Encryption,review.SealedEvidence);
                Add("text-harm-review","text_harm_review",review.Id.ToString(),id,new{review.Id,review.CaseId,review.SubjectAccountId,review.RelatedAccountIds,review.Source,review.SourceId,review.ModeId,review.CreatedAt,review.ReviewedAt,review.Outcome,original});
            }
            foreach(var intent in await db.Set<TextHarmIntent>().AsNoTracking().Where(i=>i.AccountId==id&&i.SealedText!=null).ToListAsync(cancellationToken))
            {
                relatedAccounts?.Add(id);
                Add("text-harm-intent","text_harm_intent",intent.Id.ToString(),id,new{intent.Id,intent.AccountId,intent.Source,intent.SourceId,intent.ModeId,intent.CreatedAt,original=EvidenceSeal.Open(keys.Encryption,intent.SealedText!)});
            }
            foreach (var sanction in await db.Sanctions.Where(s => s.AccountId == id).ToListAsync(cancellationToken))
                Add("sanction", "sanctions", sanction.Id.ToString(), id, sanction);
            foreach (var attempt in await db.IdVerificationAttempts.Where(a => a.AccountId == id).ToListAsync(cancellationToken))
                Add("verification", "id_verification_attempts", attempt.Id.ToString(), id, new { attempt.Id, attempt.SessionId, attempt.State, attempt.ProviderStatus, attempt.CreatedAt, attempt.UpdatedAt });
            var key = id.ToString();
            foreach (var entry in await db.AuditEntries.Where(e => e.ActorAccountId == id || e.TargetId == key).OrderBy(e => e.At).Take(2000).ToListAsync(cancellationToken))
                if (InPeriod(entry.At)) Add("audit", "audit_entries", entry.Id.ToString(), id, entry);
            await ExtraAsync(hold, id, Add, cancellationToken);
        }
        if (retentionCases is not null) hold.RetentionCaseIds = retentionCases.Order().ToArray();
        if (relatedAccounts is not null) hold.RelatedAccountIds = relatedAccounts.Order().ToArray();
        await CustodyAsync(hold.Id, actor, "captured", $"capture:{capture};items:{added}", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken); // Capture/dedup/numbering commit while the hold mutex is still owned.
        return added;
    }

    /// <summary>D191: the verified identity record, opened into the sealed evidence item (only `legal` can export it).</summary>
    private async Task ExtraAsync(LegalHold hold, Guid account, Action<string, string, string, Guid?, object> add, CancellationToken cancellationToken)
    {
        foreach (var media in await db.MediaItems.Where(i => i.AccountId == account).ToListAsync(cancellationToken))
            await AddMediaAsync(media, add, cancellationToken);
        foreach (var decision in await db.Set<MediaDecisionRecord>().Where(d => d.AccountId == account).ToListAsync(cancellationToken))
            add("media", "media_decision_records", decision.Id.ToString(), account, decision);
        foreach (var appeal in await db.Set<MediaAppeal>().Where(a => a.AccountId == account).ToListAsync(cancellationToken))
            add("media", "media_appeals", appeal.Id.ToString(), account, appeal);
        foreach(var grant in (await db.DobChangeGrants.Where(g=>g.AccountId==account).ToListAsync(cancellationToken)).Where(g=>LegalHoldPolicy.InPeriod(hold,g.CreatedAt)))
            add("identity-record","restricted.dob_change_grants",grant.Id.ToString(),account,grant);
        foreach(var previous in (await db.DobChangeHistories.Where(h=>h.AccountId==account).ToListAsync(cancellationToken)).Where(h=>LegalHoldPolicy.InPeriod(hold,h.ChangedAt)))
            add("identity-record","restricted.dob_change_histories",previous.Id.ToString(),account,new{previous.Id,previous.AccountId,previous.ChangedAt,previous.RetainUntil,
                PreviousDateOfBirth=DobChangePolicy.Open(account,services.GetRequiredService<Verification.IdentityKeys>().Encryption,previous.Sealed)});
        if (await db.VerifiedIdentities.FindAsync([account], cancellationToken) is not { } record) return;
        var fields = services.GetRequiredService<Verification.VerifiedIdentityStore>().OpenForEvidence(record)
            ?? throw new InvalidOperationException("A required identity encryption key is unavailable; preservation is incomplete.");
        add("identity-record", "restricted.verified_identities", account.ToString(), account, new
        {
            record.AccountId, record.SessionId, record.AttemptId, record.VerifiedAt, record.Method, record.Decision, record.IssuingCountry, record.RetainUntil, Fields = fields,
        });
    }

    private async Task AddMediaAsync(MediaItem media, Action<string, string, string, Guid?, object> add, CancellationToken cancellationToken)
    {
            add("media-item", "media_items", media.Id.ToString(), media.AccountId, new
            {
                media.Id, media.AccountId, media.Status, Sha256 = Convert.ToHexStringLower(media.Sha256), UploadSha256 = Convert.ToHexStringLower(media.UploadSha256),
                media.ContentType, media.Width, media.Height, media.Bytes, media.CreatedAt, media.ScreenedAt, media.Screener, media.PolicyVersion, media.Signals,
                media.KnownContentChecked, media.ReviewedBy, media.ReviewedAt, media.ReplacesId, media.CaseId, media.RemovedAt, media.ObjectKey,
                Placements = await db.MediaPlacements.Where(p => p.MediaId == media.Id).Select(p => p.Scope).ToListAsync(cancellationToken),
            });
    }

    /// <summary>
    /// Before final deletion erases an account's records, every live hold over it captures them again, so deletion still
    /// completes for everything the member and others see while held records stay in the evidence store (D189).
    /// </summary>
    public async Task<List<LegalHold>> DeletionHoldsAsync(Guid account, CancellationToken cancellationToken)
    {
        var (holds, scopes) = await LiveAsync(cancellationToken);
        var conversations = await db.Conversations.AsNoTracking().Where(c => c.PairLow == account || c.PairHigh == account).ToListAsync(cancellationToken);
        return holds.Where(h =>
        {
            var named = scopes.Where(s => s.HoldId == h.Id && s.Kind == HoldScopeKind.Account).Select(s => s.TargetId).ToHashSet();
            var narrowed = scopes.Where(s => s.HoldId == h.Id && s.Kind == HoldScopeKind.Conversation).Select(s => s.TargetId).ToHashSet();
            return named.Contains(account) || conversations.Any(c => (named.Contains(c.PairLow) || named.Contains(c.PairHigh)) && (narrowed.Count == 0 || narrowed.Contains(c.Id)));
        }).ToList();
    }

    public async Task<int> PreserveBeforeDeletionAsync(Guid account, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var barrier = await Retention.PreservationLease.SharedAsync(db, cancellationToken);
        var holds = await DeletionHoldsAsync(account, cancellationToken);
        var added = 0;
        foreach (var hold in holds.OrderBy(h => AccountLifecycleLease.Key(h.Id))) added += await CaptureAsync(hold, null, now, cancellationToken);
        if (holds.Count > 0) await db.SaveChangesAsync(cancellationToken);
        return added;
    }

    /// <summary>
    /// D167 with a hold: deleted-for-both message text past its 30 days is kept while a live hold covers the conversation
    /// (either member named, the message inside the hold's period).
    /// </summary>
    public static bool MessageHeld(Message message, Conversation conversation, IReadOnlyList<LegalHold> holds, IReadOnlyCollection<LegalHoldScope> scopes) =>
        holds.Any(h => LegalHoldPolicy.Covers(h, scopes, conversation.PairLow, conversation.Id, message.SentAt)
            || LegalHoldPolicy.Covers(h, scopes, conversation.PairHigh, conversation.Id, message.SentAt));

    /// <summary>Release ends preservation authority; independent review/police retention continues until its applicable disposition.</summary>
    public async Task<int> ReleaseAsync(LegalHold hold, Guid actor, string reason, DateTimeOffset now, CancellationToken cancellationToken, int overlaps = 0)
    {
        await using var barrier = await Retention.PreservationLease.ExclusiveAsync(db, cancellationToken);
        await using var holdMutex = await Retention.PreservationLease.HoldAsync(db, hold.Id, cancellationToken);
        await db.Entry(hold).ReloadAsync(cancellationToken);
        now = CurrentTime;
        await CaptureAsync(hold, actor, now, cancellationToken); // Include covered records added since placement before ending authority.
        var retention = services.GetRequiredService<Retention.SafetyRetention>();
        await retention.ResolveProvenanceAsync(hold, cancellationToken);
        (hold.Status, hold.ReleasedAt, hold.ReleasedBy, hold.ReleaseReason) = (LegalHoldStatus.Released, now, actor, reason.Trim());
        await CustodyAsync(hold.Id, actor, "released", $"schedule-resumed;overlaps:{overlaps}", now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return 0; // Disposal is independently scheduled/retryable, never implied by release.
    }

    /// <summary>Before external identity removal, verify immutable acceptance copies for each directly named active hold.</summary>
    public async Task<bool> PolicyAcceptanceCopiesReadyAsync(Guid account,CancellationToken token)
    {
        var records=await db.Set<PolicyAcceptance>().AsNoTracking().Where(p=>p.AccountId==account).ToListAsync(token);
        if(records.Count==0)return true;
        if(await db.LegalHolds.AnyAsync(h=>h.RelatedAccountIds==null||h.RetentionCaseIds==null,token))return false;
        var ids=await (from hold in db.LegalHolds join scope in db.LegalHoldScopes on hold.Id equals scope.HoldId
            where hold.Status!=LegalHoldStatus.Released&&scope.Kind==HoldScopeKind.Account&&scope.TargetId==account select hold.Id).Distinct().ToListAsync(token);
        foreach(var hold in ids)foreach(var record in records)
        {
            var json=JsonSerializer.Serialize(record,Json);var hash=EvidenceSeal.Hash(json);var key=account+"/"+record.Version;
            var copies=await db.EvidenceItems.AsNoTracking().Where(e=>e.HoldId==hold&&e.Kind=="policy-acceptance"&&e.Source=="policy_acceptances"&&e.RecordId==key&&e.AccountId==account).ToListAsync(token);
            var valid=false;
            foreach(var copy in copies)
                try{if(CryptographicOperations.FixedTimeEquals(copy.Sha256,hash)&&Open(copy)==json){valid=true;break;}}
                catch(Exception error)when(error is CryptographicException or KeyNotFoundException or ArgumentException){}
            if(!valid)return false;
        }
        return true;
    }

    public string Open(EvidenceItem item) => EvidenceSeal.Open(keys.Encryption, item.Sealed);
}
