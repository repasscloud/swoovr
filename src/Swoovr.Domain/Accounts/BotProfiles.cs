namespace Swoovr.Domain;

public enum BotProfileError { None, DisplayNameRequired, DisplayNameTooLong, ControlCharacters, UnknownMode, UnknownMarket }

/// <summary>
/// D483 (#683, DEFAULT): an official bot profile an Admin creates in Admin → Bots. It is an ordinary members-realm account
/// and member profile with the bot flag on, keyed by an issuer no token can carry, so no one can ever sign in to it: the
/// API accepts only tokens from its configured Keycloak issuer, and no Keycloak user exists for it. Its subject is not a
/// Keycloak user id (not a GUID), so identity-provider calls for it never reach Keycloak. It shows only the bot badge and is
/// listed only in the connection modes and markets an Admin authorises (Q11 rules 47–49, D108, D125).
/// </summary>
public static class BotProfiles
{
    /// <summary>Never a URL: Keycloak issuers are https URLs, so a validated token can never resolve to a bot profile.</summary>
    public const string Issuer = "urn:swoovr:bot-profile";
    private const string SubjectPrefix = "bot-profile-";

    /// <summary>A fresh subject for a new bot profile, unique per account and deliberately not parseable as a GUID.</summary>
    public static string Subject(Guid accountId) => SubjectPrefix + accountId.ToString("N");

    /// <summary>True for an account created as a bot profile: it has no sign-in credentials and never will.</summary>
    public static bool WithoutSignIn(Account account) => account.Issuer == Issuer;

    /// <summary>
    /// The create form: a display name (the profile text limits, ProfileTextPolicy), and only known modes and markets.
    /// <see cref="BotMarket.Everywhere"/> means every open market. Empty lists are allowed: the bot is then listed nowhere.
    /// </summary>
    public static BotProfileError Check(string? displayName, IEnumerable<string>? modes, IEnumerable<string>? markets,
        IReadOnlyCollection<string> knownModes, IReadOnlyCollection<string> knownMarkets)
    {
        var name = ProfileTextPolicy.Clean(displayName);
        if (name is null) return BotProfileError.DisplayNameRequired;
        switch (ProfileTextPolicy.Check(name, null))
        {
            case ProfileTextError.ControlCharacters: return BotProfileError.ControlCharacters;
            case ProfileTextError.DisplayNameTooLong: return BotProfileError.DisplayNameTooLong;
        }
        if ((modes ?? []).Any(m => !knownModes.Contains(m))) return BotProfileError.UnknownMode;
        if ((markets ?? []).Any(m => m != BotMarket.Everywhere && !knownMarkets.Contains(m))) return BotProfileError.UnknownMarket;
        return BotProfileError.None;
    }
}
