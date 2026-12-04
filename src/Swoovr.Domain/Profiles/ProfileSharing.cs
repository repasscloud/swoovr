using System.Security.Cryptography;
using System.Text;

namespace Swoovr.Domain;

/// <summary>
/// Issue 573 (D547): private profile sharing. A share link carries one opaque token: the profile's public id, the mode it
/// was shared in and an expiry, encrypted and authenticated with AES-GCM under a server key. Nothing in the URL can be read
/// without the key (the mode is padded to a fixed length, so the token's length doesn't give it away either), and nothing
/// is stored. The token is the same for everyone who receives it; it grants nothing by itself. The link opens only for a
/// signed-in member who can already see that profile in that mode (ProfileEndpoints.OpensAsync, D448); everyone else gets
/// the same "not available" answer.
/// </summary>
public static class ProfileSharePolicy
{
    /// <summary>DEFAULT (D547): a link works for 7 days after it is made.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    /// <summary>The key derivation label: the share key is HMAC-SHA256(media link key, this label), never the media key itself.</summary>
    public const string KeyPurpose = "swoovr:profile-share:v1";

    /// <summary>The length of every token: 92 base64url characters, whichever mode it holds.</summary>
    public const int TokenLength = 92;

    private const byte Version = 1;
    private const int ModeBytes = 16, NonceBytes = 12, TagBytes = 16, PlainBytes = 1 + 16 + 8 + ModeBytes;
    private static readonly byte[] Associated = Encoding.ASCII.GetBytes(KeyPurpose);

    /// <summary>
    /// DEFAULT (D547): a member may share their own profile in any mode they have on and visible, and someone else's profile
    /// in any mode they can see it in except Dating. Passing on another person's dating profile is left out: who a member
    /// is seeing in Dating is theirs to tell, not a link to forward.
    /// </summary>
    public static bool MayShare(string modeId, bool own) => own || modeId != ConnectionModeIds.Dating;

    /// <summary>The share key, derived from the media link key with its own label (32 bytes).</summary>
    public static byte[] DeriveKey(byte[] linkKey) => HMACSHA256.HashData(linkKey, Associated);

    public static string Seal(byte[] key, Guid publicId, string modeId, DateTimeOffset expires)
    {
        var mode = Encoding.ASCII.GetBytes(modeId);
        if (key.Length != 32) throw new ArgumentException("The share key must be 32 bytes.", nameof(key));
        if (mode.Length is 0 or > ModeBytes || modeId.Any(c => c is < 'a' or > 'z')) throw new ArgumentException("Unknown mode.", nameof(modeId));
        var plain = new byte[PlainBytes];
        plain[0] = Version;
        publicId.TryWriteBytes(plain.AsSpan(1, 16));
        BitConverter.TryWriteBytes(plain.AsSpan(17, 8), expires.ToUnixTimeSeconds());
        if (!BitConverter.IsLittleEndian) plain.AsSpan(17, 8).Reverse();
        mode.CopyTo(plain.AsSpan(25));
        var token = new byte[NonceBytes + PlainBytes + TagBytes];
        RandomNumberGenerator.Fill(token.AsSpan(0, NonceBytes));
        using var aes = new AesGcm(key, TagBytes);
        aes.Encrypt(token.AsSpan(0, NonceBytes), plain, token.AsSpan(NonceBytes, PlainBytes), token.AsSpan(NonceBytes + PlainBytes), Associated);
        return Base64Url(token);
    }

    /// <summary>The profile and mode in a token, or null when it is malformed, altered, sealed with another key or expired.</summary>
    public static (Guid PublicId, string ModeId)? Open(byte[] key, string? token, DateTimeOffset now)
    {
        if (key.Length != 32 || token is not { Length: TokenLength } || token.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))) return null;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/')); } // 69 bytes: no padding
        catch (FormatException) { return null; }
        if (bytes.Length != NonceBytes + PlainBytes + TagBytes) return null;
        var plain = new byte[PlainBytes];
        try
        {
            using var aes = new AesGcm(key, TagBytes);
            aes.Decrypt(bytes.AsSpan(0, NonceBytes), bytes.AsSpan(NonceBytes, PlainBytes), bytes.AsSpan(NonceBytes + PlainBytes), plain, Associated);
        }
        catch (CryptographicException) { return null; }
        if (plain[0] != Version) return null;
        var seconds = plain.AsSpan(17, 8).ToArray();
        if (!BitConverter.IsLittleEndian) Array.Reverse(seconds);
        if (DateTimeOffset.FromUnixTimeSeconds(BitConverter.ToInt64(seconds)) <= now) return null;
        var mode = Encoding.ASCII.GetString(plain.AsSpan(25).TrimEnd((byte)0));
        if (mode.Length == 0 || mode.Any(c => c is < 'a' or > 'z')) return null;
        return (new Guid(plain.AsSpan(1, 16)), mode);
    }

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
