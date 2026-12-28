using System.Net.Http.Json;
using System.Text.Json;
using Swoovr.Contracts;
namespace Swoovr.Client;

/// <summary>
/// The protected admin API routes (D136), used server-side by Swoovr.Admin with the signed-in staff member's token.
/// Never given to the member WebAssembly client or the member BFF. Every rule is the API's; this only carries requests.
/// </summary>
public sealed partial class AdminClient(HttpClient transport)
{
    public Task<ApiResult<StaffWorkspace>> WorkspaceAsync(CancellationToken token = default) =>
        SendAsync<StaffWorkspace>(HttpMethod.Get, "api/admin/workspace", null, token);

    public Task<ApiResult<RegisteredNamesView>> RegisteredNamesAsync(Guid id,CancellationToken token=default)=>SendAsync<RegisteredNamesView>(HttpMethod.Get,$"api/admin/accounts/{id}/registered-names",null,token);
    public Task<ApiResult<StaffAgeAssurance>> AssuranceAsync(Guid id,CancellationToken token=default)=>SendAsync<StaffAgeAssurance>(HttpMethod.Get,$"api/admin/accounts/{id}/assurance",null,token);
    public Task<ApiResult<StaffDateOfBirth>> ProfileDobAsync(Guid id,string purpose,CancellationToken token=default)=>SendAsync<StaffDateOfBirth>(HttpMethod.Post,$"api/admin/accounts/{id}/date-of-birth",new IdentityAccessRequest(purpose),token);
    /// <summary>D473: a member's restricted profile details, opened with a recorded purpose (and a restricted-details-open grant).</summary>
    public Task<ApiResult<StaffRestrictedDetails>> RestrictedDetailsAsync(Guid id,string purpose,CancellationToken token=default)=>SendAsync<StaffRestrictedDetails>(HttpMethod.Post,$"api/admin/accounts/{id}/restricted-details",new RestrictedDetailsRequest(purpose),token);
    public Task<ApiResult<StaffProfilePreview>> ProfilePreviewAsync(Guid id,CancellationToken token=default)=>SendAsync<StaffProfilePreview>(HttpMethod.Get,$"api/admin/accounts/{id}/profile-preview",null,token);
    public Task<ApiResult<List<StaffProfilePhoto>>> ProfilePhotosAsync(Guid id,CancellationToken token=default)=>SendAsync<List<StaffProfilePhoto>>(HttpMethod.Get,$"api/admin/accounts/{id}/profile-photos",null,token);
    public Task<ApiResult<MediaReviewLink>> InspectProfilePhotoAsync(Guid id,Guid photo,string purpose,CancellationToken token=default)=>SendAsync<MediaReviewLink>(HttpMethod.Post,$"api/admin/accounts/{id}/profile-photos/{photo}/view",new MediaViewRequest(purpose),token);
    public Task<ApiResult<StaffActionPage>> AccountHistoryAsync(Guid id,long? before=null,CancellationToken token=default)=>SendAsync<StaffActionPage>(HttpMethod.Get,$"api/admin/accounts/{id}/action-history"+(before is{}cursor?"?before="+cursor:""),null,token);
    public Task<ApiResult<List<DobGrantView>>> DobGrantsAsync(Guid id,CancellationToken token=default)=>SendAsync<List<DobGrantView>>(HttpMethod.Get,$"api/admin/accounts/{id}/dob-correction",null,token);
    public Task<ApiResult<DobGrantView>> GrantDobCorrectionAsync(Guid id,string reason,CancellationToken token=default)=>SendAsync<DobGrantView>(HttpMethod.Post,$"api/admin/accounts/{id}/dob-correction",new DobGrantRequest(reason),token);
    public Task<ApiResult<DobGrantView>> RevokeDobCorrectionAsync(Guid id,Guid grant,CancellationToken token=default)=>SendAsync<DobGrantView>(HttpMethod.Post,$"api/admin/accounts/{id}/dob-correction/{grant}/revoke",new{},token);
    public Task<ApiResult<List<DobHistoryView>>> DobHistoryAsync(Guid id,string purpose,CancellationToken token=default)=>SendAsync<List<DobHistoryView>>(HttpMethod.Post,$"api/admin/accounts/{id}/dob-history",new IdentityAccessRequest(purpose),token);
    /// <summary>Issue 818 (D539): the social link review queue, one link, decisions, appeals and platform restrictions.</summary>
    public Task<ApiResult<List<StaffSocialLinkView>>> SocialLinksAsync(string? view, string? platform = null, string? mode = null, string? q = null, CancellationToken token = default) =>
        SendAsync<List<StaffSocialLinkView>>(HttpMethod.Get, "api/admin/social-links?" + string.Join("&", new[] { ("view", view), ("platform", platform), ("mode", mode), ("q", q) }
            .Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2!))), null, token);
    public Task<ApiResult<List<StaffSocialRestrictionRow>>> SocialRestrictionsAsync(string? platform = null, string? q = null, CancellationToken token = default) =>
        SendAsync<List<StaffSocialRestrictionRow>>(HttpMethod.Get, "api/admin/social-links/restrictions?" + string.Join("&", new[] { ("platform", platform), ("q", q) }
            .Where(p => !string.IsNullOrEmpty(p.Item2)).Select(p => p.Item1 + "=" + Uri.EscapeDataString(p.Item2!))), null, token);
    public Task<ApiResult<StaffSocialLinkDetail>> SocialLinkAsync(Guid id, CancellationToken token = default) =>
        SendAsync<StaffSocialLinkDetail>(HttpMethod.Get, $"api/admin/social-links/{id}", null, token);
    public Task<ApiResult<StaffSocialLinkDetail>> DecideSocialLinkAsync(Guid id, SocialLinkDecisionRequest request, CancellationToken token = default) =>
        SendAsync<StaffSocialLinkDetail>(HttpMethod.Post, $"api/admin/social-links/{id}/decide", request, token);
    public Task<ApiResult<StaffSocialLinkDetail>> DecideSocialLinkAppealAsync(Guid id, SocialLinkAppealDecision request, CancellationToken token = default) =>
        SendAsync<StaffSocialLinkDetail>(HttpMethod.Post, $"api/admin/social-links/{id}/appeal", request, token);
    public Task<ApiResult<SocialPlatformState>> DisableSocialPlatformAsync(Guid account, string platform, SocialPlatformRestrictionRequest request, CancellationToken token = default) =>
        SendAsync<SocialPlatformState>(HttpMethod.Post, $"api/admin/accounts/{account}/social-platforms/{Uri.EscapeDataString(platform)}/disable", request, token);
    public Task<ApiResult<SocialPlatformState>> ReinstateSocialPlatformAsync(Guid account, string platform, string reason, CancellationToken token = default) =>
        SendAsync<SocialPlatformState>(HttpMethod.Post, $"api/admin/accounts/{account}/social-platforms/{Uri.EscapeDataString(platform)}/reinstate", new SocialPlatformReinstateRequest(reason), token);
    private readonly HttpClient http = ApiContractClient.Configure(transport);

    public async Task<ApiResult<BannedIdentifierPage>> RegistryAsync(Guid? caseId = null,bool due = true,Guid? after = null,CancellationToken cancellationToken = default)
    {
        var path = "api/admin/banned-identifiers?due="+(due ? "true" : "false")
            +(caseId is {} review ? "&caseId="+review : "")+(after is {} cursor ? "&after="+cursor : "");
        using var response = await http.GetAsync(path,cancellationToken);
        var items = await ReadAsync<List<BannedIdentifierView>>(response,cancellationToken);
        if (!items.Ok) return new(items.Status,null,items.Code);
        Guid? next = null;
        if (response.Headers.TryGetValues("Swoovr-Next-Cursor",out var values))
        {
            var headers = values.ToArray();
            if (headers.Length != 1 || !Guid.TryParse(headers[0],out var selected)) throw new InvalidOperationException("API returned an invalid registry continuation.");
            next = selected;
        }
        return new(items.Status,new BannedIdentifierPage(items.Value!,next),null);
    }
    public Task<ApiResult<List<BannedIdentifierView>>> RegistryLookupAsync(IdentifierLookup request,CancellationToken cancellationToken = default) =>
        SendAsync<List<BannedIdentifierView>>(HttpMethod.Post,"api/admin/banned-identifiers/lookup",request,cancellationToken);
    public Task<ApiResult<BannedIdentifierDetail>> RegistryEntryAsync(Guid id,CancellationToken cancellationToken = default) =>
        SendAsync<BannedIdentifierDetail>(HttpMethod.Get,$"api/admin/banned-identifiers/{id}",null,cancellationToken);
    public Task<ApiResult<BannedIdentifierView>> RegistryReviewAsync(Guid id,string reason,CancellationToken cancellationToken = default) =>
        SendAsync<BannedIdentifierView>(HttpMethod.Post,$"api/admin/banned-identifiers/{id}/review",new IdentifierReviewRequest(reason),cancellationToken);
    public Task<ApiResult<IdentifierWorkflowResult>> RegistryReleaseAsync(IdentifierReleaseRequest request,CancellationToken cancellationToken = default) =>
        SendAsync<IdentifierWorkflowResult>(HttpMethod.Post,"api/admin/banned-identifiers/release",request,cancellationToken);
    public Task<ApiResult<IdentifierWorkflowResult>> RetireMobileBindingAsync(Guid id,MobileBindingRetirementRequest request,CancellationToken cancellationToken = default) =>
        SendAsync<IdentifierWorkflowResult>(HttpMethod.Post,$"api/admin/banned-identifiers/{id}/retire-mobile",request,cancellationToken);
    public Task<ApiResult<EmailRetirementAvailability>> EmailRetirementAvailabilityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<EmailRetirementAvailability>(HttpMethod.Get,"api/admin/banned-identifiers/email-retirement-availability",null,cancellationToken);
    public Task<ApiResult<EmailBindingRetirementView>> EmailRetirementAsync(Guid id,CancellationToken cancellationToken = default) =>
        RetirementAsync(HttpMethod.Get,$"api/admin/banned-identifiers/{id}/email-retirement",null,cancellationToken);
    public Task<ApiResult<EmailBindingRetirementView>> RetireEmailBindingAsync(Guid id,EmailBindingRetirementRequest request,CancellationToken cancellationToken = default) =>
        RetirementAsync(HttpMethod.Post,$"api/admin/banned-identifiers/{id}/retire-email",request,cancellationToken);
    public Task<ApiResult<EmailBindingRetirementView>> ReviewEmailRetirementAsync(Guid id,EmailBindingRetirementRequest request,CancellationToken cancellationToken = default) =>
        RetirementAsync(HttpMethod.Post,$"api/admin/banned-identifiers/{id}/email-retirement/review",request,cancellationToken);
    private async Task<ApiResult<EmailBindingRetirementView>> RetirementAsync(HttpMethod method,string path,object? body,CancellationToken token)
    {
        var result=await SendAsync<EmailBindingRetirementView>(method,path,body,token);
        if(result.Ok)
        {
            var view=result.Value!;
            if(view.OperationId==Guid.Empty||view.RequestedAt==default||view.UpdatedAt<view.RequestedAt
                ||view.State is not("Pending" or "NeedsReview" or "Completed")||(view.State=="Completed")!=(view.CompletedAt is not null)
                ||view.CompletedAt is{}completed&&completed<view.RequestedAt)
                throw new InvalidOperationException("Invalid retirement metadata.");
        }
        return result;
    }
    public Task<ApiResult<AccountReinstatementPreview>> ReinstatementAsync(Guid id,CancellationToken cancellationToken = default) =>
        SendAsync<AccountReinstatementPreview>(HttpMethod.Get,$"api/admin/accounts/{id}/reinstatement",null,cancellationToken);
    public Task<ApiResult<IdentifierWorkflowResult>> ReinstateAsync(Guid id,AccountReinstatementRequest request,CancellationToken cancellationToken = default) =>
        SendAsync<IdentifierWorkflowResult>(HttpMethod.Post,$"api/admin/accounts/{id}/reinstate",request,cancellationToken);
    public Task<ApiResult<List<CaseSummaryView>>> CasesAsync(string? queue = null, string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<CaseSummaryView>>(HttpMethod.Get, $"api/admin/cases?queue={Uri.EscapeDataString(queue ?? "")}&status={Uri.EscapeDataString(status ?? "")}", null, cancellationToken);
    /// <summary>D489 (#721): the case(s) of the report with this SW- reference, whatever their status.</summary>
    public Task<ApiResult<List<CaseSummaryView>>> CasesByReferenceAsync(string reference, CancellationToken cancellationToken = default) =>
        SendAsync<List<CaseSummaryView>>(HttpMethod.Get, $"api/admin/cases?status=all&q={Uri.EscapeDataString(reference)}", null, cancellationToken);

    public Task<ApiResult<CaseDetailView>> CaseAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<CaseDetailView>(HttpMethod.Get, $"api/admin/cases/{id}", null, cancellationToken);

    public Task<ApiResult<List<ContentRemovalSource>>> ContentSourcesAsync(Guid caseId, CancellationToken cancellationToken = default) =>
        SendAsync<List<ContentRemovalSource>>(HttpMethod.Get, $"api/admin/cases/{caseId}/content-sources", null, cancellationToken);

    public Task<ApiResult<ContentRemovalReceipt>> RemoveContentAsync(Guid caseId, ContentRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<ContentRemovalReceipt>(HttpMethod.Post, $"api/admin/cases/{caseId}/content-removals", request, cancellationToken);

    public Task<ApiResult<ContentRemovalEvidence>> ContentEvidenceAsync(Guid caseId, Guid removalId, CancellationToken cancellationToken = default) =>
        SendAsync<ContentRemovalEvidence>(HttpMethod.Get, $"api/admin/cases/{caseId}/content-removals/{removalId}", null, cancellationToken);

    /// <summary>"review", "acknowledge" or "close".</summary>
    public Task<ApiResult<CaseDetailView>> CaseStepAsync(Guid id, string step, CancellationToken cancellationToken = default) =>
        SendAsync<CaseDetailView>(HttpMethod.Post, $"api/admin/cases/{id}/{Uri.EscapeDataString(step)}", null, cancellationToken);

    public Task<ApiResult<CaseDetailView>> ActAsync(Guid caseId, ModerationActionRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CaseDetailView>(HttpMethod.Post, $"api/admin/cases/{caseId}/actions", request, cancellationToken);

    /// <summary>Q207 (D522): "claim" or "release" a case.</summary>
    public Task<ApiResult<CaseDetailView>> CaseAssignAsync(Guid caseId, string step, CancellationToken cancellationToken = default) =>
        SendAsync<CaseDetailView>(HttpMethod.Post, $"api/admin/cases/{caseId}/{Uri.EscapeDataString(step)}", null, cancellationToken);

    /// <summary>Q207 (D522): "approve" or "reject" a decision proposed on a case about staff.</summary>
    public Task<ApiResult<CaseDetailView>> SignOffAsync(Guid caseId, Guid signOffId, string decision, CancellationToken cancellationToken = default) =>
        SendAsync<CaseDetailView>(HttpMethod.Post, $"api/admin/cases/{caseId}/sign-offs/{signOffId}/{Uri.EscapeDataString(decision)}", null, cancellationToken);

    public Task<ApiResult<AccountAdminSummary>> SanctionAccountAsync(Guid accountId, ModerationActionRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AccountAdminSummary>(HttpMethod.Post, $"api/admin/accounts/{accountId}/sanctions", request, cancellationToken);

    public Task<ApiResult<SanctionView>> LiftAsync(Guid sanctionId, string? reason, CancellationToken cancellationToken = default) =>
        SendAsync<SanctionView>(HttpMethod.Post, $"api/admin/sanctions/{sanctionId}/lift", new LiftRequest(reason), cancellationToken);

    public Task<ApiResult<List<AppealAdminView>>> AppealsAsync(string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<AppealAdminView>>(HttpMethod.Get, $"api/admin/appeals?status={Uri.EscapeDataString(status ?? "")}", null, cancellationToken);

    public Task<ApiResult<AppealView>> DecideAppealAsync(Guid id, string outcome, CancellationToken cancellationToken = default) =>
        SendAsync<AppealView>(HttpMethod.Post, $"api/admin/appeals/{id}/decide", new AppealDecision(outcome), cancellationToken);

    /// <summary>D307 account search: mobile, email or registered name (`%` wildcard).</summary>
    public Task<ApiResult<AccountSearchResult>> SearchAccountsAsync(string query, CancellationToken cancellationToken = default) =>
        SendAsync<AccountSearchResult>(HttpMethod.Get, "api/admin/accounts/search?q=" + Uri.EscapeDataString(query), null, cancellationToken);

    public Task<ApiResult<List<AccountView>>> FindAccountsAsync(string email, CancellationToken cancellationToken = default) =>
        SendAsync<List<AccountView>>(HttpMethod.Get, "api/admin/accounts?email=" + Uri.EscapeDataString(email), null, cancellationToken);

    public Task<ApiResult<AccountAdminSummary>> AccountAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<AccountAdminSummary>(HttpMethod.Get, $"api/admin/accounts/{id}/summary", null, cancellationToken);

    public Task<ApiResult<AdminVerificationView>> VerificationAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<AdminVerificationView>(HttpMethod.Get, $"api/admin/accounts/{id}/verification", null, cancellationToken);

    /// <summary>"allow-again" or "revoke" (D129).</summary>
    public Task<ApiResult<AdminVerificationView>> VerificationActionAsync(Guid id, string action, CancellationToken cancellationToken = default) =>
        SendAsync<AdminVerificationView>(HttpMethod.Post, $"api/admin/accounts/{id}/verification/{Uri.EscapeDataString(action)}", null, cancellationToken);

    public Task<ApiResult<AdminVerificationView>> AgeAssuranceAsync(Guid id, bool needsVerification, CancellationToken cancellationToken = default) =>
        SendAsync<AdminVerificationView>(HttpMethod.Put, $"api/admin/accounts/{id}/age-assurance", new AgeAssuranceRequest(needsVerification), cancellationToken);

    public Task<ApiResult<bool>> AdultOverrideAsync(Guid id, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/adult-override", null, cancellationToken);

    public Task<ApiResult<AccountAdminSummary>> HomeMoveOverrideAsync(Guid id, string reason, CancellationToken cancellationToken = default) =>
        SendAsync<AccountAdminSummary>(HttpMethod.Post, $"api/admin/accounts/{id}/home-move-override", new HomeMoveOverride(reason), cancellationToken);

    public Task<ApiResult<EntitlementView>> GrantAsync(Guid id, EntitlementGrant grant, CancellationToken cancellationToken = default) =>
        SendAsync<EntitlementView>(HttpMethod.Post, $"api/admin/accounts/{id}/entitlements", grant, cancellationToken);

    public Task<ApiResult<EntitlementView>> ChangeGrantAsync(Guid grantId, EntitlementChange change, CancellationToken cancellationToken = default) =>
        SendAsync<EntitlementView>(HttpMethod.Put, $"api/admin/entitlements/{grantId}", change, cancellationToken);

    public Task<ApiResult<EntitlementView>> RevokeGrantAsync(Guid grantId, string? reasonCode = null, CancellationToken cancellationToken = default) =>
        SendAsync<EntitlementView>(HttpMethod.Post, $"api/admin/entitlements/{grantId}/revoke", reasonCode is null ? null : new EntitlementRevoke(reasonCode), cancellationToken);

    public Task<ApiResult<bool>> StaffAffiliationAsync(Guid id, bool active, string? reasonCode = null, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Put, $"api/admin/accounts/{id}/staff-affiliation", new StaffAffiliationRequest(active, reasonCode), cancellationToken);

    // Official bots (Q11, D108, D125) and D483 (#683): Admin → Bots and the account page's Bot section. Admin only; changes need a
    // recent sign-in with MFA, and a conflict of interest refuses them.
    public Task<ApiResult<List<BotProfileView>>> BotsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<BotProfileView>>(HttpMethod.Get, "api/admin/bots", null, cancellationToken);
    public Task<ApiResult<BotProfileView>> CreateBotProfileAsync(BotProfileRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<BotProfileView>(HttpMethod.Post, "api/admin/bots", request, cancellationToken);
    public Task<ApiResult<BotStateView>> BotStateAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotStateView>(HttpMethod.Get, $"api/admin/accounts/{id}/bot", null, cancellationToken);
    public Task<ApiResult<bool>> ClassifyBotAsync(Guid id, bool bot, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Put, $"api/admin/accounts/{id}/bot", new BotClassificationRequest(bot), cancellationToken);
    public Task<ApiResult<BotModesView>> BotModesAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotModesView>(HttpMethod.Get, $"api/admin/accounts/{id}/bot-modes", null, cancellationToken);
    public Task<ApiResult<BotModesView>> SetBotModesAsync(Guid id, IReadOnlyList<string> modes, CancellationToken cancellationToken = default) =>
        SendAsync<BotModesView>(HttpMethod.Put, $"api/admin/accounts/{id}/bot-modes", new BotModesRequest(modes), cancellationToken);
    public Task<ApiResult<BotMarketsView>> BotMarketsAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotMarketsView>(HttpMethod.Get, $"api/admin/accounts/{id}/bot-markets", null, cancellationToken);
    public Task<ApiResult<BotMarketsView>> SetBotMarketsAsync(Guid id, IReadOnlyList<string> markets, CancellationToken cancellationToken = default) =>
        SendAsync<BotMarketsView>(HttpMethod.Put, $"api/admin/accounts/{id}/bot-markets", new BotMarketsRequest(markets), cancellationToken);
    // D494 (issue 735): set or clear (blank) a bot's welcome message.
    public Task<ApiResult<BotWelcomeView>> SetBotWelcomeAsync(Guid id, string? welcome, CancellationToken cancellationToken = default) =>
        SendAsync<BotWelcomeView>(HttpMethod.Put, $"api/admin/accounts/{id}/bot-welcome", new BotWelcomeRequest(welcome), cancellationToken);
    // D510 (#768): Admin → Bot conversations (Support and Admin). The list never carries a question; one handoff is read at a time.
    /// <summary>Issue 839 (D543): "something felt off" answers, waiting or reviewed (no notes).</summary>
    public Task<ApiResult<List<MeetupFeedbackSummary>>> MeetupFeedbackAsync(bool reviewed = false, CancellationToken cancellationToken = default) =>
        SendAsync<List<MeetupFeedbackSummary>>(HttpMethod.Get, "api/admin/meetup-feedback" + (reviewed ? "?status=reviewed" : ""), null, cancellationToken);
    public Task<ApiResult<MeetupFeedbackCounts>> MeetupFeedbackCountsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MeetupFeedbackCounts>(HttpMethod.Get, "api/admin/meetup-feedback/counts", null, cancellationToken);
    /// <summary>Issue 839 (D543): one answer with its note (a sensitive view; needs a recent sign-in).</summary>
    public Task<ApiResult<MeetupFeedbackDetail>> MeetupFeedbackDetailAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<MeetupFeedbackDetail>(HttpMethod.Get, $"api/admin/meetup-feedback/{id}", null, cancellationToken);
    public Task<ApiResult<MeetupFeedbackSummary>> ReviewMeetupFeedbackAsync(Guid id, string outcome, CancellationToken cancellationToken = default) =>
        SendAsync<MeetupFeedbackSummary>(HttpMethod.Post, $"api/admin/meetup-feedback/{id}/review", new MeetupFeedbackReview(outcome), cancellationToken);
    public Task<ApiResult<List<BotHandoffSummary>>> BotHandoffsAsync(string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<BotHandoffSummary>>(HttpMethod.Get, "api/admin/bot-handoffs" + (status is null ? "" : "?status=" + Uri.EscapeDataString(status)), null, cancellationToken);
    public Task<ApiResult<BotHandoffDetail>> BotHandoffAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotHandoffDetail>(HttpMethod.Get, $"api/admin/bot-handoffs/{id}", null, cancellationToken);
    /// <summary>D527 (#860): status, revision and message count only (no text), for the open page's light refresh.</summary>
    public Task<ApiResult<BotHandoffStamp>> BotHandoffStampAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotHandoffStamp>(HttpMethod.Get, $"api/admin/bot-handoffs/{id}/stamp", null, cancellationToken);
    /// <summary>claim, release, resolve or cancel, at the revision the caller saw.</summary>
    public Task<ApiResult<BotHandoffSummary>> BotHandoffActionAsync(Guid id, string action, long expectedRevision, CancellationToken cancellationToken = default) =>
        SendAsync<BotHandoffSummary>(HttpMethod.Post, $"api/admin/bot-handoffs/{id}/{action}", new BotHandoffAction(expectedRevision), cancellationToken);
    // D511 (#769): Admin → Bots → Insights, and a draft step from a resolved handoff. Admin only.
    public Task<ApiResult<BotInsightsView>> BotInsightsAsync(int days, CancellationToken cancellationToken = default) =>
        SendAsync<BotInsightsView>(HttpMethod.Get, $"api/admin/bot-insights?days={days}", null, cancellationToken);
    public Task<ApiResult<BotDraftImprovementView>> BotDraftImprovementAsync(Guid handoffId, CancellationToken cancellationToken = default) =>
        SendAsync<BotDraftImprovementView>(HttpMethod.Post, $"api/admin/bot-handoffs/{handoffId}/draft-improvement", null, cancellationToken);
    public Task<ApiResult<BotHandoffSummary>> BotHandoffReplyAsync(Guid id, string text, long expectedRevision, bool resolve, IReadOnlyList<string>? links = null,
        CancellationToken cancellationToken = default) =>
        SendAsync<BotHandoffSummary>(HttpMethod.Post, $"api/admin/bot-handoffs/{id}/reply", new BotHandoffReply(text, expectedRevision, resolve, links), cancellationToken);
    /// <summary>D555 (#893): the quick links staff may add to a reply on this request (fixed pages, then the member's own support requests).</summary>
    public Task<ApiResult<BotHandoffLinks>> BotHandoffLinksAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotHandoffLinks>(HttpMethod.Get, $"api/admin/bot-handoffs/{id}/links", null, cancellationToken);
    /// <summary>D556 (#893): a short-lived link to a member's photo in this request's thread (a recorded sensitive view).</summary>
    public Task<ApiResult<MediaReviewLink>> BotHandoffPhotoAsync(Guid id, Guid mediaId, CancellationToken cancellationToken = default) =>
        SendAsync<MediaReviewLink>(HttpMethod.Post, $"api/admin/bot-handoffs/{id}/photos/{mediaId}/view", null, cancellationToken);
    // Issue 763 (D505): a bot's profile details and its one photo (Admin → Bots → Profile).
    public Task<ApiResult<BotProfileDetailsView>> BotProfileAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotProfileDetailsView>(HttpMethod.Get, $"api/admin/bots/{id}/profile", null, cancellationToken);
    public Task<ApiResult<BotProfileDetailsView>> SaveBotProfileAsync(Guid id, BotProfileDetailsRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<BotProfileDetailsView>(HttpMethod.Put, $"api/admin/bots/{id}/profile", request, cancellationToken);
    public Task<ApiResult<BotProfileDetailsView>> RemoveBotPhotoAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotProfileDetailsView>(HttpMethod.Delete, $"api/admin/bots/{id}/photo", null, cancellationToken);
    /// <summary>Issue 763: sets or replaces the bot's photo (multipart, the member photo limits). Use an AdminClient that allows long transfers.</summary>
    public async Task<ApiResult<BotProfileDetailsView>> SetBotPhotoAsync(Guid id, byte[] data, string filename, CancellationToken cancellationToken = default)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", string.IsNullOrWhiteSpace(filename) ? "photo" : filename } };
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/admin/bots/{id}/photo") { Content = form };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadAsync<BotProfileDetailsView>(response, cancellationToken);
    }
    /// <summary>The market registry (D125, D146), for choosing a bot's markets. Admin only.</summary>
    public Task<ApiResult<List<MarketAdminView>>> MarketsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<MarketAdminView>>(HttpMethod.Get, "api/admin/markets", null, cancellationToken);

    // D575 (#803): a member's billing, and the Billing role's exact look-up.
    public Task<ApiResult<StaffBillingView>> MemberBillingAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<StaffBillingView>(HttpMethod.Get, $"api/admin/accounts/{id}/billing", null, cancellationToken);
    public Task<ApiResult<StaffBillingFound>> FindBillingAsync(string query, CancellationToken cancellationToken = default) =>
        SendAsync<StaffBillingFound>(HttpMethod.Post, "api/admin/billing/find", new StaffBillingSearch(query), cancellationToken);
    public Task<ApiResult<List<RefundRequestView>>> RefundRequestsAsync(Guid account, CancellationToken cancellationToken = default) =>
        SendAsync<List<RefundRequestView>>(HttpMethod.Get, $"api/admin/billing/refund-requests?account={account}", null, cancellationToken);

    // #190 account detail (D322, D323).
    public Task<ApiResult<AccountPermissionsView>> AccountPermissionsAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<AccountPermissionsView>(HttpMethod.Get, $"api/admin/accounts/{id}/permissions", null, cancellationToken);
    public Task<ApiResult<List<AccountLockView>>> AccountLocksAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<List<AccountLockView>>(HttpMethod.Get, $"api/admin/accounts/{id}/locks", null, cancellationToken);
    public Task<ApiResult<AccountLockView>> LockAccountAsync(Guid id, AccountLockRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AccountLockView>(HttpMethod.Post, $"api/admin/accounts/{id}/locks", request, cancellationToken);
    public Task<ApiResult<AccountLockView>> UnlockAccountAsync(Guid lockId, AccountUnlockRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AccountLockView>(HttpMethod.Post, $"api/admin/account-locks/{lockId}/remove", request, cancellationToken);
    public Task<ApiResult<bool>> SignOutMemberAsync(Guid id, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/sign-out", null, cancellationToken);
    public Task<ApiResult<AccountContactView>> AccountContactAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<AccountContactView>(HttpMethod.Get, $"api/admin/accounts/{id}/contact", null, cancellationToken);
    public Task<ApiResult<VerificationStateView>> VerificationStateAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<VerificationStateView>(HttpMethod.Get, $"api/admin/accounts/{id}/verification-state", null, cancellationToken);
    public Task<ApiResult<bool>> VerificationOverrideAsync(Guid id, VerificationOverrideRequest request, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/verification-override", request, cancellationToken);

    /// <summary>D546 (issue 836): ask a member to verify Photo Verified again (optionally from a case), or withdraw the request.</summary>
    public Task<ApiResult<bool>> RequestPhotoReverificationAsync(Guid id, string reasonCode, Guid? caseId = null, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/photo-reverification", new PhotoReverificationRequestBody(reasonCode, caseId), cancellationToken);
    public Task<ApiResult<bool>> WithdrawPhotoReverificationAsync(Guid id, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/photo-reverification/withdraw", null, cancellationToken);
    /// <summary>D546: appeals of reverification requests waiting for this staff member, and their decision.</summary>
    public Task<ApiResult<List<PhotoReverificationAppealItem>>> PhotoReverificationAppealsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<PhotoReverificationAppealItem>>(HttpMethod.Get, "api/admin/photo-reverification/appeals", null, cancellationToken);
    public Task<ApiResult<bool>> DecidePhotoReverificationAppealAsync(Guid id, string outcome, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/photo-reverification/{id}/appeal-decision", new PhotoReverificationAppealDecision(outcome), cancellationToken);
    /// <summary>D546: send a published profile photo to the photo review queue as outdated or misleading.</summary>
    public Task<ApiResult<bool>> FlagMediaAsync(Guid mediaId, string reason, Guid? caseId = null, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/media/{mediaId}/flag", new MediaFlagRequest(reason, caseId), cancellationToken);

    /// <summary>#665 (D471): grant or remove founding membership with a written reason (Admin only).</summary>
    public Task<ApiResult<bool>> FoundingMemberAsync(Guid id, bool grant, string reason, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/accounts/{id}/founder", new FoundingMemberRequest(grant, reason), cancellationToken);

    public Task<int> StaffLinkAsync(Guid staffId, Guid? memberId, CancellationToken cancellationToken = default) =>
        StatusAsync(HttpMethod.Put, $"api/admin/staff-links/{staffId}", new StaffLinkRequest(memberId), cancellationToken);

    /// <summary>A member's trips as support sees them (D149 rule 7): market, dates and arrival, never the city.</summary>
    public Task<ApiResult<List<TripAdminView>>> TripsAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<List<TripAdminView>>(HttpMethod.Get, $"api/admin/accounts/{id}/trips", null, cancellationToken);

    /// <summary>Support confirms an arrival after a review, with a reason (D149 rule 7).</summary>
    public Task<ApiResult<bool>> ConfirmArrivalAsync(Guid tripId, string reason, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/trips/{tripId}/arrival", new ArrivalReview(reason), cancellationToken);

    /// <summary>D349: Support, Trust &amp; Safety or Admin set (or clear, with null) the Home City check's "Don't suggest before" (audited).</summary>
    public Task<ApiResult<HomeCityCheckAdminView>> SetHomeCityCheckAsync(Guid id, DateOnly? dontSuggestBefore, string? reason, CancellationToken cancellationToken = default) =>
        SendAsync<HomeCityCheckAdminView>(HttpMethod.Put, $"api/admin/accounts/{id}/home-city-check", new HomeCityCheckChange(dontSuggestBefore, reason), cancellationToken);

    /// <summary>D166: open date-of-birth reviews (admins only).</summary>
    /// <summary>#50: the member's own account-standing view, for staff helping them.</summary>
    public Task<ApiResult<AccountStandingView>> StandingAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        SendAsync<AccountStandingView>(HttpMethod.Get, $"api/admin/accounts/{accountId}/standing", null, cancellationToken);

    /// <summary>#50: a member's support reference (SW-XXXXXX) to its report and case.</summary>
    public Task<ApiResult<SupportLookupView>> SupportLookupAsync(string reference, CancellationToken cancellationToken = default) =>
        SendAsync<SupportLookupView>(HttpMethod.Get, $"api/admin/support/{Uri.EscapeDataString(reference)}", null, cancellationToken);

    /// <summary>Issue 455 (D404): the account's open escalation; raising one (Support and above); the admin queue; resolving.</summary>
    public Task<ApiResult<EscalationState>> EscalationAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        SendAsync<EscalationState>(HttpMethod.Get, $"api/admin/accounts/{accountId}/escalation", null, cancellationToken);
    public Task<ApiResult<EscalationView>> EscalateAsync(Guid accountId, string reason, CancellationToken cancellationToken = default) =>
        SendAsync<EscalationView>(HttpMethod.Post, $"api/admin/accounts/{accountId}/escalation", new EscalationRequest(reason), cancellationToken);
    public Task<ApiResult<List<EscalationView>>> EscalationsAsync(bool open = true, CancellationToken cancellationToken = default) =>
        SendAsync<List<EscalationView>>(HttpMethod.Get, open ? "api/admin/escalations" : "api/admin/escalations?open=false", null, cancellationToken);
    public Task<ApiResult<EscalationView>> ResolveEscalationAsync(Guid id, string note, CancellationToken cancellationToken = default) =>
        SendAsync<EscalationView>(HttpMethod.Post, $"api/admin/escalations/{id}/resolve", new EscalationResolution(note), cancellationToken);

    /// <summary>Issue 588 (D446): notifications to every member. Support reads; Admin sends and withdraws.</summary>
    public Task<ApiResult<List<BroadcastView>>> BroadcastsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<BroadcastView>>(HttpMethod.Get, "api/admin/broadcasts", null, cancellationToken);
    public Task<ApiResult<BroadcastView>> SendBroadcastAsync(BroadcastRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<BroadcastView>(HttpMethod.Post, "api/admin/broadcasts", request, cancellationToken);
    public Task<ApiResult<BroadcastView>> WithdrawBroadcastAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BroadcastView>(HttpMethod.Post, $"api/admin/broadcasts/{id}/withdraw", null, cancellationToken);

    /// <summary>Issue 588 (D445): site banners. Support reads; Admin creates, edits and switches them on or off.</summary>
    public Task<ApiResult<List<SiteBannerView>>> SiteBannersAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<SiteBannerView>>(HttpMethod.Get, "api/admin/site-banners", null, cancellationToken);
    public Task<ApiResult<SiteBannerView>> CreateSiteBannerAsync(SiteBannerRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SiteBannerView>(HttpMethod.Post, "api/admin/site-banners", request, cancellationToken);
    public Task<ApiResult<SiteBannerView>> UpdateSiteBannerAsync(Guid id, SiteBannerRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SiteBannerView>(HttpMethod.Put, $"api/admin/site-banners/{id}", request, cancellationToken);
    // D491 (issue 712): Swoovr places for meet-ups (Admin › Places).
    // D529 (issue 824): kind filter, the Needs attention view and pages (offset, limit).
    // D531 (issue 826): the ownership filter (claimed, unclaimed, pending).
    public Task<ApiResult<List<SwoovrPlaceAdminView>>> SwoovrPlacesAsync(string? query, string? status, string? kind = null, string? view = null, int offset = 0, int? limit = null,
        CancellationToken cancellationToken = default, string? ownership = null) =>
        SendAsync<List<SwoovrPlaceAdminView>>(HttpMethod.Get, "api/admin/swoovr-places?q=" + Uri.EscapeDataString(query ?? "") + "&status=" + Uri.EscapeDataString(status ?? "")
            + "&kind=" + Uri.EscapeDataString(kind ?? "") + "&view=" + Uri.EscapeDataString(view ?? "") + "&offset=" + offset + (limit is { } l ? "&limit=" + l : "")
            + (string.IsNullOrEmpty(ownership) ? "" : "&ownership=" + Uri.EscapeDataString(ownership)), null, cancellationToken);
    /// <summary>D531: a place's owner and claims (Support reads; Admin also sees who decided and the reference).</summary>
    public Task<ApiResult<SwoovrPlaceOwnership>> SwoovrPlaceOwnershipAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceOwnership>(HttpMethod.Get, $"api/admin/swoovr-places/{id}/ownership", null, cancellationToken);
    /// <summary>D531: Admin assigns or transfers ownership (MFA elevation).</summary>
    public Task<ApiResult<SwoovrPlaceOwnership>> SetSwoovrPlaceOwnerAsync(Guid id, SwoovrPlaceOwnerRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceOwnership>(HttpMethod.Put, $"api/admin/swoovr-places/{id}/owner", request, cancellationToken);
    /// <summary>D531: Admin ends ownership (MFA elevation).</summary>
    public Task<ApiResult<SwoovrPlaceOwnership>> RevokeSwoovrPlaceOwnerAsync(Guid id, Guid expectedOwnerId, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceOwnership>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/owner/revoke", new SwoovrPlaceOwnerRevokeRequest(expectedOwnerId), cancellationToken);
    /// <summary>D531: organisations that can own places, for the ownership form.</summary>
    public Task<ApiResult<List<VenueOrganisationView>>> VenueOrganisationsAsync(string? query = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<VenueOrganisationView>>(HttpMethod.Get, "api/admin/venue-organisations?q=" + Uri.EscapeDataString(query ?? ""), null, cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> SwoovrPlaceAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Get, $"api/admin/swoovr-places/{id}", null, cancellationToken);
    public Task<ApiResult<GooglePlaceAvailability>> GooglePlaceAvailabilityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<GooglePlaceAvailability>(HttpMethod.Get, "api/admin/swoovr-places/google-preview", null, cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> AddSwoovrPlaceAsync(SwoovrPlaceRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Post, "api/admin/swoovr-places", request, cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> UpdateSwoovrPlaceAsync(Guid id, SwoovrPlaceRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Put, $"api/admin/swoovr-places/{id}", request, cancellationToken);
    /// <summary>D523 (issue 821): a transient Google Maps preview (Support or Admin). Saves nothing.</summary>
    public Task<ApiResult<GooglePlacePreview>> PreviewGooglePlaceAsync(string url, CancellationToken cancellationToken = default) =>
        SendAsync<GooglePlacePreview>(HttpMethod.Post, "api/admin/swoovr-places/google-preview", new GooglePlacePreviewRequest(url), cancellationToken);
    // D530 (issue 825): provider linkage and the manual re-run check.
    public Task<ApiResult<SwoovrPlaceCheck>> CheckSwoovrPlaceAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceCheck>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/check", null, cancellationToken);
    public Task<ApiResult<SwoovrPlaceCheckApplied>> ApplySwoovrPlaceCheckAsync(Guid id, SwoovrPlaceCheckApply request, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceCheckApplied>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/check/apply", request, cancellationToken);
    public Task<ApiResult<SwoovrPlaceLinkReview>> ReviewSwoovrPlaceLinkAsync(Guid id, string url, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceLinkReview>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/link/review", new GooglePlacePreviewRequest(url), cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> LinkSwoovrPlaceAsync(Guid id, SwoovrPlaceLinkRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/link", request, cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> UnlinkSwoovrPlaceAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/unlink", null, cancellationToken);
    public Task<ApiResult<SwoovrPlaceAdminView>> RetireSwoovrPlaceAsync(Guid id, bool retire, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceAdminView>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/{(retire ? "retire" : "restore")}", null, cancellationToken);
    // D532 (issue 828): a place's cover photo (Support and Admin).
    public Task<ApiResult<SwoovrPlaceCoverView>> PlaceCoverAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceCoverView>(HttpMethod.Get, $"api/admin/swoovr-places/{id}/cover", null, cancellationToken);
    public Task<ApiResult<SwoovrPlaceCoverView>> RemovePlaceCoverAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceCoverView>(HttpMethod.Delete, $"api/admin/swoovr-places/{id}/cover", null, cancellationToken);
    /// <summary>D532: imports a previewed Google photo (server-side fetch, then the media pipeline). Use a client that allows long transfers.</summary>
    public Task<ApiResult<SwoovrPlaceCoverView>> ImportGooglePlaceCoverAsync(Guid id, string token, string? altText, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceCoverView>(HttpMethod.Post, $"api/admin/swoovr-places/{id}/cover/google", new GooglePlacePhotoImport(token, altText), cancellationToken);
    /// <summary>D532: an authorised staff upload (multipart: file, alt, credit). Use a client that allows long transfers.</summary>
    public async Task<ApiResult<SwoovrPlaceCoverView>> SetPlaceCoverAsync(Guid id, byte[] data, string filename, string? altText, string? credit, CancellationToken cancellationToken = default)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var form = new MultipartFormDataContent { { content, "file", string.IsNullOrWhiteSpace(filename) ? "photo" : filename } };
        if (!string.IsNullOrWhiteSpace(altText)) form.Add(new StringContent(altText), "alt");
        if (!string.IsNullOrWhiteSpace(credit)) form.Add(new StringContent(credit), "credit");
        using var request = new HttpRequestMessage(HttpMethod.Put, $"api/admin/swoovr-places/{id}/cover") { Content = form };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadAsync<SwoovrPlaceCoverView>(response, cancellationToken);
    }
    /// <summary>D532: a previewed Google photo's bytes and type (thumb or large), or null with the API's status. Never cached.</summary>
    public async Task<(int Status, byte[]? Body, string? ContentType)> GooglePlacePhotoAsync(string token, string size, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"api/admin/swoovr-places/google-photos/{Uri.EscapeDataString(token)}?size={Uri.EscapeDataString(size)}", cancellationToken);
        return response.IsSuccessStatusCode
            ? ((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken), response.Content.Headers.ContentType?.MediaType)
            : ((int)response.StatusCode, null, null);
    }
    public Task<ApiResult<SiteBannerView>> SwitchSiteBannerAsync(Guid id, bool on, CancellationToken cancellationToken = default) =>
        SendAsync<SiteBannerView>(HttpMethod.Post, $"api/admin/site-banners/{id}/{(on ? "enable" : "disable")}", null, cancellationToken);

    /// <summary>Issue 456 (D403): the member's Didit decision, read live with a recorded purpose (Admin with didit-decision-open access).</summary>
    public Task<ApiResult<StaffDiditDecision>> DiditDecisionAsync(Guid accountId, string? purpose, Guid? reviewId = null, string? reason = null, CancellationToken cancellationToken = default,
        Guid? nameReviewId = null) =>
        SendAsync<StaffDiditDecision>(HttpMethod.Post, $"api/admin/accounts/{accountId}/didit-decision", new DiditDecisionRequest(purpose, reviewId, reason, nameReviewId), cancellationToken);

    /// <summary>Issue 488 (D413): the member's ID document for an open date of birth review (Admin with id-image-open access).</summary>
    public Task<ApiResult<StaffIdImages>> IdImagesAsync(Guid accountId, Guid reviewId, string? reason, string? detail, CancellationToken cancellationToken = default) =>
        SendAsync<StaffIdImages>(HttpMethod.Post, $"api/admin/accounts/{accountId}/id-image", new IdImageRequest(detail, reviewId, reason), cancellationToken);

    public Task<ApiResult<List<DobReviewView>>> DobReviewsAsync(CancellationToken cancellationToken = default) => DobReviewsAsync(true, cancellationToken);

    /// <summary>open=false also returns resolved reviews (newest 200 overall).</summary>
    public Task<ApiResult<List<DobReviewView>>> DobReviewsAsync(bool open, CancellationToken cancellationToken = default) =>
        SendAsync<List<DobReviewView>>(HttpMethod.Get, open ? "api/admin/dob-reviews" : "api/admin/dob-reviews?open=false", null, cancellationToken);

    /// <summary>Q125 A (D317): registered name changes by ID-verified members (open queue, or recent history).</summary>
    public Task<ApiResult<List<NameReviewView>>> NameReviewsAsync(bool open = true, CancellationToken cancellationToken = default) =>
        SendAsync<List<NameReviewView>>(HttpMethod.Get, open ? "api/admin/name-reviews" : "api/admin/name-reviews?open=false", null, cancellationToken);
    /// <summary>Issue 689: members whose name differs from their approved ID and who haven't acted on it yet (Admin).</summary>
    public Task<ApiResult<List<NameCorrectionWaitingView>>> NameCorrectionsWaitingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<NameCorrectionWaitingView>>(HttpMethod.Get, "api/admin/name-reviews/waiting-for-member", null, cancellationToken);
    public Task<ApiResult<NameReviewView>> ResolveNameReviewAsync(Guid id, string outcome, string reason, CancellationToken cancellationToken = default) =>
        SendAsync<NameReviewView>(HttpMethod.Post, $"api/admin/name-reviews/{id}/resolve", new NameReviewDecision(outcome, reason), cancellationToken);
    public Task<ApiResult<DobReviewView>> ResolveDobReviewAsync(Guid id, string outcome, string reason, DateTimeOffset? changedAt = null, CancellationToken cancellationToken = default) =>
        SendAsync<DobReviewView>(HttpMethod.Post, $"api/admin/dob-reviews/{id}/resolve", new DobReviewDecision(outcome, reason, changedAt), cancellationToken);

    /// <summary>D191: opens one verified identity record (`legal` only) with a recorded purpose.</summary>
    public Task<ApiResult<VerifiedIdentityView>> IdentityAsync(Guid accountId, string? purpose, CancellationToken cancellationToken = default) =>
        SendAsync<VerifiedIdentityView>(HttpMethod.Post, $"api/admin/accounts/{accountId}/identity", new IdentityAccessRequest(purpose), cancellationToken);

    /// <summary>D187, #87: who held a number or address and when (admins only), never the values.</summary>
    public Task<ApiResult<ContactHistoryResult>> ContactHistoryAsync(string type, string value, CancellationToken cancellationToken = default) =>
        SendAsync<ContactHistoryResult>(HttpMethod.Get, $"api/admin/contact-history?type={Uri.EscapeDataString(type)}&value={Uri.EscapeDataString(value)}", null, cancellationToken);

    // Legal holds and evidence (D189): `legal` only, except the overview and an admin's provisional hold from a case.
    public Task<ApiResult<HoldOverview>> HoldOverviewAsync(CancellationToken cancellationToken = default) =>
        SendAsync<HoldOverview>(HttpMethod.Get, "api/admin/holds/overview", null, cancellationToken);

    public Task<ApiResult<List<LegalHoldSummary>>> HoldsAsync(string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<LegalHoldSummary>>(HttpMethod.Get, "api/admin/holds?status=" + Uri.EscapeDataString(status ?? ""), null, cancellationToken);

    public Task<ApiResult<LegalHoldSummary>> PlaceHoldAsync(NewLegalHold hold, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldSummary>(HttpMethod.Post, "api/admin/holds", hold, cancellationToken);

    public Task<ApiResult<LegalHoldDetail>> HoldAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Get, $"api/admin/holds/{id}", null, cancellationToken);

    /// <summary>"confirm" or "capture".</summary>
    public Task<ApiResult<LegalHoldDetail>> HoldStepAsync(Guid id, string step, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Post, $"api/admin/holds/{id}/{Uri.EscapeDataString(step)}", null, cancellationToken);

    public Task<ApiResult<LegalHoldDetail>> RetentionDispositionAsync(Guid id, string? reason, bool confirmed, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Post, $"api/admin/holds/{id}/retention-disposition", new HoldRetentionDispositionRequest(reason, confirmed), cancellationToken);

    public Task<ApiResult<MediaReviewLink>> PreservedPhotoAsync(Guid hold, Guid media, string? purpose, CancellationToken cancellationToken = default) =>
        SendAsync<MediaReviewLink>(HttpMethod.Post, $"api/admin/holds/{hold}/media/{media}/link", new MediaViewRequest(purpose), cancellationToken);

    public Task<ApiResult<LegalHoldDetail>> ReviewHoldAsync(Guid id, DateTimeOffset? due, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Post, $"api/admin/holds/{id}/review", new HoldReviewRequest(due), cancellationToken);

    public Task<ApiResult<LegalHoldDetail>> ReleaseHoldAsync(Guid id, string? reason, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Post, $"api/admin/holds/{id}/release", new HoldReleaseRequest(reason), cancellationToken);

    public Task<ApiResult<EvidenceExportLink>> CreateExportAsync(Guid id, EvidenceExportRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<EvidenceExportLink>(HttpMethod.Post, $"api/admin/holds/{id}/exports", request, cancellationToken);

    public Task<ApiResult<List<DisclosureView>>> DisclosuresAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<DisclosureView>>(HttpMethod.Get, "api/admin/disclosures", null, cancellationToken);

    public Task<ApiResult<LegalHoldDetail>> ReleaseHoldAsync(Guid id, string? reason, bool overlapsChecked, CancellationToken cancellationToken = default) =>
        SendAsync<LegalHoldDetail>(HttpMethod.Post, $"api/admin/holds/{id}/release", new HoldReleaseRequest(reason, overlapsChecked), cancellationToken);

    // #88: staff access controls.
    public Task<ApiResult<List<AccessGrantView>>> GrantsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<AccessGrantView>>(HttpMethod.Get, "api/admin/access/grants", null, cancellationToken);

    public Task<ApiResult<AccessGrantView>> RequestGrantAsync(AccessGrantRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<AccessGrantView>(HttpMethod.Post, "api/admin/access/grants", request, cancellationToken);

    /// <summary>step: renew or revoke.</summary>
    public Task<ApiResult<AccessGrantView>> GrantStepAsync(Guid id, string step, CancellationToken cancellationToken = default) =>
        SendAsync<AccessGrantView>(HttpMethod.Post, $"api/admin/access/grants/{id}/{Uri.EscapeDataString(step)}", null, cancellationToken);

    public Task<ApiResult<SensitiveAccessLogView>> SensitiveLogAsync(CancellationToken cancellationToken = default) =>
        SendAsync<SensitiveAccessLogView>(HttpMethod.Get, "api/admin/access/log?limit=200", null, cancellationToken);

    public Task<ApiResult<List<StaffExclusionView>>> ExclusionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<StaffExclusionView>>(HttpMethod.Get, "api/admin/access/exclusions", null, cancellationToken);

    public Task<int> ExcludeAsync(StaffExclusionRequest request, CancellationToken cancellationToken = default) =>
        StatusAsync(HttpMethod.Post, "api/admin/access/exclusions", request, cancellationToken);

    public Task<ApiResult<List<ExportApprovalView>>> ApprovalsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<ExportApprovalView>>(HttpMethod.Get, "api/admin/access/approvals", null, cancellationToken);

    public Task<ApiResult<ExportApprovalView>> ApproveExportAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<ExportApprovalView>(HttpMethod.Post, $"api/admin/access/approvals/{id}/approve", null, cancellationToken);

    public Task<ApiResult<StaffRevokeResult>> RevokeStaffAsync(Guid id, string? reason, CancellationToken cancellationToken = default) =>
        SendAsync<StaffRevokeResult>(HttpMethod.Post, $"api/admin/staff/{id}/revoke", new StaffRevokeRequest(reason), cancellationToken);

    /// <summary>#91: the subject's profile as visible when the case's first report was made.</summary>
    public Task<ApiResult<ProfileAtReport>> ProfileAtReportAsync(Guid caseId, CancellationToken cancellationToken = default) =>
        SendAsync<ProfileAtReport>(HttpMethod.Get, $"api/admin/cases/{caseId}/profile-at-report", null, cancellationToken);

    // #89: security incidents.
    public Task<ApiResult<List<SecurityIncidentView>>> IncidentsAsync(string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<SecurityIncidentView>>(HttpMethod.Get, "api/admin/security/incidents?status=" + Uri.EscapeDataString(status ?? ""), null, cancellationToken);

    public Task<ApiResult<SecurityIncidentView>> OpenIncidentAsync(NewSecurityIncident request, CancellationToken cancellationToken = default) =>
        SendAsync<SecurityIncidentView>(HttpMethod.Post, "api/admin/security/incidents", request, cancellationToken);

    public Task<ApiResult<SecurityIncidentView>> AssessIncidentAsync(Guid id, IncidentAssessment request, CancellationToken cancellationToken = default) =>
        SendAsync<SecurityIncidentView>(HttpMethod.Post, $"api/admin/security/incidents/{id}/assess", request, cancellationToken);

    /// <summary>step: contain or close.</summary>
    public Task<ApiResult<SecurityIncidentView>> IncidentStepAsync(Guid id, string step, CancellationToken cancellationToken = default) =>
        SendAsync<SecurityIncidentView>(HttpMethod.Post, $"api/admin/security/incidents/{id}/{Uri.EscapeDataString(step)}", null, cancellationToken);

    // D195: law-enforcement case management (`legal` only).
    private const string Le = "api/admin/law-enforcement";

    public Task<ApiResult<LeOverview>> LeOverviewAsync(CancellationToken cancellationToken = default) =>
        SendAsync<LeOverview>(HttpMethod.Get, Le + "/overview", null, cancellationToken);

    public Task<ApiResult<List<LeCaseSummary>>> LeCasesAsync(string? status = null, CancellationToken cancellationToken = default) =>
        SendAsync<List<LeCaseSummary>>(HttpMethod.Get, Le + "/cases?status=" + Uri.EscapeDataString(status ?? ""), null, cancellationToken);

    public Task<ApiResult<LeCaseDetail>> OpenLeCaseAsync(NewLeCase request, CancellationToken cancellationToken = default) =>
        SendAsync<LeCaseDetail>(HttpMethod.Post, Le + "/cases", request, cancellationToken);

    public Task<ApiResult<LeCaseDetail>> LeCaseAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<LeCaseDetail>(HttpMethod.Get, $"{Le}/cases/{id}", null, cancellationToken);

    /// <summary>One step on a case: verify, assessment, app65, flags (PUT), responses, requests, people, owner, notifications, transfers, close.</summary>
    public Task<ApiResult<LeCaseDetail>> LeStepAsync(Guid id, string step, object body, CancellationToken cancellationToken = default) =>
        SendAsync<LeCaseDetail>(step == "flags" ? HttpMethod.Put : HttpMethod.Post, $"{Le}/cases/{id}/{step}", body, cancellationToken);

    public Task<ApiResult<TransparencyReport>> TransparencyAsync(int year, CancellationToken cancellationToken = default) =>
        SendAsync<TransparencyReport>(HttpMethod.Get, $"{Le}/transparency?year={year}", null, cancellationToken);

    /// <summary>The quarterly audit export (JSON bytes, no case content), or null with the API's status.</summary>
    public async Task<(int Status, byte[]? Body)> LeAuditExportAsync(string quarter, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync($"{Le}/audit-export?quarter=" + Uri.EscapeDataString(quarter), cancellationToken);
        return ((int)response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken) : null);
    }

    /// <summary>#103: Safety &amp; Support packs (admins only).</summary>
    public Task<ApiResult<List<SafetyCountryAdminView>>> SafetyCountriesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<SafetyCountryAdminView>>(HttpMethod.Get, "api/admin/safety/countries", null, cancellationToken);

    public Task<ApiResult<SafetyCountryAdminView>> SaveSafetyCountryAsync(string code, SafetyCountryUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<SafetyCountryAdminView>(HttpMethod.Put, $"api/admin/safety/countries/{Uri.EscapeDataString(code)}", update, cancellationToken);

    public Task<ApiResult<List<SafetyResourceAdminView>>> SafetyResourcesAsync(string code, CancellationToken cancellationToken = default) =>
        SendAsync<List<SafetyResourceAdminView>>(HttpMethod.Get, $"api/admin/safety/countries/{Uri.EscapeDataString(code)}/resources", null, cancellationToken);

    public Task<ApiResult<SafetyResourceAdminView>> SaveSafetyResourceAsync(Guid? id, SafetyResourceEdit edit, CancellationToken cancellationToken = default) =>
        SendAsync<SafetyResourceAdminView>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/admin/safety/resources" : $"api/admin/safety/resources/{id}", edit, cancellationToken);

    public Task<ApiResult<List<SafetyRevisionView>>> SafetyRevisionsAsync(string? country, CancellationToken cancellationToken = default) =>
        SendAsync<List<SafetyRevisionView>>(HttpMethod.Get, "api/admin/safety/revisions?country=" + Uri.EscapeDataString(country ?? ""), null, cancellationToken);

    /// <summary>D203: uncertain photos waiting for review (admins only).</summary>
    public Task<ApiResult<MediaReviewQueue>> MediaReviewPageAsync(int page, string? kind = null, string? reason = null, CancellationToken token = default) =>
        SendAsync<MediaReviewQueue>(HttpMethod.Get, $"api/admin/media/review?page={page}" + (kind is null ? "" : "&kind=" + Uri.EscapeDataString(kind)) + (reason is null ? "" : "&reason=" + Uri.EscapeDataString(reason)), null, token);
    public Task<ApiResult<bool>> AcknowledgePhotoSafetyAsync(string version, bool confirmed, CancellationToken token = default) => ActionAsync(HttpMethod.Post, "api/admin/media/safety-ack", new MediaSafetyAck(version, confirmed), token);
    /// <summary>Image processing health for the Overview (Support and Admin): service status and waiting photos, counts only.</summary>
    public Task<ApiResult<ImageProcessingStatus>> ImageProcessingStatusAsync(CancellationToken token = default) => SendAsync<ImageProcessingStatus>(HttpMethod.Get, "api/admin/media/processing", null, token);
    public Task<ApiResult<PhotoWorkload>> PhotoWorkloadAsync(CancellationToken token = default) => SendAsync<PhotoWorkload>(HttpMethod.Get, "api/admin/media/workload", null, token);
    public Task<ApiResult<PhotoDecisionPage>> PhotoHistoryAsync(int page = 1, string? decision = null, CancellationToken token = default) => SendAsync<PhotoDecisionPage>(HttpMethod.Get, $"api/admin/media/history?page={page}" + (decision is null ? "" : "&decision=" + Uri.EscapeDataString(decision)), null, token);
    public Task<ApiResult<PhotoAppealPage>> PhotoAppealsAsync(int page = 1, CancellationToken token = default) => SendAsync<PhotoAppealPage>(HttpMethod.Get, $"api/admin/media/appeals?page={page}", null, token);
    public Task<int> ResolvePhotoAppealAsync(Guid id, PhotoAppealResolution request, CancellationToken token = default) => StatusAsync(HttpMethod.Post, $"api/admin/media/appeals/{id}/resolve", request, token);
    public Task<int> ReconsiderPhotoAsync(Guid id, string reason, CancellationToken token = default) => StatusAsync(HttpMethod.Post, $"api/admin/media/{id}/reconsider", new PhotoAppealResolution("approve", reason), token);
    public Task<ApiResult<MediaReviewLink>> ViewRejectedPhotoAsync(Guid id, string purpose, CancellationToken token = default) => SendAsync<MediaReviewLink>(HttpMethod.Post, $"api/admin/media/{id}/appeal-view", new MediaViewRequest(purpose), token);

    /// <summary>D452 (#530): Photo Verified requests waiting for a person (Support and Admin), and the decision.</summary>
    public Task<ApiResult<List<PhotoIdentifiedItem>>> PhotoIdentifiedAsync(CancellationToken token = default) =>
        SendAsync<List<PhotoIdentifiedItem>>(HttpMethod.Get, "api/admin/photo-verification", null, token);
    public Task<ApiResult<PhotoVerifiedSummary>> PhotoVerifiedSummaryAsync(CancellationToken token = default) =>
        SendAsync<PhotoVerifiedSummary>(HttpMethod.Get, "api/admin/photo-verification/summary", null, token);
    public Task<ApiResult<bool>> DecidePhotoIdentifiedAsync(Guid id, string decision, string? reason, CancellationToken token = default) =>
        ActionAsync(HttpMethod.Post, $"api/admin/photo-verification/{id}/decision", new PhotoIdentifiedDecision(decision, reason), token);

    public Task<ApiResult<MediaReviewQueue>> MediaReviewAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MediaReviewQueue>(HttpMethod.Get, "api/admin/media/review", null, cancellationToken);

    /// <summary>A short-lived review link, recorded with the purpose in the sensitive-access log.</summary>
    /// <summary>#41: a chat photo named in a case's evidence, with a recorded purpose (admins only).</summary>
    public Task<ApiResult<MediaReviewLink>> CaseMediaAsync(Guid id, Guid caseId, string? purpose, CancellationToken cancellationToken = default) =>
        SendAsync<MediaReviewLink>(HttpMethod.Post, $"api/admin/media/{id}/case-view", new MediaCaseViewRequest(caseId, purpose), cancellationToken);

    public Task<ApiResult<MediaReviewLink>> ViewMediaAsync(Guid id, string? purpose, CancellationToken cancellationToken = default) =>
        SendAsync<MediaReviewLink>(HttpMethod.Post, $"api/admin/media/{id}/view", new MediaViewRequest(purpose), cancellationToken);

    /// <summary>approve, reject or escalate; the status code only.</summary>
    public Task<int> DecideMediaAsync(Guid id, string decision, string? reason, CancellationToken cancellationToken = default) =>
        StatusAsync(HttpMethod.Post, $"api/admin/media/{id}/decision", new MediaDecision(decision, reason), cancellationToken);

    public Task<ApiResult<MediaDecisionResult>> DecideMediaAsync(Guid id,MediaDecision request,CancellationToken token=default) =>
        SendAsync<MediaDecisionResult>(HttpMethod.Post,$"api/admin/media/{id}/decision",request,token);

    /// <summary>D525: the media behind a review link with the type the API served (image/jpeg, or audio/mp4 for a voice clip), or null.</summary>
    public async Task<(byte[] Data, string ContentType)?> MediaFileAsync(string link, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(link, cancellationToken);
        if (!response.IsSuccessStatusCode) return null;
        var type = response.Content.Headers.ContentType?.MediaType == "audio/mp4" ? "audio/mp4" : "image/jpeg";
        return (await response.Content.ReadAsByteArrayAsync(cancellationToken), type);
    }

    /// <summary>The image behind a review link, or null.</summary>
    public async Task<byte[]?> MediaAsync(string link, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync(link, cancellationToken);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken) : null;
    }

    /// <summary>The one-time evidence package (JSON bytes), or null with the API's status.</summary>
    public async Task<(int Status, byte[]? Body)> DownloadExportAsync(string token, CancellationToken cancellationToken = default)
    {
        using var response = await http.GetAsync("api/admin/evidence-exports/" + Uri.EscapeDataString(token), cancellationToken);
        return ((int)response.StatusCode, response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(cancellationToken) : null);
    }

    public Task<ApiResult<List<TextHarmCandidateSummary>>> TextHarmCandidatesAsync(Guid caseId,CancellationToken token=default)=>SendAsync<List<TextHarmCandidateSummary>>(HttpMethod.Get,$"api/admin/cases/{caseId}/text-candidates",null,token);
    public Task<ApiResult<TextHarmCandidateEvidence>> TextHarmEvidenceAsync(Guid caseId,Guid reviewId,CancellationToken token=default)=>SendAsync<TextHarmCandidateEvidence>(HttpMethod.Get,$"api/admin/cases/{caseId}/text-candidates/{reviewId}",null,token);
    public Task<ApiResult<TextHarmCandidateReviewReceipt>> ReviewTextHarmAsync(Guid caseId,Guid reviewId,TextHarmCandidateReviewRequest request,CancellationToken token=default)=>SendAsync<TextHarmCandidateReviewReceipt>(HttpMethod.Post,$"api/admin/cases/{caseId}/text-candidates/{reviewId}",request,token);

    public Task<ApiResult<RegistrationAvailabilityView>> RegistrationAvailabilityAsync(CancellationToken token=default)=>SendAsync<RegistrationAvailabilityView>(HttpMethod.Get,"api/admin/registration",null,token);
    public Task<ApiResult<RegistrationAvailabilityView>> UpdateRegistrationAvailabilityAsync(RegistrationAvailabilityUpdate update,CancellationToken token=default)=>SendAsync<RegistrationAvailabilityView>(HttpMethod.Put,"api/admin/registration",update,token);

    public Task<ApiResult<List<BetaEnrolmentView>>> BetaEnrolmentsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<BetaEnrolmentView>>(HttpMethod.Get, "api/admin/beta", null, cancellationToken);

    public Task<ApiResult<BetaEnrolmentPage>> SearchBetaEnrolmentsAsync(string? query,string? state,string? sort,DateOnly? from,DateOnly? to,int page,int size,CancellationToken token=default)
    {
        var parameters=new Dictionary<string,string?>{{"q",query},{"state",state},{"sort",sort},{"from",from?.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)},{"to",to?.ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture)},{"page",page.ToString(System.Globalization.CultureInfo.InvariantCulture)},{"size",size.ToString(System.Globalization.CultureInfo.InvariantCulture)}};
        var search=string.Join("&",parameters.Where(p=>!string.IsNullOrEmpty(p.Value)).Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value!)));
        return SendAsync<BetaEnrolmentPage>(HttpMethod.Get,"api/admin/beta/search?"+search,null,token);
    }

    public Task<ApiResult<BetaEnrolmentView>> AddBetaEnrolmentAsync(string email, CancellationToken cancellationToken = default) =>
        SendAsync<BetaEnrolmentView>(HttpMethod.Post, "api/admin/beta", new BetaEnrolmentRequest(email), cancellationToken);

    public Task<int> RevokeBetaEnrolmentAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(HttpMethod.Delete, $"api/admin/beta/{id}", null, cancellationToken);
    public Task<ApiResult<BetaEnrolmentView>> SendBetaInvitationAsync(Guid id,CancellationToken token=default)=>SendAsync<BetaEnrolmentView>(HttpMethod.Post,$"api/admin/beta/{id}/invitation",new BetaInvitationRequest(true),token);
    public Task<ApiResult<BetaEnrolmentView>> RecordIosDistributionAsync(Guid id,IosDistributionUpdate update,CancellationToken token=default)=>SendAsync<BetaEnrolmentView>(HttpMethod.Put,$"api/admin/beta/{id}/ios-distribution",update,token);
    public Task<ApiResult<BetaScorecardResult>> BetaScorecardAsync(int weeksAgo=1,CancellationToken token=default)=>SendAsync<BetaScorecardResult>(HttpMethod.Get,$"api/admin/beta-scorecard?weeksAgo={weeksAgo}",null,token);
    public Task<ApiResult<ModerationTransparencyExport>> ModerationReportAsync(int year,CancellationToken token=default)=>SendAsync<ModerationTransparencyExport>(HttpMethod.Get,$"api/admin/moderation-transparency/{year}",null,token);
    public Task<ApiResult<int>> SaveModerationReportAsync(int year,CancellationToken token=default)=>SendAsync<int>(HttpMethod.Post,$"api/admin/moderation-transparency/{year}/revisions",null,token);
    public async Task<(int Status,byte[]? Body)> ModerationReportExportAsync(int year,CancellationToken token=default)
    {
        using var response=await http.GetAsync($"api/admin/moderation-transparency/{year}/export",token);
        return ((int)response.StatusCode,response.IsSuccessStatusCode?await response.Content.ReadAsByteArrayAsync(token):null);
    }

    // D509 (issue 767): Admin → Bots → Conversation flows. Admin only; changes need a recent sign-in with MFA.
    public Task<ApiResult<BotFlowListView>> BotFlowsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowListView>(HttpMethod.Get, "api/admin/bot-flows", null, cancellationToken);
    public Task<ApiResult<BotFlowDetailView>> BotFlowAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowDetailView>(HttpMethod.Get, $"api/admin/bot-flows/{id}", null, cancellationToken);
    public Task<ApiResult<BotFlowVersionView>> BotFlowVersionAsync(Guid id, Guid versionId, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowVersionView>(HttpMethod.Get, $"api/admin/bot-flows/{id}/versions/{versionId}", null, cancellationToken);
    public Task<ApiResult<BotFlowVersionView>> CreateBotFlowAsync(BotFlowCreateRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowVersionView>(HttpMethod.Post, "api/admin/bot-flows", request, cancellationToken);
    public Task<ApiResult<BotFlowVersionView>> StartBotFlowDraftAsync(Guid id, Guid? fromVersionId, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowVersionView>(HttpMethod.Post, $"api/admin/bot-flows/{id}/draft", new BotFlowDraftRequest(fromVersionId), cancellationToken);
    public Task<ApiResult<BotFlowVersionView>> SaveBotFlowDraftAsync(Guid id, Guid draftId, string graph, long expectedRevision, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowVersionView>(HttpMethod.Put, $"api/admin/bot-flows/{id}/draft", new BotFlowSaveRequest(graph, draftId, expectedRevision), cancellationToken);
    public Task<ApiResult<BotFlowErrorsView>> ValidateBotFlowDraftAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowErrorsView>(HttpMethod.Post, $"api/admin/bot-flows/{id}/draft/validate", null, cancellationToken);
    /// <summary>A preview turn on the draft, or on a published or retired version when <paramref name="versionId"/> is given. Writes nothing.</summary>
    public Task<ApiResult<BotFlowPreviewView>> PreviewBotFlowAsync(Guid id, Guid? versionId, BotFlowPreviewRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowPreviewView>(HttpMethod.Post, versionId is { } v ? $"api/admin/bot-flows/{id}/versions/{v}/preview" : $"api/admin/bot-flows/{id}/draft/preview", request, cancellationToken);
    public Task<ApiResult<BotFlowVersionView>> PublishBotFlowDraftAsync(Guid id, Guid draftId, long expectedRevision, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowVersionView>(HttpMethod.Post, $"api/admin/bot-flows/{id}/draft/publish", new BotFlowPublishRequest(draftId, expectedRevision), cancellationToken);
    public Task<ApiResult<bool>> DiscardBotFlowDraftAsync(Guid id, Guid draftId, long? expectedRevision = null, CancellationToken cancellationToken = default) =>
        ActionAsync(HttpMethod.Delete, $"api/admin/bot-flows/{id}/draft?draftId={draftId}" + (expectedRevision is { } r ? $"&expectedRevision={r}" : ""), null, cancellationToken);
    public Task<ApiResult<BotFlowSlotView>> AssignBotFlowAsync(Guid botId, string mode, Guid? flowId, CancellationToken cancellationToken = default) =>
        SendAsync<BotFlowSlotView>(HttpMethod.Put, $"api/admin/accounts/{botId}/bot-flow-assignments", new BotFlowAssignmentRequest(mode, flowId), cancellationToken);

    private async Task<int> StatusAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await http.SendAsync(request, cancellationToken);
        return (int)response.StatusCode;
    }

    /// <summary>An action without a response body: the status and, on a refusal, the problem code (for example stale-session).</summary>
    private async Task<ApiResult<bool>> ActionAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, body.GetType()) };
        using var response = await http.SendAsync(request, cancellationToken);
        return response.IsSuccessStatusCode ? new((int)response.StatusCode, true, null) : await ReadAsync<bool>(response, cancellationToken);
    }

    /// <summary>
    /// Issue 222 (D331): a staff reply or private note with files, sent as multipart to the API's upload route (the JSON
    /// route stays capped at 300,000 bytes). Use an AdminClient whose HttpClient allows long transfers.
    /// </summary>
    public async Task<ApiResult<TicketDetail>> ReplyTicketWithFilesAsync(long id, Guid operationId, string body, bool isPrivate, IReadOnlyList<TicketUpload> files, CancellationToken cancellationToken = default)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(operationId.ToString("D")), "operationId" },
            { new StringContent(body), "body" },
            { new StringContent(isPrivate ? "true" : "false"), "private" },
        };
        foreach (var file in files)
        {
            var content = new ByteArrayContent(file.Data);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(content, "files", file.Filename);
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/admin/tickets/{id}/replies/upload") { Content = form };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadAsync<TicketDetail>(response, cancellationToken);
    }

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body, body.GetType()) };
        using var response = await http.SendAsync(request, cancellationToken);
        return await ReadAsync<T>(response,cancellationToken);
    }

    private static async Task<ApiResult<T>> ReadAsync<T>(HttpResponseMessage response,CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (response.IsSuccessStatusCode)
            return new(status, await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new InvalidOperationException("API returned an empty body."), null);
        string? code = null, detail = null;
        if (response.Content.Headers.ContentType?.MediaType is "application/problem+json" or "application/json")
            try
            {
                using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                if (problem.RootElement.ValueKind == JsonValueKind.Object)
                {
                    code = problem.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    // Issue 710: the API's own wording, so a screen can say why (e.g. a name review the notice doesn't cover yet).
                    detail = problem.RootElement.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                }
            }
            catch (JsonException) { }
        return new(status, default, code, detail);
    }
}
