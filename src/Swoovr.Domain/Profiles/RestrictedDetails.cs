using System.Security.Cryptography;
using System.Text.Json;

namespace Swoovr.Domain;

/// <summary>
/// D473 (#663, notice 0.23 "we protect stored restricted details … using encryption"): a restricted profile detail's value
/// at rest. It reuses the identity store keys (`IdentityStore:Keys`, DATA-KEYS.md) exactly as the date of birth history
/// does (DobChangePolicy): the existing AES-GCM envelope (a version byte, nonce, tag and ciphertext) around a payload that
/// names the account and the detail, so a sealed value copied to another member's row, or to another detail, never opens.
/// `keys rotate identity` re-seals these too. No new key, key store or derivation is introduced.
/// </summary>
public static class RestrictedDetailSeal
{
    private sealed record Payload(Guid AccountId, string Detail, string Value);

    public static byte[] Seal(Guid account, string detail, string canonicalJson, byte version, byte[] key) =>
        ContactHistoryPolicy.Encrypt(version, key, JsonSerializer.Serialize(new Payload(account, detail, canonicalJson)));

    /// <summary>The canonical JSON, or null when it can't be opened here (no such key version, tampered, or another row's).</summary>
    public static string? Open(Guid account, string detail, IReadOnlyDictionary<byte, byte[]> keys, byte[]? sealedValue)
    {
        if (sealedValue is not { Length: >= 30 } || !keys.ContainsKey(sealedValue[0])) return null;
        try
        {
            var data = JsonSerializer.Deserialize<Payload>(ContactHistoryPolicy.Decrypt(keys, sealedValue));
            return data is not null && data.AccountId == account && data.Detail == detail ? data.Value : null;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or ArgumentException or KeyNotFoundException) { return null; }
    }
}
