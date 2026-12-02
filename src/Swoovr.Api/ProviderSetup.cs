using Microsoft.Extensions.DependencyInjection.Extensions;
using Swoovr.Api.Accounts;
using Swoovr.Api.Auth;
using Swoovr.Api.Places;
using Swoovr.Domain;
using Swoovr.Infrastructure.Identity;
using Swoovr.Infrastructure.Messaging;
using Swoovr.Infrastructure.Verification;

namespace Swoovr.Api;

/// <summary>
/// Outside services shared by the host and the operator commands: Didit (D147) and the members realm's
/// service-account client for account deletion (D169), both from configuration only (locally .local/docker.env).
/// </summary>
public static class ProviderSetup
{
    public static IServiceCollection AddSwoovrProviders(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(Policies.ApprovedPolicyCatalogue.Current());
        var didit = new DiditOptions(configuration["Didit:ApiKey"], configuration["Didit:WorkflowId"],
            configuration["Didit:WebhookSecret"], new Uri(configuration["Didit:BaseUrl"] ?? "https://verification.didit.me/"));
        services.AddSingleton(didit);
        services.AddHttpClient<IIdVerificationProvider, DiditClient>(http => http.Timeout = TimeSpan.FromSeconds(15));
        // Issue 488 (D413): signed image links must reach no log and follow no redirect.
        services.AddSingleton(new DiditImageOptions(configuration.GetValue("Didit:IdImages:Enabled", false), DiditImageOptions.FromConfiguration(configuration["Didit:IdImages:Hosts"])));
        services.AddHttpClient<IIdImageSource, DiditIdImages>(http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        var keycloak = configuration.GetSection("Keycloak").Get<KeycloakOptions>() ?? new KeycloakOptions();
        services.AddSingleton(new IdentityAdminOptions(keycloak.BaseUrl, keycloak.MembersRealm,
            configuration["MemberAdmin:ClientId"] ?? "swoovr-api-accounts", configuration["MemberAdmin:ClientSecret"]));
        services.AddSingleton(new ContactPolicyContract(Swoovr.Contracts.ApiContract.Header,Swoovr.Contracts.ApiContract.Initial,
            keycloak.Issuer(keycloak.MembersRealm),configuration.GetValue("MemberAdmin:ContactRetirementEnabled",false)));
        services.AddHttpClient<IIdentityAdmin, KeycloakIdentityAdmin>(http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(()=>new SocketsHttpHandler{AllowAutoRedirect=false}).RemoveAllLoggers();
        services.AddSingleton(new StaffIdentityAdminOptions(keycloak.BaseUrl, keycloak.StaffRealm,
            configuration["StaffAdmin:ClientId"] ?? "swoovr-api-staff", configuration["StaffAdmin:ClientSecret"]));
        services.AddHttpClient<IStaffIdentityAdmin, KeycloakStaffIdentityAdmin>(http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddScoped<IIdentityDirectory>(provider => (IIdentityDirectory)provider.GetRequiredService<IIdentityAdmin>());
        services.AddScoped<IContactIdentityAdmin>(provider=>(IContactIdentityAdmin)provider.GetRequiredService<IIdentityAdmin>());
        services.AddScoped<AccountDeletion>();
        // Host-free smoke/simulation configurations deliberately have no persistence context.
        if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString("Swoovr")))
        {
            services.AddScoped<BannedIdentifierKeys>();
            services.AddScoped<BannedIdentifierRegistry>();
            services.AddScoped<RegistryExpiry>();
            services.AddScoped<RegistryDisposal>();
            services.AddScoped<RegistryPopulation>();
            services.AddScoped<EmailRetirementProcessor>();
            services.AddScoped<StaffConflictHistory>();
            services.AddScoped<Retention.SafetyRetention>();
            services.AddScoped<Retention.OperationalRetention>();
            services.AddScoped<Safety.MeetingSafetyStore>();
            services.AddScoped<Moderation.ContentRemovalService>();
            services.AddScoped<Notifications.PolicyNoticePublisher>();
            services.AddScoped<Notifications.PolicyNoticeRetention>();
            services.AddScoped<Profiles.RestrictedDetailRetention>();
            services.AddScoped<Policies.PolicyAcceptanceService>();services.AddScoped<Policies.PrivacyNoticeService>();
            services.AddScoped<Analytics.BetaJourneyRecorder>();
            services.AddScoped<Analytics.BetaScorecardQuery>();
            services.AddScoped<Analytics.BetaJourneyRetention>();
            services.AddScoped<Bots.BotHandoffRetention>();
            services.AddScoped<BetaInvitationDelivery>();
            services.AddScoped<AppearanceStore>();
            services.AddScoped<BetaEnrolmentRetention>();
            services.AddScoped<Moderation.ModerationTransparencyRecorder>();
            services.AddScoped<Moderation.ModerationInspectionRecorder>();
            services.AddScoped<Moderation.ModerationTransparencyQuery>();
            services.AddScoped<Moderation.ModerationTransparencyReports>();
            services.AddScoped<Moderation.ModerationTransparencyRetention>();
            var textRules=new TextHarmRules(configuration.GetValue("TextHarm:Enabled",false),configuration.GetValue("TextHarm:RepeatedMessages",5),configuration.GetValue("TextHarm:BulkRecipients",10));
            if(!textRules.Valid)throw new InvalidOperationException("Invalid text review thresholds.");
            services.AddSingleton(textRules);services.AddSingleton<ITextHarmDetector,BoundedTextHarmDetector>();
            services.AddScoped<Moderation.TextHarmProcessor>();services.AddScoped<Moderation.TextHarmCandidateReviewService>();services.AddScoped<Moderation.TextHarmQueue>();services.AddScoped<Moderation.TextHarmRetention>();
            services.AddScoped<Safety.MeetingSafetyContactVerification>();
            services.AddScoped<Safety.MeetingSafetySchedule>();
            services.AddScoped<Safety.MeetingSafetyDelivery>();
            services.AddScoped<Safety.MeetingSafetyRetention>();
            services.AddScoped<Recovery.BackupBundle>();
            services.AddScoped<Recovery.RestoreReconciliation>();
            services.AddScoped<Retention.MessageRetention>();
            // D337 (#224): helpdesk retention runs inside the same hourly retention run and `retention purge`.
            services.TryAddScoped<Ticketing.TicketingActorFactory>();
            services.AddScoped<Ticketing.HelpdeskRetention>();
            // D349, #281: the Home City check job needs the database (the worker and `location home-city-check`).
            services.AddScoped<Swoovr.Api.Travel.HomeCityCheckJob>();
            // Issue 188 (D420): sensitive safety reports to the helpdesk.
            services.AddScoped<Moderation.SafetyHandoffJob>();
            services.AddScoped<Retention.RetentionJobs>();
        }
        services.AddScoped<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor, Retention.PreservationSaveInterceptor>();
        services.AddScoped<PhoneKeys>();
        services.AddScoped<ContactHistoryKeys>();
        services.AddScoped<Swoovr.Api.Travel.LocationKeys>();
        // D349, #281: accepted readings feed the Home City check's daily outcomes.
        services.AddScoped<Swoovr.Api.Travel.IAcceptedReadingObserver, Swoovr.Api.Travel.HomeCityDayRecorder>();

        services.AddScoped<EmailRetirementCommands>();
        // D189: legal holds and the evidence store (keys from configuration, else derived from the founder secret).
        services.AddScoped<Swoovr.Api.Evidence.EvidenceKeys>();
        services.AddScoped<Swoovr.Api.Evidence.EvidencePreservation>();
        // D191: the verified identity store and its keys.
        services.AddScoped<Swoovr.Api.Verification.IdentityKeys>();
        services.AddScoped<Swoovr.Api.Verification.VerifiedIdentityStore>();
        // #89: security alerts and key rotation.
        services.AddScoped<Swoovr.Api.Security.SecurityAlerts>();
        services.AddScoped<Swoovr.Api.Security.KeyRotation>();
        services.AddSwoovrSms(configuration);
        // D523 (issue 821): Google Maps place previews for staff; off unless GoogleMaps__Enabled and a key are set.
        services.AddSwoovrGooglePlaces(configuration);
        // D210: credentials are configuration secrets, never a fallback trigger. Provider HTTP logging is removed:
        // APNs puts the token in its path; neither URI, payload nor authorization header may reach normal logs.
        services.AddHttpClient("swoovr-push", http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddSingleton<IPushSender>(provider => PushProviders.Create(configuration,
            provider.GetRequiredService<IHostEnvironment>().IsDevelopment(),
            provider.GetRequiredService<IHttpClientFactory>().CreateClient("swoovr-push"),
            provider.GetRequiredService<Swoovr.Infrastructure.Email.IEmailSender>(), TimeProvider.System));
        services.AddScoped<Swoovr.Api.Notifications.PushKeys>();
        services.AddScoped<Swoovr.Api.Notifications.Notifier>();
        return services;
    }
}
