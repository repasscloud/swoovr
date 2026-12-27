using System.Net.Http.Json;
using System.Text.Json;
using Swoovr.Contracts;
namespace Swoovr.Client;

/// <summary>A response, or the HTTP status and API problem code that refused it.</summary>
/// <param name="Detail">Issue 710: the problem's title (the API's own wording), where a client reads it; otherwise null.</param>
/// <param name="Restriction">D495 (#197): on a <c>403 restricted</c>, the paused feature and the end date, as the API sent them.</param>
public sealed record ApiResult<T>(int Status, T? Value, string? Code, string? Detail = null, RestrictedFeatureProblem? Restriction = null)
{
    public bool Ok => Value is not null && Status is >= 200 and < 300;
}

/// <summary>
/// The signed-in member's own account routes (relative paths). The browser client gives it an
/// HttpClient rooted at the web host's backend-for-frontend (/bff/), which holds the tokens
/// server-side; a native client would root it at the API with its own bearer handler.
/// </summary>
public sealed partial class MemberClient(HttpClient transport)
{
    private readonly HttpClient http = ApiContractClient.Configure(transport);
    public Task<ApiResult<ApprovedPolicyDocumentView>> ApprovedPoliciesAsync(string version,CancellationToken token=default)=>SendAsync<ApprovedPolicyDocumentView>(new HttpRequestMessage(HttpMethod.Get,"api/policies/"+Uri.EscapeDataString(version)),token);
    public Task<ApiResult<MemberPolicyView>> PoliciesAsync(CancellationToken token=default)=>SendAsync<MemberPolicyView>(new HttpRequestMessage(HttpMethod.Get,"api/me/policies"),token);
    public Task<ApiResult<PrivacyNoticeState>> PrivacyNoticeAsync(CancellationToken token=default)=>SendAsync<PrivacyNoticeState>(new HttpRequestMessage(HttpMethod.Get,"api/me/privacy-notice"),token);
    public Task<ApiResult<PrivacyNoticeState>> AcknowledgePrivacyNoticeAsync(string version,CancellationToken token=default)=>SendAsync<PrivacyNoticeState>(new HttpRequestMessage(HttpMethod.Post,"api/me/privacy-notice/acknowledge"){Content=JsonContent.Create(new PrivacyNoticeAcknowledgement(version))},token);
    public Task<ApiResult<MemberPolicyView>> AcceptPoliciesAsync(string version,bool confirm,CancellationToken token=default)=>SendAsync<MemberPolicyView>(new HttpRequestMessage(HttpMethod.Post,"api/me/policies/accept"){Content=JsonContent.Create(new PolicyAcceptanceRequest(version,confirm))},token);
    public Task<ApiResult<SessionSummary>> SessionAsync(CancellationToken cancellationToken = default) =>
        SendAsync<SessionSummary>(new HttpRequestMessage(HttpMethod.Get, "api/session"), cancellationToken);

    public Task<ApiResult<AdviceAcknowledgementView>> SafetyAdviceAsync(CancellationToken token=default)=>SendAsync<AdviceAcknowledgementView>(new HttpRequestMessage(HttpMethod.Get,"api/me/safety-advice"),token);
    public Task<ApiResult<AdviceAcknowledgementView>> AcknowledgeSafetyAdviceAsync(CancellationToken token=default)=>SendAsync<AdviceAcknowledgementView>(new HttpRequestMessage(HttpMethod.Post,"api/me/safety-advice"){Content=JsonContent.Create(new AdviceAcknowledgementRequest(AdviceAcknowledgementView.CurrentRevision,true))},token);
    public Task<ApiResult<MemberAccount>> MeAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MemberAccount>(new HttpRequestMessage(HttpMethod.Get, "api/me"), cancellationToken);

    public Task<ApiResult<RegisteredNamesView>> RegisteredNamesAsync(CancellationToken token=default)=>SendAsync<RegisteredNamesView>(new HttpRequestMessage(HttpMethod.Get,"api/me/registered-names"),token);
    public Task<ApiResult<RegisteredNamesView>> SaveRegisteredNamesAsync(RegisteredNamesUpdate update,CancellationToken token=default)=>SendAsync<RegisteredNamesView>(new HttpRequestMessage(HttpMethod.Put,"api/me/registered-names"){Content=JsonContent.Create(update)},token);

    public Task<ApiResult<MemberAccount>> SaveAgeAsync(AgeUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<MemberAccount>(new HttpRequestMessage(HttpMethod.Put, "api/me/age") { Content = JsonContent.Create(update) }, cancellationToken);

    public Task<ApiResult<MemberAccount>> RedeemAsync(string code, CancellationToken cancellationToken = default) =>
        SendAsync<MemberAccount>(new HttpRequestMessage(HttpMethod.Post, "api/me/coupons") { Content = JsonContent.Create(new CouponRequest(code)) }, cancellationToken);

    /// <summary>The member's ID verification (D126); re-reads an open Didit session, so it is also the return check.</summary>
    public Task<ApiResult<IdVerificationView>> VerificationAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IdVerificationView>(new HttpRequestMessage(HttpMethod.Get, "api/me/verification"), cancellationToken);

    /// <summary>Starts (or shows the open) Didit session; client is "web" or "app" and only picks the return address.</summary>
    public Task<ApiResult<IdVerificationView>> StartVerificationAsync(string client, CancellationToken cancellationToken = default) =>
        SendAsync<IdVerificationView>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification") { Content = JsonContent.Create(new StartVerification(client)) }, cancellationToken);

    /// <summary>D166: the one-time correction of the date of birth to the one on the verified ID; the API re-checks it with Didit.</summary>
    public Task<ApiResult<MemberAccount>> CorrectDateOfBirthAsync(DateOnly? dateOfBirth, CancellationToken cancellationToken = default) =>
        SendAsync<MemberAccount>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification/date-of-birth") { Content = JsonContent.Create(new DobCorrectionRequest(dateOfBirth)) }, cancellationToken);

    /// <summary>Issue 533 (D429): the name on the member's own approved ID, while their name correction is open.</summary>
    public Task<ApiResult<IdNameView>> IdNameAsync(CancellationToken token = default) =>
        SendAsync<IdNameView>(new HttpRequestMessage(HttpMethod.Get, "api/me/verification/name"), token);

    /// <summary>Issue 533 (D429): "use-id" or "review".</summary>
    public Task<ApiResult<MemberAccount>> CorrectNameAsync(string choice, CancellationToken token = default) =>
        SendAsync<MemberAccount>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification/name") { Content = JsonContent.Create(new NameCorrectionRequest(choice)) }, token);

    /// <summary>The report categories as configured (D131); serious gives the Serious Safety Incident ones (D190).</summary>
    public Task<ApiResult<List<ReportCategoryView>>> ReportCategoriesAsync(bool serious = false, CancellationToken cancellationToken = default) =>
        SendAsync<List<ReportCategoryView>>(new HttpRequestMessage(HttpMethod.Get, "api/report-categories" + (serious ? "?kind=serious" : "")), cancellationToken);

    /// <summary>D190: everyone the member has dealt with, reportable even after a block, disconnect or deletion.</summary>
    public Task<ApiResult<List<SafetyPerson>>> SafetyPeopleAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<SafetyPerson>>(new HttpRequestMessage(HttpMethod.Get, "api/me/safety/people"), cancellationToken);

    /// <summary>Reports a profile, request or bot (D131), optionally blocking in the same step.</summary>
    public Task<ApiResult<MyReportView>> ReportAsync(NewReport report, CancellationToken cancellationToken = default) =>
        SendAsync<MyReportView>(new HttpRequestMessage(HttpMethod.Post, "api/reports") { Content = JsonContent.Create(report) }, cancellationToken);

    /// <summary>D499 (#86): uploads one image for a report (202, state "checking"); only its id and state come back, never a link.</summary>
    public Task<ApiResult<ReportAttachmentView>> UploadReportAttachmentAsync(byte[] data, string fileName, string contentType, CancellationToken cancellationToken = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "image" : fileName);
        return SendAsync<ReportAttachmentView>(new HttpRequestMessage(HttpMethod.Post, "api/me/report-attachments") { Content = form }, cancellationToken);
    }

    /// <summary>D499: the state of one of the member's own report images (checking, ready or unusable).</summary>
    public Task<ApiResult<ReportAttachmentView>> ReportAttachmentAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<ReportAttachmentView>(new HttpRequestMessage(HttpMethod.Get, $"api/me/report-attachments/{id}"), cancellationToken);

    /// <summary>D499: removes a report image before the report is sent (204).</summary>
    public Task<int> RemoveReportAttachmentAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/me/report-attachments/{id}"), cancellationToken);

    /// <summary>The member's own reports with what they may see: submitted, under review, reviewed or closed.</summary>
    public Task<ApiResult<List<MyReportView>>> MyReportsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<MyReportView>>(new HttpRequestMessage(HttpMethod.Get, "api/me/reports"), cancellationToken);

    /// <summary>Notices about actions on the member's account (D135); open even while suspended.</summary>
    public Task<ApiResult<List<NoticeView>>> NoticesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<NoticeView>>(new HttpRequestMessage(HttpMethod.Get, "api/me/notices"), cancellationToken);

    public Task<int> ReadNoticeAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/me/notices/{id}/read"), cancellationToken);

    /// <summary>#50: account standing; open even while restricted or suspended.</summary>
    public Task<ApiResult<AccountStandingView>> StandingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<AccountStandingView>(new HttpRequestMessage(HttpMethod.Get, "api/me/standing"), cancellationToken);

    /// <summary>#49: the notification centre, worded for the signed-in member, with the unread count.</summary>
    public Task<ApiResult<NotificationCentre>> NotificationsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<NotificationCentre>(new HttpRequestMessage(HttpMethod.Get, "api/me/notifications"), cancellationToken);

    public Task<int> ReadNotificationAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/me/notifications/{id}/read"), cancellationToken);

    public Task<int> ReadAllNotificationsAsync(CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, "api/me/notifications/read"), cancellationToken);

    public Task<ApiResult<NotificationSettingsView>> NotificationSettingsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<NotificationSettingsView>(new HttpRequestMessage(HttpMethod.Get, "api/me/notification-settings"), cancellationToken);

    /// <summary>Issue 841 (D554): tells the API which IANA time zone this device is in (quiet hours follow it unless the member fixed one).</summary>
    public Task<int> ReportDeviceTimeZoneAsync(string timeZone, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Put, "api/me/device-time-zone") { Content = JsonContent.Create(new DeviceTimeZoneReport(timeZone)) }, cancellationToken);

    /// <summary>#415 (D390): only the chat settings; every other notification setting stays as stored.</summary>
    public Task<ApiResult<NotificationSettingsView>> SaveChatSettingsAsync(ChatSettingsUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<NotificationSettingsView>(new HttpRequestMessage(HttpMethod.Put, "api/me/chat-settings") { Content = JsonContent.Create(update) }, cancellationToken);

    public Task<ApiResult<NotificationSettingsView>> SaveNotificationSettingsAsync(NotificationSettingsUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<NotificationSettingsView>(new HttpRequestMessage(HttpMethod.Put, "api/me/notification-settings") { Content = JsonContent.Create(update) }, cancellationToken);

    /// <summary>#49, Q83: registers an owned device for configured push; simulation is Development only. App only.</summary>
    public Task<ApiResult<PushDeviceView>> RegisterDeviceAsync(string platform, string token, CancellationToken cancellationToken = default, Guid? installationId = null) =>
        SendAsync<PushDeviceView>(new HttpRequestMessage(HttpMethod.Post, "api/me/devices") { Content = JsonContent.Create(new PushDeviceRegistration(platform, token, installationId)) }, cancellationToken);

    /// <summary>Deletion returns204 with no JSON body; retain refusal status for the caller.</summary>
    public Task<int> RemoveDeviceAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/me/devices/{id}"), cancellationToken);

    /// <summary>Appeals one action, once, within 30 days (D135).</summary>
    public Task<ApiResult<AppealView>> AppealAsync(Guid sanctionId, string? text, CancellationToken cancellationToken = default) =>
        SendAsync<AppealView>(new HttpRequestMessage(HttpMethod.Post, "api/me/appeals") { Content = JsonContent.Create(new NewAppeal(sanctionId, text)) }, cancellationToken);

    /// <summary>The member's effective plan from the entitlement service (D151).</summary>
    public Task<ApiResult<PlanView>> PlanAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PlanView>(new HttpRequestMessage(HttpMethod.Get, "api/me/plan"), cancellationToken);

    /// <summary>D572 (#792): what can be bought and what the member pays for; 404 where payments are off.</summary>
    public Task<ApiResult<MemberBillingView>> BillingAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MemberBillingView>(new HttpRequestMessage(HttpMethod.Get, "api/me/billing"), cancellationToken);
    public Task<ApiResult<CheckoutStarted>> StartCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<CheckoutStarted>(new HttpRequestMessage(HttpMethod.Post, "api/me/billing/checkout") { Content = JsonContent.Create(request) }, cancellationToken);
    public Task<ApiResult<CheckoutResult>> CheckCheckoutAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync<CheckoutResult>(new HttpRequestMessage(HttpMethod.Post, "api/me/billing/checkout/" + Uri.EscapeDataString(id)), cancellationToken);
    public Task<ApiResult<BillingPortalLink>> BillingPortalAsync(CancellationToken cancellationToken = default) =>
        SendAsync<BillingPortalLink>(new HttpRequestMessage(HttpMethod.Post, "api/me/billing/portal"), cancellationToken);

    /// <summary>Gender and orientation option lists (D138).</summary>
    /// <summary>Issue 389 (D382): the first-sign-in profile steps.</summary>
    public Task<ApiResult<OnboardingView>> OnboardingAsync(CancellationToken token = default) =>
        SendAsync<OnboardingView>(new HttpRequestMessage(HttpMethod.Get, "api/me/onboarding"), token);
    public Task<ApiResult<OnboardingView>> ContinueOnboardingAsync(string step, bool? shareAbout = null, CancellationToken token = default) =>
        SendAsync<OnboardingView>(new HttpRequestMessage(HttpMethod.Post, "api/me/onboarding/steps/" + Uri.EscapeDataString(step)) { Content = JsonContent.Create(new OnboardingStepUpdate(shareAbout)) }, token);
    public Task<ApiResult<OnboardingView>> CompleteOnboardingAsync(CancellationToken token = default) =>
        SendAsync<OnboardingView>(new HttpRequestMessage(HttpMethod.Post, "api/me/onboarding/complete"), token);
    /// <summary>D382: "What would you like your picture to say?" (blank removes it).</summary>
    /// <summary>Issue 566: closes the Explore notice for good.</summary>
    public Task<int> DismissExploreNoticeAsync(CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, "api/me/explore-notice/dismiss"), cancellationToken);
    /// <summary>D468 (#644): "metric" or "imperial".</summary>
    public Task<ApiResult<MyProfileView>> SaveUnitsAsync(string units, CancellationToken token = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, "api/me/units") { Content = JsonContent.Create(new UnitsUpdate(units)) }, token);
    /// <summary>D500 (#573): the profile's card order (null resets it) and header accent (null: none), replaced whole.</summary>
    public Task<ApiResult<MyProfileView>> SaveProfileLayoutAsync(ProfileLayoutUpdate update, CancellationToken token = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, "api/me/profile-layout") { Content = JsonContent.Create(update) }, token);
    public Task<ApiResult<MyProfileView>> SavePictureTextAsync(string? text, CancellationToken token = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, "api/me/picture-text") { Content = JsonContent.Create(new PictureTextUpdate(text)) }, token);

    /// <summary>Issue 448 (D457): the profile details members can use, my saved ones, save and remove.</summary>
    public Task<ApiResult<ProfileDetailCatalogue>> ProfileDetailCatalogueAsync(CancellationToken token = default) =>
        SendAsync<ProfileDetailCatalogue>(new HttpRequestMessage(HttpMethod.Get, "api/profile-attributes"), token);
    public Task<ApiResult<List<ProfileDetailValue>>> MyProfileDetailsAsync(CancellationToken token = default) =>
        SendAsync<List<ProfileDetailValue>>(new HttpRequestMessage(HttpMethod.Get, "api/me/profile-attributes"), token);
    public Task<ApiResult<List<ProfileDetailValue>>> SaveProfileDetailAsync(string id, ProfileDetailUpdate update, CancellationToken token = default) =>
        SendAsync<List<ProfileDetailValue>>(new HttpRequestMessage(HttpMethod.Put, $"api/me/profile-attributes/{id}") { Content = JsonContent.Create(update) }, token);
    public Task<ApiResult<List<ProfileDetailValue>>> RemoveProfileDetailAsync(string id, CancellationToken token = default) =>
        SendAsync<List<ProfileDetailValue>>(new HttpRequestMessage(HttpMethod.Delete, $"api/me/profile-attributes/{id}"), token);
    /// <summary>Issue 818 (D539): the member's social links and websites, and what each platform allows.</summary>
    public Task<ApiResult<MySocialLinks>> SocialLinksAsync(CancellationToken token = default) =>
        SendAsync<MySocialLinks>(new HttpRequestMessage(HttpMethod.Get, "api/me/social-links"), token);
    public Task<ApiResult<MySocialLinks>> SaveSocialLinkAsync(string platform, SocialLinkUpdate update, CancellationToken token = default) =>
        SendTitledAsync<MySocialLinks>(new HttpRequestMessage(HttpMethod.Put, $"api/me/social-links/{Uri.EscapeDataString(platform)}") { Content = JsonContent.Create(update) }, token);
    public Task<ApiResult<MySocialLinks>> RemoveSocialLinkAsync(string platform, CancellationToken token = default) =>
        SendTitledAsync<MySocialLinks>(new HttpRequestMessage(HttpMethod.Delete, $"api/me/social-links/{Uri.EscapeDataString(platform)}"), token);
    public Task<ApiResult<MySocialLinks>> AppealSocialLinkAsync(string platform, string? text, CancellationToken token = default) =>
        SendTitledAsync<MySocialLinks>(new HttpRequestMessage(HttpMethod.Post, $"api/me/social-links/{Uri.EscapeDataString(platform)}/appeal") { Content = JsonContent.Create(new SocialLinkAppeal(text)) }, token);
    /// <summary>D473: whether restricted details are offered, and the member's consent to identity and background details.</summary>
    public Task<ApiResult<RestrictedDetailState>> RestrictedDetailsAsync(CancellationToken token = default) =>
        SendAsync<RestrictedDetailState>(new HttpRequestMessage(HttpMethod.Get, "api/me/restricted-details"), token);
    public Task<ApiResult<RestrictedDetailState>> GiveRestrictedConsentAsync(CancellationToken token = default) =>
        SendAsync<RestrictedDetailState>(new HttpRequestMessage(HttpMethod.Put, "api/me/restricted-details/consent") { Content = JsonContent.Create(new RestrictedConsentRequest(true)) }, token);
    /// <summary>D473: withdraw consent; every identity and background detail is removed at once.</summary>
    public Task<ApiResult<RestrictedDetailState>> WithdrawRestrictedConsentAsync(CancellationToken token = default) =>
        SendAsync<RestrictedDetailState>(new HttpRequestMessage(HttpMethod.Delete, "api/me/restricted-details/consent"), token);
    /// <summary>D473 part 2 (#663 §2): intimate details: the flag, ID Verified now, the separate consent and Show me intimate details.</summary>
    public Task<ApiResult<IntimateDetailState>> IntimateDetailsAsync(CancellationToken token = default) =>
        SendAsync<IntimateDetailState>(new HttpRequestMessage(HttpMethod.Get, "api/me/intimate-details"), token);
    public Task<ApiResult<IntimateDetailState>> GiveIntimateConsentAsync(CancellationToken token = default) =>
        SendAsync<IntimateDetailState>(new HttpRequestMessage(HttpMethod.Put, "api/me/intimate-details/consent") { Content = JsonContent.Create(new RestrictedConsentRequest(true)) }, token);
    /// <summary>D473 part 2: withdraws the intimate consent and removes every intimate detail at once.</summary>
    public Task<ApiResult<IntimateDetailState>> WithdrawIntimateConsentAsync(CancellationToken token = default) =>
        SendAsync<IntimateDetailState>(new HttpRequestMessage(HttpMethod.Delete, "api/me/intimate-details/consent"), token);
    public Task<ApiResult<IntimateDetailState>> SetIntimateViewingAsync(bool show, CancellationToken token = default) =>
        SendAsync<IntimateDetailState>(new HttpRequestMessage(HttpMethod.Put, "api/me/intimate-details/viewing") { Content = JsonContent.Create(new IntimateViewingUpdate(show)) }, token);

    public Task<ApiResult<ProfileOptionsView>> ProfileOptionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ProfileOptionsView>(new HttpRequestMessage(HttpMethod.Get, "api/profile-options"), cancellationToken);

    public Task<ApiResult<IdentityView>> IdentityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IdentityView>(new HttpRequestMessage(HttpMethod.Get, "api/me/identity"), cancellationToken);

    public Task<ApiResult<IdentityView>> SaveIdentityAsync(IdentityUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<IdentityView>(new HttpRequestMessage(HttpMethod.Put, "api/me/identity") { Content = JsonContent.Create(update) }, cancellationToken);

    /// <summary>One mode's filters (D137); Plus filters need Plus from the entitlement service.</summary>
    public Task<ApiResult<FilterView>> FiltersAsync(string modeId, CancellationToken cancellationToken = default) =>
        SendAsync<FilterView>(new HttpRequestMessage(HttpMethod.Get, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filters"), cancellationToken);

    public Task<ApiResult<FilterView>> SaveFiltersAsync(string modeId, FilterUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<FilterView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filters") { Content = JsonContent.Create(update) }, cancellationToken);

    /// <summary>D534 (issue 833): pause or resume new requests in one mode; returns the member's profile with every mode.</summary>
    public Task<ApiResult<MyProfileView>> SaveModeRequestsAsync(string modeId, bool paused, CancellationToken cancellationToken = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/modes/{Uri.EscapeDataString(modeId)}/requests") { Content = JsonContent.Create(new ModeRequestsUpdate(paused)) }, cancellationToken);

    /// <summary>D535 (issue 832): pause or resume one whole mode; returns the member's profile with every mode.</summary>
    public Task<ApiResult<MyProfileView>> SaveModePauseAsync(string modeId, bool paused, CancellationToken cancellationToken = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/modes/{Uri.EscapeDataString(modeId)}/pause") { Content = JsonContent.Create(new ModePauseUpdate(paused)) }, cancellationToken);

    /// <summary>D538 (#837): the member's private filter presets in a mode.</summary>
    public Task<ApiResult<FilterPresetList>> FilterPresetsAsync(string modeId, CancellationToken token = default) =>
        SendAsync<FilterPresetList>(new HttpRequestMessage(HttpMethod.Get, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filter-presets"), token);
    public Task<ApiResult<FilterPresetView>> SaveFilterPresetAsync(string modeId, string name, FilterUpdate filter, CancellationToken token = default) =>
        SendAsync<FilterPresetView>(new HttpRequestMessage(HttpMethod.Post, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filter-presets") { Content = JsonContent.Create(new NewFilterPreset(name, filter)) }, token);
    public Task<ApiResult<FilterPresetView>> RenameFilterPresetAsync(string modeId, Guid id, string name, int revision, CancellationToken token = default) =>
        SendAsync<FilterPresetView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filter-presets/{id}") { Content = JsonContent.Create(new FilterPresetRename(name, revision)) }, token);
    public Task<ApiResult<FilterPresetList>> DeleteFilterPresetAsync(string modeId, Guid id, CancellationToken token = default) =>
        SendAsync<FilterPresetList>(new HttpRequestMessage(HttpMethod.Delete, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filter-presets/{id}"), token);
    /// <summary>D538: the preset as it applies now (nothing is saved), with what couldn't be applied as saved.</summary>
    public Task<ApiResult<FilterPresetApplied>> ApplyFilterPresetAsync(string modeId, Guid id, CancellationToken token = default) =>
        SendAsync<FilterPresetApplied>(new HttpRequestMessage(HttpMethod.Post, $"api/me/modes/{Uri.EscapeDataString(modeId)}/filter-presets/{id}/apply"), token);

    /// <summary>The connection modes as configured (D92), in display order, with their intention chips.</summary>
    public Task<ApiResult<List<ConnectionModeView>>> ModesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<ConnectionModeView>>(new HttpRequestMessage(HttpMethod.Get, "api/modes"), cancellationToken);

    public Task<ApiResult<MyProfileView>> ProfileAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Get, "api/me/profile"), cancellationToken);

    public Task<ApiResult<MyProfileView>> SaveProfileAsync(ProfileUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, "api/me/profile") { Content = JsonContent.Create(update) }, cancellationToken);

    /// <summary>D348: "Appear in nearby searches" and "Show my approximate distance", both off by default.</summary>
    /// <summary>Issue 499 (D410): the member's own online status choice.</summary>
    public Task<ApiResult<OnlineStatusView>> OnlineStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync<OnlineStatusView>(new HttpRequestMessage(HttpMethod.Get, "api/me/online-status"), cancellationToken);
    public Task<ApiResult<OnlineStatusView>> SaveOnlineStatusAsync(OnlineStatusUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<OnlineStatusView>(new HttpRequestMessage(HttpMethod.Put, "api/me/online-status") { Content = JsonContent.Create(update) }, cancellationToken);
    /// <summary>D526 (Q210, #59): the member's "Available for…" status: read, set or replace, and end now.</summary>
    public Task<ApiResult<AvailabilityView>> AvailabilityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<AvailabilityView>(new HttpRequestMessage(HttpMethod.Get, "api/me/availability"), cancellationToken);
    public Task<ApiResult<AvailabilityView>> SaveAvailabilityAsync(AvailabilityUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<AvailabilityView>(new HttpRequestMessage(HttpMethod.Put, "api/me/availability") { Content = JsonContent.Create(update) }, cancellationToken);
    public Task<ApiResult<AvailabilityView>> EndAvailabilityAsync(CancellationToken cancellationToken = default) =>
        SendAsync<AvailabilityView>(new HttpRequestMessage(HttpMethod.Delete, "api/me/availability"), cancellationToken);
    public Task<ApiResult<LocationSettingsView>> LocationSettingsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<LocationSettingsView>(new HttpRequestMessage(HttpMethod.Get, "api/me/location-settings"), cancellationToken);

    /// <summary>D348, #278: one Near me reading while Near me is open; refused if too soon, too old, too coarse or impossible.</summary>
    /// <param name="background">PR 560 review: the page's own 5-minute refresh. The API only lets it replace a stored reading, so
    /// after Stop sharing (or anywhere the position was deleted) only the member's own Share starts again.</param>
    public Task<ApiResult<NearMeLocationView>> SaveLocationAsync(LocationCheck reading, bool background = false, CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "api/me/location") { Content = JsonContent.Create(reading) };
        if (background) request.Headers.TryAddWithoutValidation(BackgroundRequest.Header, "1");
        return SendAsync<NearMeLocationView>(request, cancellationToken);
    }

    /// <summary>D348, #278: stop sharing; the stored Near me reading is deleted at once.</summary>
    public Task<int> StopSharingLocationAsync(CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, "api/me/location"), cancellationToken);

    public Task<ApiResult<LocationSettingsView>> SaveLocationSettingsAsync(LocationSettingsUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<LocationSettingsView>(new HttpRequestMessage(HttpMethod.Put, "api/me/location-settings") { Content = JsonContent.Create(update) }, cancellationToken);

    public Task<ApiResult<MyProfileView>> SaveModeAsync(string modeId, ModeUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<MyProfileView>(new HttpRequestMessage(HttpMethod.Put, "api/me/modes/" + Uri.EscapeDataString(modeId)) { Content = JsonContent.Create(update) }, cancellationToken);

    public Task<ApiResult<ExploreResult>> ExploreAsync(string modeId, CancellationToken cancellationToken = default) =>
        SendAsync<ExploreResult>(new HttpRequestMessage(HttpMethod.Get, "api/explore?mode=" + Uri.EscapeDataString(modeId)), cancellationToken);

    /// <summary>D345, #279: Explore's Near me scope (needs a fresh reading from SaveLocationAsync; 409 location-required otherwise).</summary>
    public Task<ApiResult<ExploreResult>> ExploreNearMeAsync(string modeId, CancellationToken cancellationToken = default) =>
        SendAsync<ExploreResult>(new HttpRequestMessage(HttpMethod.Get, "api/explore?mode=" + Uri.EscapeDataString(modeId) + "&scope=nearMe"), cancellationToken);

    /// <summary>Asks to hear (or stops asking) when Swoovr opens where the member lives (D125 rule 37); returns the status.</summary>
    public Task<int> MarketInterestAsync(bool interested, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Put, "api/me/market-interest") { Content = JsonContent.Create(new MarketInterestUpdate(interested)) }, cancellationToken);

    /// <summary>Another member's profile as seen from one mode (D175): that mode plus modes you're connected in.</summary>
    /// <summary>Issue 572 (D448): private favourites (only the member who saved one ever sees it).</summary>
    public Task<ApiResult<FavouriteState>> FavouriteAsync(Guid person, bool favourite, CancellationToken token = default) =>
        SendAsync<FavouriteState>(new HttpRequestMessage(favourite ? HttpMethod.Put : HttpMethod.Delete, $"api/people/{person}/favourite"), token);
    public Task<ApiResult<List<FavouriteView>>> FavouritesAsync(CancellationToken token = default) =>
        SendAsync<List<FavouriteView>>(new HttpRequestMessage(HttpMethod.Get, "api/me/favourites"), token);
    /// <summary>Issue 573 (D547): a private share link to a profile (null: the member's own) in one mode.</summary>
    public Task<ApiResult<ProfileShareLink>> ShareProfileAsync(Guid? person, string mode, CancellationToken token = default) =>
        SendAsync<ProfileShareLink>(new HttpRequestMessage(HttpMethod.Post, "api/profile-shares") { Content = JsonContent.Create(new ProfileShareRequest(person, mode)) }, token);
    /// <summary>Issue 573 (D547): where a share link leads, only for a viewer who can already see that profile in that mode.</summary>
    public Task<ApiResult<ProfileShareTarget>> OpenProfileShareAsync(string shareToken, CancellationToken token = default) =>
        SendAsync<ProfileShareTarget>(new HttpRequestMessage(HttpMethod.Get, "api/profile-shares/" + Uri.EscapeDataString(shareToken)), token);
    public Task<ApiResult<PersonProfile>> PersonAsync(Guid id, string? mode = null, CancellationToken cancellationToken = default) =>
        SendAsync<PersonProfile>(new HttpRequestMessage(HttpMethod.Get, "api/profiles/" + id + (mode is null ? "" : "?mode=" + Uri.EscapeDataString(mode))), cancellationToken);

    /// <summary>Ends one mode's connection without blocking (D176); the other member isn't told.</summary>
    public Task<ApiResult<ConnectionRequestView>> DisconnectAsync(Guid connectionId, CancellationToken cancellationToken = default) =>
        SendAsync<ConnectionRequestView>(new HttpRequestMessage(HttpMethod.Post, $"api/requests/{connectionId}/disconnect"), cancellationToken);

    /// <summary>Sends a connection request in one mode to a person shown to the member (D112).</summary>
    /// <remarks>D533 (issue 838): <paramref name="introduction"/> is the optional short introduction sent with the request.</remarks>
    public Task<ApiResult<ConnectionRequestView>> SendRequestAsync(Guid to, string modeId, Guid? trip = null, CancellationToken cancellationToken = default, string? introduction = null) =>
        SendAsync<ConnectionRequestView>(new HttpRequestMessage(HttpMethod.Post, "api/requests") { Content = JsonContent.Create(new NewConnectionRequest(to, modeId, trip, introduction)) }, cancellationToken);

    /// <summary>GeoNames city search (D111), largest places first.</summary>
    /// <summary>D491 (issue 712): Swoovr places for the meet-up place type-ahead (listed and claimed only).</summary>
    public Task<ApiResult<List<SwoovrPlaceMatch>>> SwoovrPlacesAsync(string query, CancellationToken cancellationToken = default) =>
        SendAsync<List<SwoovrPlaceMatch>>(new HttpRequestMessage(HttpMethod.Get, "api/swoovr-places?q=" + Uri.EscapeDataString(query)), cancellationToken);
    /// <summary>D528 (issue 823): a listed place's information card; 404 once it is retired.</summary>
    public Task<ApiResult<SwoovrPlaceDetails>> SwoovrPlaceAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<SwoovrPlaceDetails>(new HttpRequestMessage(HttpMethod.Get, $"api/swoovr-places/{id}"), cancellationToken);
    public Task<ApiResult<List<PlaceView>>> PlacesAsync(string query, CancellationToken cancellationToken = default) =>
        SendAsync<List<PlaceView>>(new HttpRequestMessage(HttpMethod.Get, "api/places?q=" + Uri.EscapeDataString(query)), cancellationToken);

    public Task<ApiResult<TripPage>> TripsAsync(int page = 1, CancellationToken cancellationToken = default) =>
        SendAsync<TripPage>(new HttpRequestMessage(HttpMethod.Get, $"api/me/trips?page={page}"), cancellationToken);

    /// <summary>Creates a trip (id null) or replaces one of the member's trips.</summary>
    public Task<ApiResult<TripView>> SaveTripAsync(Guid? id, TripUpdate update, CancellationToken cancellationToken = default) =>
        SendAsync<TripView>(new HttpRequestMessage(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/me/trips" : $"api/me/trips/{id}")
            { Content = JsonContent.Create(update) }, cancellationToken);

    public Task<int> CancelTripAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/me/trips/{id}/cancel"), cancellationToken);

    public Task<int> RemoveTripAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/me/trips/{id}"), cancellationToken);

    public Task<ApiResult<ItineraryView>> NewItineraryAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ItineraryView>(new HttpRequestMessage(HttpMethod.Post, "api/me/itineraries"), cancellationToken);

    /// <summary>Visiting travellers for a local (Q17); 403 not-local for anyone whose home city isn't in an open market (D125).</summary>
    public Task<ApiResult<VisitorPage>> VisitorsAsync(string modeId, int page = 1, CancellationToken cancellationToken = default) =>
        SendAsync<VisitorPage>(new HttpRequestMessage(HttpMethod.Get, $"api/travel/visitors?mode={Uri.EscapeDataString(modeId)}&page={page}"), cancellationToken);

    /// <summary>Confirm-arrival (D149): the trip's arrival date must be reached and the device's fresh location inside the destination market.</summary>
    public Task<ApiResult<TripView>> ConfirmArrivalAsync(Guid tripId, LocationCheck? reading, CancellationToken cancellationToken = default) =>
        SendAsync<TripView>(new HttpRequestMessage(HttpMethod.Post, $"api/me/trips/{tripId}/arrival") { Content = JsonContent.Create(reading) }, cancellationToken);

    /// <summary>Traveller Search (D142): the destination's locals in one mode, through one of the member's own trips.</summary>
    public Task<ApiResult<TravellerSearchResult>> TravellerSearchAsync(Guid tripId, string modeId, CancellationToken cancellationToken = default) =>
        SendAsync<TravellerSearchResult>(new HttpRequestMessage(HttpMethod.Get, $"api/travel/search?trip={tripId}&mode={Uri.EscapeDataString(modeId)}"), cancellationToken);

    /// <summary>A home-location consistency check (D150): the API compares the reading with the home market and keeps only the outcome.</summary>
    public Task<ApiResult<HomeCheckView>> HomeCheckAsync(LocationCheck reading, CancellationToken cancellationToken = default) =>
        SendAsync<HomeCheckView>(new HttpRequestMessage(HttpMethod.Post, "api/me/home-check") { Content = JsonContent.Create(reading) }, cancellationToken);

    /// <summary>The member's open conversations, most recent first (D143).</summary>
    /// <summary>D498 (#41): archived=true lists only the chats this member archived; the default leaves them out.</summary>
    public Task<ApiResult<List<ConversationView>>> ConversationsAsync(bool archived = false, CancellationToken cancellationToken = default) =>
        SendAsync<List<ConversationView>>(new HttpRequestMessage(HttpMethod.Get, archived ? "api/conversations?archived=true" : "api/conversations"), cancellationToken);

    /// <summary>Opens (or returns) the conversation with a connected member.</summary>
    public Task<ApiResult<ConversationView>> StartConversationAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        SendAsync<ConversationView>(new HttpRequestMessage(HttpMethod.Post, "api/conversations") { Content = JsonContent.Create(new StartConversation(profileId)) }, cancellationToken);

    /// <summary>Opens a conversation from an accepted mode, retained for its public names.</summary>
    public Task<ApiResult<ConversationView>> StartConversationInModeAsync(Guid profileId, string mode, CancellationToken cancellationToken = default) =>
        SendAsync<ConversationView>(new HttpRequestMessage(HttpMethod.Post, "api/conversations") { Content = JsonContent.Create(new StartConversation(profileId, mode)) }, cancellationToken);

    public Task<ApiResult<ConversationView>> ConversationAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<ConversationView>(new HttpRequestMessage(HttpMethod.Get, $"api/conversations/{id}"), cancellationToken);

    /// <summary>Newest first; pass the previous page's Before for older messages.</summary>
    public Task<ApiResult<MessagePage>> MessagesAsync(Guid conversationId, DateTimeOffset? before = null, CancellationToken cancellationToken = default) =>
        SendAsync<MessagePage>(new HttpRequestMessage(HttpMethod.Get, $"api/conversations/{conversationId}/messages"
            + (before is { } b ? "?before=" + Uri.EscapeDataString(b.ToString("O")) : "")), cancellationToken);

    /// <summary>#41: sends a photo in chat; the recipient sees it once it passed screening, the sender sees its state.</summary>
    /// <summary>Issue 543 (D456): send one of my own approved library photos (checked again like a new upload).</summary>
    public Task<ApiResult<MessageView>> SendLibraryPhotoAsync(Guid conversationId, Guid photoId, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/photos/library") { Content = JsonContent.Create(new LibraryPhoto(photoId)) }, token);

    /// <summary>D466 (#543, #431 §4): send one photo from one of my albums (an approved one appears at once).</summary>
    public Task<ApiResult<MessageView>> SendAlbumPhotoAsync(Guid conversationId, Guid albumId, Guid photoId, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/photos/album") { Content = JsonContent.Create(new AlbumPhoto(albumId, photoId)) }, token);

    /// <summary>D470 (#653): share a whole album (the photos in it now) in this chat.</summary>
    public Task<ApiResult<MessageView>> ShareAlbumAsync(Guid conversationId, Guid albumId, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/albums/{albumId}/share"), token);

    /// <summary>D470: a shared album, as I may see it now.</summary>
    public Task<ApiResult<SharedAlbumView>> SharedAlbumAsync(Guid shareId, CancellationToken token = default) =>
        SendAsync<SharedAlbumView>(new HttpRequestMessage(HttpMethod.Get, $"api/album-shares/{shareId}"), token);

    /// <summary>D470: stop sharing one of my albums in a chat (only the owner can).</summary>
    public Task<int> StopAlbumShareAsync(Guid shareId, CancellationToken token = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/album-shares/{shareId}/stop"), token);

    /// <summary>D479 (#569): ask a connected member to see their albums (a card in our chat). Returns my card.</summary>
    public Task<ApiResult<MessageView>> AskToSeeAlbumsAsync(Guid personId, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/people/{personId}/album-request"), token);

    /// <summary>D479: Not now, on a request to see my albums. The asker isn't told.</summary>
    public Task<ApiResult<MessageView>> AlbumRequestNotNowAsync(Guid requestId, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/album-requests/{requestId}/not-now"), token);

    /// <summary>D466: my albums I may send from in this chat.</summary>
    public Task<ApiResult<List<ChatAlbumOption>>> ChatAlbumsAsync(Guid conversationId, CancellationToken token = default) =>
        SendAsync<List<ChatAlbumOption>>(new HttpRequestMessage(HttpMethod.Get, $"api/conversations/{conversationId}/albums"), token);

    public Task<ApiResult<MessageView>> SendChatPhotoAsync(Guid conversationId, byte[] data, string fileName, string contentType, CancellationToken cancellationToken = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "photo" : fileName);
        return SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/photos") { Content = form }, cancellationToken);
    }

    /// <summary>D424 (#530): the member's Photo Verified state, a fresh code for their own date, and the photo holding it.</summary>
    public Task<ApiResult<PhotoVerificationView>> PhotoVerificationAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PhotoVerificationView>(new HttpRequestMessage(HttpMethod.Get, "api/me/verification/photo"), cancellationToken);
    public Task<ApiResult<PhotoVerificationView>> PhotoVerificationCodeAsync(DateOnly date, CancellationToken cancellationToken = default) =>
        SendAsync<PhotoVerificationView>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification/photo/code") { Content = JsonContent.Create(new PhotoVerificationCodeRequest(date)) }, cancellationToken);
    /// <summary>D546 (issue 836): appeal a request to verify Photo Verified again (once, optional text).</summary>
    public Task<ApiResult<PhotoVerificationView>> AppealPhotoReverificationAsync(string? text, CancellationToken cancellationToken = default) =>
        SendAsync<PhotoVerificationView>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification/photo/appeal") { Content = JsonContent.Create(new PhotoReverificationAppealRequest(text)) }, cancellationToken);
    public Task<ApiResult<PhotoVerificationView>> SendPhotoVerificationAsync(string code, byte[] data, string fileName, string contentType, CancellationToken cancellationToken = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "photo" : fileName);
        form.Add(new StringContent(code), "code");
        return SendAsync<PhotoVerificationView>(new HttpRequestMessage(HttpMethod.Post, "api/me/verification/photo") { Content = form }, cancellationToken);
    }

    /// <summary>#41, Q85: ends the conversation politely (an optional fixed closing message), disconnecting every mode.</summary>
    public Task<ApiResult<ConversationView>> EndConversationAsync(Guid conversationId, string? closing, CancellationToken cancellationToken = default) =>
        SendAsync<ConversationView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/end") { Content = JsonContent.Create(new EndConversation(closing)) }, cancellationToken);

    /// <summary>#41: suggested first lines from intention chips both picked in a shared mode.</summary>
    public Task<ApiResult<List<ConversationStarter>>> StartersAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        SendAsync<List<ConversationStarter>>(new HttpRequestMessage(HttpMethod.Get, $"api/conversations/{conversationId}/starters"), cancellationToken);

    public Task<ApiResult<MessageView>> SendMessageAsync(Guid conversationId, string text, CancellationToken cancellationToken = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/messages") { Content = JsonContent.Create(new NewMessage(text)) }, cancellationToken);

    /// <summary>D507 (#765): choose an option on an official bot's card (the option id only; the server checks the card).</summary>
    public Task<ApiResult<MessageView>> ChooseBotOptionAsync(Guid conversationId, Guid cardMessageId, string optionId, CancellationToken cancellationToken = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversationId}/bot-cards/{cardMessageId}/select") { Content = JsonContent.Create(new BotChoiceRequest(optionId)) }, cancellationToken);

    /// <summary>Delete for both, within five minutes of sending (D143).</summary>
    /// <summary>Issue 545 (D430): the meet-up categories of a mode.</summary>
    public Task<ApiResult<List<MeetupCategoryView>>> MeetupCategoriesAsync(string? mode, CancellationToken token = default) =>
        SendAsync<List<MeetupCategoryView>>(new HttpRequestMessage(HttpMethod.Get, "api/meetups/categories" + (mode is null ? "" : "?mode=" + Uri.EscapeDataString(mode))), token);

    /// <summary>Issue 545: invite the other member of a chat to a meet-up.</summary>
    public Task<ApiResult<MessageView>> ProposeMeetupAsync(Guid conversation, MeetupRequest request, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversation}/meetups") { Content = JsonContent.Create(request) }, token);

    /// <summary>Issue 544 (D455): share one chosen place in a chat.</summary>
    public Task<ApiResult<MessageView>> ShareLocationAsync(Guid conversation, ShareLocation request, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{conversation}/locations") { Content = JsonContent.Create(request) }, token);

    /// <summary>Issue 545: the invited member suggests changes (a new invitation the other way).</summary>
    public Task<ApiResult<MessageView>> SuggestMeetupAsync(Guid meetup, MeetupRequest request, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/meetups/{meetup}/suggest") { Content = JsonContent.Create(request) }, token);

    /// <summary>Issue 545: "accept", "decline", "withdraw" or "cancel".</summary>
    public Task<ApiResult<MessageView>> AnswerMeetupAsync(Guid meetup, string action, CancellationToken token = default) =>
        SendAsync<MessageView>(new HttpRequestMessage(HttpMethod.Post, $"api/meetups/{meetup}/{action}"), token);

    /// <summary>Issue 545: My meet-ups.</summary>
    /// <summary>Issue 588 (D446): one announcement Swoovr sent to every member, from its notification.</summary>
    public Task<ApiResult<AnnouncementView>> AnnouncementAsync(Guid id, CancellationToken token = default) =>
        SendAsync<AnnouncementView>(new HttpRequestMessage(HttpMethod.Get, $"api/me/announcements/{id}"), token);
    public Task<ApiResult<List<MeetupView>>> MeetupsAsync(CancellationToken token = default) =>
        SendAsync<List<MeetupView>>(new HttpRequestMessage(HttpMethod.Get, "api/me/meetups"), token);

    /// <summary>Issue 839 (D543): accepted meet-ups whose private "How did it go?" question is open for me.</summary>
    public Task<ApiResult<List<MeetupFeedbackPrompt>>> MeetupFeedbackAsync(CancellationToken token = default) =>
        SendAsync<List<MeetupFeedbackPrompt>>(new HttpRequestMessage(HttpMethod.Get, "api/me/meetup-feedback"), token);

    /// <summary>Issue 839 (D543): my one private answer about a meet-up ("safe", "off", "report" or "dismiss").</summary>
    public Task<ApiResult<MeetupFeedbackAnswer>> AnswerMeetupFeedbackAsync(Guid meetup, MeetupFeedbackAnswer answer, CancellationToken token = default) =>
        SendAsync<MeetupFeedbackAnswer>(new HttpRequestMessage(HttpMethod.Post, $"api/me/meetups/{meetup}/feedback") { Content = JsonContent.Create(answer) }, token);

    /// <summary>D488 (issue 711): one accepted, upcoming meet-up of mine, to fill in I'm meeting someone; 404 otherwise.</summary>
    public Task<ApiResult<MeetupView>> MeetupAsync(Guid meetup, CancellationToken token = default) =>
        SendAsync<MeetupView>(new HttpRequestMessage(HttpMethod.Get, $"api/meetups/{meetup}"), token);

    /// <summary>Issue 541: marks the conversation read up to now (the member's own unread count only).</summary>
    public Task<int> ReadConversationAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{id}/read"), cancellationToken);
    public Task<int> DeleteMessageAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/messages/{id}"), cancellationToken);

    public Task<int> HideMessageAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/messages/{id}/hide"), cancellationToken);

    public Task<int> HideConversationAsync(Guid id, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, $"api/conversations/{id}/hide"), cancellationToken);

    /// <summary>D498 (#41): archive a chat for this member (true) or bring it back to the main list (false).</summary>
    public Task<int> ArchiveConversationAsync(Guid id, bool archive, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(archive ? HttpMethod.Post : HttpMethod.Delete, $"api/conversations/{id}/archive"), cancellationToken);

    /// <summary>Answers a request: "accept" or "decline" (the recipient) or "withdraw" (the sender).</summary>
    public Task<ApiResult<ConnectionRequestView>> AnswerRequestAsync(Guid id, string answer, CancellationToken cancellationToken = default) =>
        SendAsync<ConnectionRequestView>(new HttpRequestMessage(HttpMethod.Post, $"api/requests/{id}/{Uri.EscapeDataString(answer)}"), cancellationToken);

    /// <summary>Pending requests in the "received" or "sent" box.</summary>
    public Task<ApiResult<RequestPage>> RequestsAsync(string box, int page = 1, CancellationToken cancellationToken = default) =>
        SendAsync<RequestPage>(new HttpRequestMessage(HttpMethod.Get, $"api/requests?box={Uri.EscapeDataString(box)}&page={page}"), cancellationToken);

    public Task<ApiResult<RequestPage>> ConnectionsAsync(int page = 1, CancellationToken cancellationToken = default) =>
        SendAsync<RequestPage>(new HttpRequestMessage(HttpMethod.Get, $"api/connections?page={page}"), cancellationToken);

    public Task<ApiResult<List<BlockedPerson>>> BlocksAsync(CancellationToken cancellationToken = default) =>
        SendAsync<List<BlockedPerson>>(new HttpRequestMessage(HttpMethod.Get, "api/blocks"), cancellationToken);

    public Task<int> BlockAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Post, "api/blocks") { Content = JsonContent.Create(new BlockRequest(profileId)) }, cancellationToken);

    public Task<int> UnblockAsync(Guid profileId, CancellationToken cancellationToken = default) =>
        StatusAsync(new HttpRequestMessage(HttpMethod.Delete, $"api/blocks/{profileId}"), cancellationToken);

    /// <summary>The member's mobile number (D148): masked, verified or waiting for a code, and which sender delivers codes.</summary>
    public Task<ApiResult<PhoneView>> PhoneAsync(CancellationToken cancellationToken = default) =>
        SendAsync<PhoneView>(new HttpRequestMessage(HttpMethod.Get, "api/me/phone"), cancellationToken);

    /// <summary>Sends a six-digit code to the number (cooldown and hourly limits apply).</summary>
    public Task<ApiResult<PhoneView>> SendPhoneCodeAsync(string number, CancellationToken cancellationToken = default) =>
        SendAsync<PhoneView>(new HttpRequestMessage(HttpMethod.Post, "api/me/phone") { Content = JsonContent.Create(new PhoneStart(number)) }, cancellationToken);

    /// <summary>Confirms the code sent to the number.</summary>
    public Task<ApiResult<PhoneView>> ConfirmPhoneAsync(string number, string code, CancellationToken cancellationToken = default) =>
        SendAsync<PhoneView>(new HttpRequestMessage(HttpMethod.Post, "api/me/phone/confirm") { Content = JsonContent.Create(new PhoneConfirm(number, code)) }, cancellationToken);

    /// <summary>Issue 254 (D342): the member's own email address and mobile number, masked unless <paramref name="reveal"/> is true.</summary>
    public Task<ApiResult<ContactView>> ContactAsync(bool reveal = false, CancellationToken cancellationToken = default) =>
        SendAsync<ContactView>(new HttpRequestMessage(HttpMethod.Get, reveal ? "api/me/contact?reveal=true" : "api/me/contact"), cancellationToken);

    /// <summary>#185: the member's active sessions and linked Apple/Google sign-ins.</summary>
    public Task<ApiResult<SignInsView>> SignInsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<SignInsView>(new HttpRequestMessage(HttpMethod.Get, "api/me/sign-ins"), cancellationToken);

    /// <summary>#185: signs out one other session (by its handle); 409 current-session for this device.</summary>
    public Task<ApiResult<SignInsView>> EndSessionAsync(string handle, CancellationToken cancellationToken = default) =>
        SendAsync<SignInsView>(new HttpRequestMessage(HttpMethod.Post, "api/me/sign-ins/sessions/" + Uri.EscapeDataString(handle) + "/sign-out"), cancellationToken);

    /// <summary>#185: signs out every session except this one.</summary>
    public Task<ApiResult<SignInsView>> EndOtherSessionsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<SignInsView>(new HttpRequestMessage(HttpMethod.Post, "api/me/sign-ins/sessions/sign-out-others"), cancellationToken);

    /// <summary>#185: removes a linked sign-in (fresh sign-in needed, else 403 stale-session; 409 last-sign-in-method).</summary>
    public Task<ApiResult<SignInsView>> RemoveLinkedSignInAsync(string provider, CancellationToken cancellationToken = default) =>
        SendAsync<SignInsView>(new HttpRequestMessage(HttpMethod.Post, "api/me/sign-ins/linked/" + Uri.EscapeDataString(provider) + "/remove"), cancellationToken);

    /// <summary>The member's account deletion state (D170).</summary>
    public Task<ApiResult<DeletionView>> DeletionAsync(CancellationToken cancellationToken = default) =>
        SendAsync<DeletionView>(new HttpRequestMessage(HttpMethod.Get, "api/me/deletion"), cancellationToken);

    /// <summary>Asks for deletion (needs a sign-in within five minutes, else 403 stale-session).</summary>
    public Task<ApiResult<DeletionView>> RequestDeletionAsync(DeletionRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<DeletionView>(new HttpRequestMessage(HttpMethod.Post, "api/me/deletion") { Content = JsonContent.Create(request) }, cancellationToken);

    /// <summary>Skips the rest of the 30-day recovery period: final deletion on the next purge run.</summary>
    public Task<ApiResult<DeletionView>> DeleteNowAsync(CancellationToken cancellationToken = default) =>
        SendAsync<DeletionView>(new HttpRequestMessage(HttpMethod.Post, "api/me/deletion/now"), cancellationToken);

    /// <summary>Cancels a pending deletion; the account comes back as it was.</summary>
    public Task<ApiResult<DeletionView>> CancelDeletionAsync(CancellationToken cancellationToken = default) =>
        SendAsync<DeletionView>(new HttpRequestMessage(HttpMethod.Delete, "api/me/deletion"), cancellationToken);

    /// <summary>Asks for a one-time export link (D172): once a day, after a fresh sign-in.</summary>
    public Task<ApiResult<ExportTicket>> RequestExportAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ExportTicket>(new HttpRequestMessage(HttpMethod.Post, "api/me/export"), cancellationToken);

    /// <summary>Downloads the export the ticket names (its relative path); works once.</summary>
    public async Task<ApiResult<byte[]>> DownloadExportAsync(ExportTicket ticket, CancellationToken cancellationToken = default)
    {
        if (!ticket.Path.StartsWith("api/me/export/", StringComparison.Ordinal)) return new(400, null, ProblemCodes.ExportUnavailable);
        using var request = new HttpRequestMessage(HttpMethod.Get, ticket.Path);
        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) return new((int)response.StatusCode, null, await ProblemCodeAsync(response, cancellationToken));
        return new((int)response.StatusCode, await response.Content.ReadAsByteArrayAsync(cancellationToken), null);
    }

    /// <summary>#103: the Safety &amp; Support pack for a country (null: the API's default for this request).</summary>
    public Task<ApiResult<SafetyPack>> SafetyAsync(string? country, CancellationToken cancellationToken = default) =>
        SendAsync<SafetyPack>(new HttpRequestMessage(HttpMethod.Get, "api/safety/resources" + (country is null ? "" : "?country=" + Uri.EscapeDataString(country))), cancellationToken);

    /// <summary>D203: the member's photos, main photo and per-mode photos.</summary>
    public Task<ApiResult<List<PhotoDecisionView>>> PhotoDecisionsAsync(CancellationToken token = default) => SendAsync<List<PhotoDecisionView>>(new HttpRequestMessage(HttpMethod.Get, "api/me/photos/decisions"), token);
    public Task<ApiResult<object>> AppealPhotoAsync(Guid id, string text, CancellationToken token = default) => SendAsync<object>(new HttpRequestMessage(HttpMethod.Post, $"api/me/photos/decisions/{id}/appeal") { Content = JsonContent.Create(new PhotoAppealRequest(text)) }, token);

    public Task<ApiResult<MyPhotosView>> PhotosAsync(CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Get, "api/me/photos"), cancellationToken);

    /// <summary>Uploads a photo into quarantine (202, state "checking"); replaces names an approved photo it should take over from.</summary>
    public Task<ApiResult<MyPhotoView>> UploadPhotoAsync(byte[] data, string fileName, string contentType, Guid? replaces = null, CancellationToken cancellationToken = default) =>
        UploadPhotoAsync(data, fileName, contentType, replaces, null, cancellationToken);

    /// <summary>#231: album names a private album to upload straight into (never together with replaces).</summary>
    public Task<ApiResult<MyPhotoView>> UploadPhotoAsync(byte[] data, string fileName, string contentType, Guid? replaces, Guid? album, CancellationToken cancellationToken = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "photo" : fileName);
        if (replaces is { } id) form.Add(new StringContent(id.ToString()), "replaces");
        if (album is { } into) form.Add(new StringContent(into.ToString()), "album");
        return SendAsync<MyPhotoView>(new HttpRequestMessage(HttpMethod.Post, "api/me/photos") { Content = form }, cancellationToken);
    }

    /// <summary>D463 (#569): set or clear a profile photo's caption.</summary>
    public Task<ApiResult<MyPhotosView>> SavePhotoCaptionAsync(Guid id, string? caption, CancellationToken token = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/photos/{id}/caption") { Content = JsonContent.Create(new PhotoCaptionUpdate(caption)) }, token);
    public Task<ApiResult<MyPhotosView>> DeletePhotoAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Delete, $"api/me/photos/{id}"), cancellationToken);

    /// <summary>D525 (Q208, #449): the member's voice introduction; 404 while the feature is off for this host.</summary>
    public Task<ApiResult<MyVoiceView>> VoiceAsync(CancellationToken token = default) =>
        SendAsync<MyVoiceView>(new HttpRequestMessage(HttpMethod.Get, "api/me/voice"), token);
    public Task<ApiResult<MyVoiceView>> UploadVoiceAsync(byte[] data, string fileName, string contentType, CancellationToken token = default)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(data);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
        form.Add(file, "file", string.IsNullOrWhiteSpace(fileName) ? "voice" : fileName);
        return SendAsync<MyVoiceView>(new HttpRequestMessage(HttpMethod.Post, "api/me/voice") { Content = form }, token);
    }
    public Task<ApiResult<MyVoiceView>> DeleteVoiceAsync(CancellationToken token = default) =>
        SendAsync<MyVoiceView>(new HttpRequestMessage(HttpMethod.Delete, "api/me/voice"), token);
    public Task<ApiResult<MyVoiceView>> SaveVoiceModesAsync(IReadOnlyList<string> modes, CancellationToken token = default) =>
        SendAsync<MyVoiceView>(new HttpRequestMessage(HttpMethod.Put, "api/me/voice/modes") { Content = JsonContent.Create(new VoiceModesUpdate(modes)) }, token);
    public Task<ApiResult<MyVoiceView>> SaveVoiceTextAsync(string? text, CancellationToken token = default) =>
        SendAsync<MyVoiceView>(new HttpRequestMessage(HttpMethod.Put, "api/me/voice/text") { Content = JsonContent.Create(new VoiceTextUpdate(text)) }, token);

    /// <summary>A full mode gallery replacement. Legacy callers choose no main; use PlaceModePhotosAsync for an explicit main.</summary>
    public Task<ApiResult<MyPhotosView>> PlacePhotosAsync(string scope, IReadOnlyList<Guid> ids, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Put, "api/me/photos/placement") { Content = JsonContent.Create(new PhotoPlacementUpdate(scope, ids)) }, cancellationToken);

    public Task<ApiResult<MyPhotosView>> PlaceModePhotosAsync(string mode, IReadOnlyList<Guid> ids, Guid? mainMediaId, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Put, "api/me/photos/placement") { Content = JsonContent.Create(new PhotoPlacementUpdate(mode, ids, mainMediaId)) }, cancellationToken);

    /// <summary>#231: private albums (8 for Premium, otherwise 4; 10 photos each).</summary>
    public Task<ApiResult<MyPhotosView>> CreateAlbumAsync(string name, IReadOnlyList<string> modes, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Post, "api/me/photos/albums") { Content = JsonContent.Create(new PhotoAlbumCreate(name, modes)) }, cancellationToken);

    public Task<ApiResult<MyPhotosView>> UpdateAlbumAsync(Guid id, string name, IReadOnlyList<string> modes, IReadOnlyList<Guid> photos, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Put, $"api/me/photos/albums/{id}") { Content = JsonContent.Create(new PhotoAlbumUpdate(name, modes, photos)) }, cancellationToken);

    public Task<ApiResult<MyPhotosView>> DeleteAlbumAsync(Guid id, CancellationToken cancellationToken = default) =>
        SendAsync<MyPhotosView>(new HttpRequestMessage(HttpMethod.Delete, $"api/me/photos/albums/{id}"), cancellationToken);

    /// <summary>#231: "Receive explicit media" per mode (ID Verified only).</summary>
    public Task<ApiResult<ExplicitMediaSettings>> ExplicitMediaAsync(CancellationToken cancellationToken = default) =>
        SendAsync<ExplicitMediaSettings>(new HttpRequestMessage(HttpMethod.Get, "api/me/explicit-media"), cancellationToken);

    public Task<ApiResult<ExplicitMediaSettings>> SetExplicitMediaAsync(string mode, bool receive, CancellationToken cancellationToken = default) =>
        SendAsync<ExplicitMediaSettings>(new HttpRequestMessage(HttpMethod.Put, "api/me/explicit-media") { Content = JsonContent.Create(new ExplicitMediaUpdate(mode, receive)) }, cancellationToken);

    private async Task<int> StatusAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await http.SendAsync(request, cancellationToken)) return (int)response.StatusCode;
    }

    public Task<ApiResult<MeetingSafetyDashboard>> MeetingSafetyAsync(CancellationToken token=default)=>SendAsync<MeetingSafetyDashboard>(new(HttpMethod.Get,"api/me/meeting-safety"),token);
    public Task<ApiResult<TrustedContactView>> AddTrustedContactAsync(TrustedContactAdd request,CancellationToken token=default)=>SendAsync<TrustedContactView>(new(HttpMethod.Post,"api/me/meeting-safety/contacts"){Content=JsonContent.Create(request)},token);
    public Task<ApiResult<Dictionary<string,bool>>> RemoveTrustedContactAsync(Guid id,CancellationToken token=default)=>SendAsync<Dictionary<string,bool>>(new(HttpMethod.Delete,$"api/me/meeting-safety/contacts/{id}"),token);
    public Task<ApiResult<Dictionary<string,bool>>> ResendTrustedContactAsync(Guid id,CancellationToken token=default)=>SendAsync<Dictionary<string,bool>>(new(HttpMethod.Post,$"api/me/meeting-safety/contacts/{id}/resend"),token);
    public Task<ApiResult<TrustedContactCompose>> TrustedContactComposeAsync(Guid id,CancellationToken token=default)=>SendAsync<TrustedContactCompose>(new(HttpMethod.Get,$"api/me/meeting-safety/contacts/{id}/compose"),token);
    public Task<ApiResult<MeetingSafetySessionView>> StartMeetingSafetyAsync(MeetingSafetyCreate request,CancellationToken token=default)=>SendAsync<MeetingSafetySessionView>(new(HttpMethod.Post,"api/me/meeting-safety/sessions"){Content=JsonContent.Create(request)},token);
    public Task<ApiResult<MeetingSafetySessionView>> MeetingSafetyActionAsync(Guid session,MeetingSafetyAction request,CancellationToken token=default)=>SendAsync<MeetingSafetySessionView>(new(HttpMethod.Post,$"api/me/meeting-safety/sessions/{session}/actions"){Content=JsonContent.Create(request)},token);

    private async Task<ApiResult<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await http.SendAsync(request, cancellationToken))
        {
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
                return new(status, await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                    ?? throw new InvalidOperationException("API returned an empty body."), null);
            var (code, restriction) = await ProblemAsync(response, cancellationToken);
            return new(status, default, code, null, restriction);
        }
    }

    /// <summary>The problem's code and, on a <c>403 restricted</c>, its paused feature and end date (D495); absent fields read as null.</summary>
    private static async Task<(string? Code, RestrictedFeatureProblem? Restriction)> ProblemAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json")) return (null, null);
        try
        {
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);
            var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (code != ProblemCodes.Restricted) return (code, null);
            var limit = root.TryGetProperty(RestrictedFeatureProblem.LimitField, out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            DateTimeOffset? until = root.TryGetProperty(RestrictedFeatureProblem.UntilField, out var u) && u.ValueKind == JsonValueKind.String && u.TryGetDateTimeOffset(out var at) ? at : null;
            return (code, new RestrictedFeatureProblem(limit, until));
        }
        catch (JsonException) { return (null, null); }
    }

    /// <summary>Issue 818 (D539): as SendAsync, and a refusal also carries the API's own wording (its title) in Detail.</summary>
    private async Task<ApiResult<T>> SendTitledAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using (request)
        using (var response = await http.SendAsync(request, cancellationToken))
        {
            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
                return new(status, await response.Content.ReadFromJsonAsync<T>(cancellationToken) ?? throw new InvalidOperationException("API returned an empty body."), null);
            if (response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json")) return new(status, default, null);
            try
            {
                using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
                var root = body.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return new(status, default, null);
                return new(status, default, root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null,
                    root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null);
            }
            catch (JsonException) { return new(status, default, null); }
        }
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentType?.MediaType is not ("application/problem+json" or "application/json")) return null;
        try
        {
            using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            return body.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
