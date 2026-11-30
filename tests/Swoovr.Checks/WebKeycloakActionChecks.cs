extern alias WebHost;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using MemberSignIn = WebHost::Swoovr.Web.Auth.MemberSignIn;

/// <summary>
/// Issue 180, #193 and #87 (D496): the web's Keycloak application-initiated actions. Credential changes and the sign-in
/// email change force a fresh interactive sign-in (`max_age=0`, `prompt=login`); other actions and unknown values don't.
/// </summary>
static class WebKeycloakActionChecks
{
    public static void Run()
    {
        var count = 0; void Expect(bool ok, string name) { if (!ok) throw new Exception("web Keycloak action: " + name); count++; }
        string Authorize(string action)
        {
            var message = new OpenIdConnectMessage { IssuerAddress = "https://id.example.invalid/realms/swoovr-members/protocol/openid-connect/auth", ClientId = "swoovr-web" };
            MemberSignIn.ApplyKeycloakAction(message, action);
            return message.CreateAuthenticationRequestUrl();
        }
        foreach (var action in new[] { "UPDATE_EMAIL", "CONFIGURE_TOTP", "CONFIGURE_RECOVERY_AUTHN_CODES" })
        {
            var url = Authorize(action);
            Expect(url.Contains("kc_action=" + action, StringComparison.Ordinal), action + " is forwarded");
            Expect(url.Contains("max_age=0", StringComparison.Ordinal) && url.Contains("prompt=login", StringComparison.Ordinal), action + " forces a fresh sign-in");
        }
        Expect(MemberSignIn.KeycloakActions["email"] == "UPDATE_EMAIL" && MemberSignIn.FreshSignInActions.Contains(MemberSignIn.KeycloakActions["email"]), "the email action is the fresh-sign-in UPDATE_EMAIL");
        var password = Authorize("UPDATE_PASSWORD");
        Expect(password.Contains("kc_action=UPDATE_PASSWORD", StringComparison.Ordinal) && !password.Contains("max_age", StringComparison.Ordinal), "password change keeps its own Keycloak re-authentication");
        var unknown = Authorize("delete_account");
        Expect(!unknown.Contains("kc_action", StringComparison.Ordinal) && !unknown.Contains("max_age", StringComparison.Ordinal), "an action off the allow-list is ignored");
        Console.WriteLine($"PASS web Keycloak actions: {count} checks (email change and credential setup force a fresh sign-in).");
    }
}
