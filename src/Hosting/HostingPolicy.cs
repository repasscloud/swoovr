using System.Net;
using System.Text;
namespace Swoovr.Hosting;

public enum HostKind { Api,Web,Admin }
/// <summary>Server-only linked source: fixed diagnostics contain names/codes, never configured values. Provider factories remain authoritative.</summary>
public static class HostingPolicy
{
    public static IReadOnlyList<string> Validate(HostKind host,string environment,IReadOnlyDictionary<string,string?> configuration,bool serving=true,string? notice=null,DateOnly? today=null)
    {
        if(string.Equals(environment,"Development",StringComparison.OrdinalIgnoreCase))return [];
        var errors=new List<string>();string? Read(string key)=>configuration.GetValueOrDefault(key);bool Has(string key)=>!string.IsNullOrWhiteSpace(Read(key));
        void Require(string key){if(!Has(key))errors.Add("required:"+key);}
        bool Flag(string key,bool fallback=false){var text=Read(key);if(text is null)return fallback;if(bool.TryParse(text,out var value))return value;errors.Add("invalid-boolean:"+key);return fallback;}
        void Url(string key,bool required=true){if(!Has(key)&&!required)return;if(!SecureUrl(Read(key)))errors.Add("unsafe-url:"+key);}
        void Choice(string key,string expected){if(Read(key)!=expected)errors.Add("required-choice:"+key);}
        void Base64(string key,int minimum=32){try{var bytes=Convert.FromBase64String(Read(key)??"");if(bytes.Length<minimum||minimum==32&&bytes.Length!=32)errors.Add("invalid-key:"+key);}catch(FormatException){errors.Add("invalid-key:"+key);}}
        void Ring(string prefix,int maximum=255,bool longKey=false)
        {
            var entries=configuration.Where(p=>p.Key.StartsWith(prefix+":",StringComparison.OrdinalIgnoreCase)&&p.Value is not null).ToArray();
            if(entries.Length==0){errors.Add("required:"+prefix);return;}
            foreach(var entry in entries){var suffix=entry.Key[(prefix.Length+1)..];if(!int.TryParse(suffix,out var version)||version<1||version>maximum){errors.Add("invalid-key-version:"+prefix);continue;}try{var bytes=Convert.FromBase64String(entry.Value!);if(longKey?bytes.Length<32:bytes.Length!=32)errors.Add("invalid-key:"+prefix);}catch(FormatException){errors.Add("invalid-key:"+prefix);}}
        }
        if(string.IsNullOrWhiteSpace(environment))errors.Add("environment-required");
        if(!Enum.IsDefined(host))errors.Add("host-kind-required");
        foreach(var key in new[]{"Staff:LocalPasswords","Prototype:Enabled","Evidence:HoldCheckUnavailable","DetailedErrors"})if(Flag(key))errors.Add("development-only:"+key);
        foreach(var key in new[]{"Media:Screening:Simulate","Media:Publication:BarrierDirectory","Media:Publication:BarrierStage","Media:Preservation:Fault"})if(Has(key))errors.Add("development-only:"+key);
        if(!Flag("Keycloak:RequireHttpsMetadata",true))errors.Add("https-metadata-required");
        if(!Flag("Media:Screening:RequireKnownContentCheck",true))errors.Add("known-content-check-required");
        foreach(var pair in new[]{("Sms:Provider","simulated"),("Push:Provider","simulated"),("Media:Store","local")})if(Read(pair.Item1)==pair.Item2)errors.Add("development-only:"+pair.Item1);
        // The Mailpit sink delivers nothing: allowed on UAT while a provider is being verified, never in Production (#316).
        var uat=string.Equals(environment,"Uat",StringComparison.OrdinalIgnoreCase);
        foreach(var key in new[]{"Email:Provider","Sms:Provider"})if(Read(key)=="mailpit"&&!uat)errors.Add("uat-only:"+key);
        if(Read("Email:Provider")=="smtp"&&!Has("Email:Smtp:Username"))errors.Add("development-only:Email:Provider");
        // D577 (issue 792; was D566): paid billing may be switched on in UAT, where StripeSettings accepts test keys only. It isn't approved
        // anywhere else hosted (B127, B130). Stripe is the only provider.
        var billing=Flag("Billing:Enabled");
        if(billing&&!uat)errors.Add("not-approved:Billing:Enabled");
        if(Has("Billing:Provider")&&Read("Billing:Provider")!="stripe")errors.Add("unknown:Billing:Provider");
        if(!serving)return errors.Distinct(StringComparer.Ordinal).ToArray();
        Url("Hosting:PublicOrigin");
        if(Uri.TryCreate(Read("Hosting:PublicOrigin"),UriKind.Absolute,out var origin)&&(origin.AbsolutePath!="/"||origin.Query.Length>0||origin.Fragment.Length>0))errors.Add("public-origin-required");
        var hosts=(Read("AllowedHosts")??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(hosts.Length==0||hosts.Any(h=>h.Contains('*'))||origin is null||!hosts.Contains(origin.Host,StringComparer.OrdinalIgnoreCase))errors.Add("explicit-allowed-hosts-required");
        var networks=(Read("Hosting:TrustedProxyNetworks")??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(networks.Length==0||networks.Any(n=>!IPNetwork.TryParse(n,out var network)||network.PrefixLength==0))errors.Add("trusted-proxy-networks-required");
        if(host is HostKind.Web or HostKind.Admin)
        {
            Url("Api:BaseUrl");Url("Keycloak:Authority");Require("Keycloak:ClientId");Require("Keycloak:ClientSecret");
            var realm=host==HostKind.Web?"swoovr-members":"swoovr-staff";
            if(!Uri.TryCreate(Read("Keycloak:Authority"),UriKind.Absolute,out var authority)||authority.AbsolutePath.TrimEnd('/')!="/realms/"+realm)errors.Add("hosted-authority-realm-required");
            return errors.Distinct(StringComparer.Ordinal).ToArray();
        }
        Require("ConnectionStrings:Swoovr");Url("Keycloak:BaseUrl");
        // Half a set-up would take a payment it never hears about, so the serving API needs all of it.
        if(billing&&uat){foreach(var key in new[]{"SecretKey","PublishableKey","WebhookSecret"})Require("Billing:Stripe:"+key);Url("Billing:ReturnOrigin");}
        foreach(var realm in new[]{"Members","Venues","Staff"})if(Read("Keycloak:"+realm+"Realm")!="swoovr-"+realm.ToLowerInvariant())errors.Add("hosted-realm:Keycloak:"+realm+"Realm");
        Require("Keycloak:StaffSsoAlias");Require("MemberAdmin:ClientId");Require("MemberAdmin:ClientSecret");
        foreach(var key in new[]{"Phone:Required","Retention:Worker","Media:Screening:Worker"})if(!Flag(key,true))errors.Add("required-enabled:"+key);
        Require("Email:From");
        switch(Read("Email:Provider"))
        {
            case "postmark":Require("Email:Postmark:ServerToken");break;
            case "twilio":Require("Email:Twilio:KeySid");Require("Email:Twilio:KeySecret");break;
            case "smtp":foreach(var key in new[]{"Host","Port","Username","Password"})Require("Email:Smtp:"+key);
                if(Read("Email:Smtp:Host") is "127.0.0.1" or "localhost" or "mailpit")errors.Add("hosted-smtp-relay-required");break;
            case "mailersend":Require("Email:MailerSend:ApiToken");break;
            case "mailpit" when uat:Require("Mailpit:Host");break;
            case "mailpit":break;
            default:errors.Add("required-choice:Email:Provider");break;
        }
        if(Has("Sms:Twilio:BaseUrl")&&Uri.TryCreate(Read("Sms:Twilio:BaseUrl"),UriKind.Absolute,out var smsUri)&&!(smsUri.Scheme=="https"&&smsUri.AbsolutePath=="/"&&(smsUri.Host=="api.twilio.com"||smsUri.Host.StartsWith("api.",StringComparison.Ordinal)&&smsUri.Host.EndsWith(".twilio.com",StringComparison.Ordinal))))errors.Add("twilio-api-origin-required");
        if(Read("Sms:Provider")=="mailpit"){if(uat)Require("Mailpit:Host");}
        else{Choice("Sms:Provider","twilio");foreach(var key in new[]{"AccountSid","From"})Require("Sms:Twilio:"+key);Url("Sms:Twilio:BaseUrl",false);
            // Issue 315: a restricted API key (both parts, SK… SID) or the Auth Token.
            if(Has("Sms:Twilio:ApiKeySid")||Has("Sms:Twilio:ApiKeySecret")){Require("Sms:Twilio:ApiKeySecret");var sid=Read("Sms:Twilio:ApiKeySid");if(!(sid is{Length:34}&&sid.StartsWith("SK",StringComparison.Ordinal)&&sid[2..].All(Uri.IsHexDigit)))errors.Add("invalid-key:Sms:Twilio:ApiKeySid");}
            else Require("Sms:Twilio:AuthToken");}
        var push=Read("Push:Provider")??"disabled";if(push is not("disabled" or "providers"))errors.Add("unknown:Push:Provider");
        if(push=="providers"&&!Flag("Push:Apns:Enabled")&&!Flag("Push:Fcm:Enabled"))errors.Add("push-platform-required");
        Choice("Media:Store","r2");foreach(var key in new[]{"Bucket","AccessKeyId","SecretAccessKey"})Require("Media:R2:"+key);Url("Media:R2:Endpoint");
        // Photo screening runs beside the API on a private container network (UAT: http://image-moderation:8080) or behind
        // HTTPS. Either way it needs its key: the service is never reachable without one.
        if(!SecureUrl(Read("Media:Screening:BaseUrl"))&&!PrivateServiceUrl(Read("Media:Screening:BaseUrl")))errors.Add("unsafe-url:Media:Screening:BaseUrl");
        if(Encoding.UTF8.GetByteCount(Read("Media:Screening:ApiKey")??"")<32)errors.Add("invalid-key:Media:Screening:ApiKey");
        foreach(var key in new[]{"ApiKey","WorkflowId","WebhookSecret"})Require("Didit:"+key);Url("Didit:BaseUrl",false);
        // Issue 438: where Didit sends the member back. Without it UAT members were returned to localhost.
        Url("Didit:Callbacks:Web");
        // Issue 488 (D413): staff open members' ID documents only once the notice that says so is in force, and only from named hosts.
        if(Flag("Didit:IdImages:Enabled"))
        {
            // D414: UAT is private and holds only the owner's own ID, so it may run first; with no host set it uses Didit's image bucket (#709, D484).
            if(!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversIdReview(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))errors.Add("notice-required:Didit:IdImages:Enabled");
            if(!uat)Require("Didit:IdImages:Hosts");
            foreach(var name in (Read("Didit:IdImages:Hosts")??"").Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                if(Uri.CheckHostName(name)!=UriHostNameType.Dns||!name.Contains('.')||name.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase))errors.Add("unsafe-host:Didit:IdImages:Hosts");
        }
        // D427 (#530): Photo Verified only once the notice that describes the evidence photo (0.22) is in force. DEFAULT (as
        // D414): private UAT may run it first to test with the owner's own photos.
        if(Flag("Verification:PhotoVerified:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversPhotoVerification(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Verification:PhotoVerified:Enabled");
        // D473/D474 (#663): restricted profile details only once Privacy Notice 0.23 is in force. DEFAULT (as D414): private UAT
        // may run them first with synthetic data; production stays off until the normal release approval.
        if(Flag("Profiles:RestrictedDetails:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversRestrictedDetails(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Profiles:RestrictedDetails:Enabled");
        // D473 part 2 (#663 §2): intimate details have their own flag, under the same rule (notice 0.23; private UAT first).
        if(Flag("Profiles:IntimateDetails:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversRestrictedDetails(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Profiles:IntimateDetails:Enabled");
        // D485 (Q203, #705): staff view the name from the ID check in a name-only review only once notice 0.24 is in force.
        // Private UAT runs it as D414 does (the only ID there is the owner's).
        if(Flag("Verification:NameReviewIdCheck:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Verification:NameReviewIdCheck:Enabled");
        // D512 (Q214 A, #775): bot handoff shares a member's question with staff only once notice 0.25 is in force. Local and UAT
        // run it as D321 does.
        if(Flag("Bots:Handoff:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Bots:Handoff:Enabled");
        // D527 (#860, Q220): follow-up messages in an open bot request reach staff only once a notice that says so is in force.
        // Local and UAT run it as D321 does.
        if(Flag("Bots:Handoff:Conversation:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffConversation(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Bots:Handoff:Conversation:Enabled");
        // D556 (#893, Q224.1/224.2 A): photos in an open bot request reach staff only once notice 0.27 (in force from 6 December
        // 2026, D553), which says so, is in force. Local and UAT run it as D321 does.
        if(Flag("Bots:Handoff:Photos:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoffPhotos(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Bots:Handoff:Photos:Enabled");
        // D517 (Q212 A, #758): report images only once the notice revision that mentions them (0.27, from 6 December 2026, D553) is in force. Local and UAT
        // run them as D321 does.
        if(Flag("Reports:Attachments:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversReportImages(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Reports:Attachments:Enabled");
        // D525 (Q208, Q219, #449): voice introductions only once the notice revision that mentions them is in force. Local and UAT
        // run them as D321 does.
        if(Flag("Profiles:Voice:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversVoiceIntroductions(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Profiles:Voice:Enabled");
        // D539 (issue 818, Q222): social links and websites only once a notice revision that describes them is in force. Local
        // and UAT run them as D321 does.
        if(Flag("Profiles:SocialLinks:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversSocialLinks(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Profiles:SocialLinks:Enabled");
        // D543 (issue 839, Q226): private post-meet-up feedback that Trust & Safety can read only once a notice revision that
        // describes it is in force (0.26 says it appears only in the member's own features). Local and UAT run it as D321 does.
        if(Flag("Meetups:Feedback:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversMeetupFeedback(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Meetups:Feedback:Enabled");
        // D544 (issue 830, Q227): recent-activity bands and activity filters only once a notice revision that describes them is
        // in force (0.26 describes online status only). Local and UAT run them as D321 does.
        if(Flag("Explore:Activity:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversActivity(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Explore:Activity:Enabled");
        // D545 (issue 831, Q228): inactivity reminders only once a notice revision that describes them is in force. Local and
        // UAT run them as D321 does.
        if(Flag("Notifications:Inactivity:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversInactivityReminders(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Notifications:Inactivity:Enabled");
        // D546 (issue 836, Q229): staff-requested Photo Verified reverification (a grace period, then the badge ends) only once a
        // notice revision that says so is in force. Local and UAT run it as D321 does.
        if(Flag("Verification:PhotoVerified:Reverification:Enabled")&&!uat&&!Swoovr.Contracts.PrivacyNoticeVersion.CoversPhotoReverification(notice??Swoovr.Contracts.PrivacyNoticeVersion.Current,today??DateOnly.FromDateTime(DateTime.UtcNow)))
            errors.Add("notice-required:Verification:PhotoVerified:Reverification:Enabled");
        foreach(var key in new[]{"Moderation:EscalationEmail","Moderation:EscalationBackupEmail"})Require(key);
        // D336 (#221): production always scans support attachments before they can be downloaded; never switched off.
        if(!Flag("Attachments:Scanning:Enabled",true))errors.Add("required-enabled:Attachments:Scanning:Enabled");
        if(!Flag("Attachments:Scanning:Worker",true))errors.Add("required-enabled:Attachments:Scanning:Worker");
        Require("Attachments:Scanning:ClamAv:Host");
        // D337 (#224): a configured helpdesk needs its retention identity, so tickets don't outlive their retention periods.
        if(Has("Ticketing:Zammad:BaseUrl"))Require("Ticketing:Zammad:RetentionToken");
        // Issue 407: founder1 is read as hex (FounderKey); a non-hex value used to pass here and was silently ignored.
        if(FounderKey(Read("Founders:Secrets:1")) is null)errors.Add("invalid-key:Founders:Secrets:1");
        if(Encoding.UTF8.GetByteCount(Read("Phone:CodeKey")??"")<32)errors.Add("invalid-key:Phone:CodeKey");
        Ring("Bans:HmacKeys",int.MaxValue,longKey:true);Ring("ContactHistory:Keys");Base64("ContactHistory:LookupKey");Ring("Evidence:Keys");Ring("IdentityStore:Keys");Base64("IdentityStore:HmacKey");Ring("Push:TokenKeys",int.MaxValue);Base64("Push:TokenLookupKey");
        // Issues 405/406: hosted APIs never rely on the founder1 fallback (DATA-KEYS.md), so these explicit keys must exist.
        // Without Media:LinkKey no photo link can be signed: member photos stay blank and staff can't reveal review photos.
        Base64("Media:LinkKey");Ring("Location:Keys");if(Encoding.UTF8.GetByteCount(Read("Accounts:HoldKey")??"")<32)errors.Add("invalid-key:Accounts:HoldKey");
        foreach(var feature in new[]{"MeetingSafety","TextHarm"})if(Flag(feature+":Enabled"))
        {if(!Flag(feature+":Worker",true))errors.Add("required-enabled:"+feature+":Worker");if(feature=="MeetingSafety")Url("MeetingSafety:PublicBaseUrl");}
        return errors.Distinct(StringComparer.Ordinal).ToArray();
    }
    /// <summary>A founder secret (`Founders:Secrets:{version}`): hex of at least 32 bytes, else null. Founders.ReadSecrets uses the same rule.</summary>
    public static byte[]? FounderKey(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;
        try{var bytes=Convert.FromHexString(value.Trim());return bytes.Length>=32?bytes:null;}
        catch(FormatException){return null;}
    }
    /// <summary>
    /// A container on the same private network, by its single-label service name and an explicit port (for example
    /// http://image-moderation:8080). Never loopback, a dotted (routable) name, an IP address, credentials, a path or a query.
    /// </summary>
    public static bool PrivateServiceUrl(string? value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="http"||uri.HostNameType!=UriHostNameType.Dns||uri.Host.Contains('.')||uri.IsLoopback||uri.IsDefaultPort)return false;
        if(uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0||uri.AbsolutePath!="/")return false;
        return !uri.Host.Equals("localhost",StringComparison.OrdinalIgnoreCase)&&!uri.Host.Equals("mailpit",StringComparison.OrdinalIgnoreCase);
    }
    public static bool SecureUrl(string? value)
    {
        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.IsLoopback||uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0)return false;
        return !uri.Host.Equals("mailpit",StringComparison.OrdinalIgnoreCase)&&!uri.Host.EndsWith(".localhost",StringComparison.OrdinalIgnoreCase)&&!uri.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase)&&!uri.AbsolutePath.Split('/').Any(s=>s.EndsWith("-dev",StringComparison.OrdinalIgnoreCase));
    }
}
