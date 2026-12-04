using Swoovr.Domain;

/// <summary>
/// Issue 573 (D547) without a database: share tokens round-trip, are one length whatever the mode (the mode can't be read
/// from the URL), and refuse another key, any altered character, a foreign label, expiry and garbage; who may share what;
/// and the Contracts copy of the lifetime.
/// </summary>
static class ProfileSharingChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Profile sharing check failed: " + what); checks++; }
        var key = ProfileSharePolicy.DeriveKey(Enumerable.Repeat((byte)7, 32).ToArray());
        var other = ProfileSharePolicy.DeriveKey(Enumerable.Repeat((byte)8, 32).ToArray());
        Expect(key.Length == 32 && !key.SequenceEqual(Enumerable.Repeat((byte)7, 32)), "derived key is 32 bytes and not the media key");
        var now = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var id = Guid.NewGuid();
        var lengths = new HashSet<int>();
        foreach (var mode in new[] { "dating", "friends", "activities", "business" })
        {
            var token = ProfileSharePolicy.Seal(key, id, mode, now + ProfileSharePolicy.Lifetime);
            lengths.Add(token.Length);
            Expect(token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), "URL-safe characters only");
            Expect(!token.Contains(id.ToString("N"), StringComparison.OrdinalIgnoreCase) && !token.Contains(mode), "neither the id nor the mode is readable");
            Expect(ProfileSharePolicy.Open(key, token, now) == (id, mode), "round trip in " + mode);
            Expect(ProfileSharePolicy.Open(key, token, now + ProfileSharePolicy.Lifetime - TimeSpan.FromSeconds(1)) == (id, mode), "works until the end");
            Expect(ProfileSharePolicy.Open(key, token, now + ProfileSharePolicy.Lifetime) is null, "expired at the end");
            Expect(ProfileSharePolicy.Open(other, token, now) is null, "another key refuses it");
            for (var i = 0; i < token.Length; i++)
            {
                var swapped = token[i] == 'A' ? 'B' : 'A';
                var altered = token[..i] + swapped + token[(i + 1)..];
                Expect(ProfileSharePolicy.Open(key, altered, now) is null, $"altered character {i} refused");
            }
        }
        Expect(lengths.SetEquals([ProfileSharePolicy.TokenLength]), "one token length for every mode");
        Expect(ProfileSharePolicy.Seal(key, id, "friends", now.AddDays(7)) != ProfileSharePolicy.Seal(key, id, "friends", now.AddDays(7)), "a fresh nonce every time");
        foreach (var bad in new string?[] { null, "", "abc", new string('A', ProfileSharePolicy.TokenLength), new string('A', ProfileSharePolicy.TokenLength - 1) + "=", new string('/', ProfileSharePolicy.TokenLength) })
            Expect(ProfileSharePolicy.Open(key, bad, now) is null, "garbage refused");
        Expect(Throws(() => ProfileSharePolicy.Seal(key, id, "Dating", now)) && Throws(() => ProfileSharePolicy.Seal(key, id, new string('a', 17), now))
            && Throws(() => ProfileSharePolicy.Seal(new byte[16], id, "friends", now)), "bad mode or key refused when sealing");
        // Who may share what (DEFAULT, D547): your own in any mode; someone else's in any mode except Dating.
        foreach (var mode in new[] { "dating", "friends", "activities", "business" }) Expect(ProfileSharePolicy.MayShare(mode, own: true), "own " + mode);
        Expect(!ProfileSharePolicy.MayShare("dating", own: false) && ProfileSharePolicy.MayShare("friends", false) && ProfileSharePolicy.MayShare("activities", false)
            && ProfileSharePolicy.MayShare("business", false), "someone else's: not Dating");
        Expect(ProfileSharePolicy.Lifetime == TimeSpan.FromDays(Swoovr.Contracts.ProfileShareWire.LifetimeDays) && ProfileSharePolicy.Lifetime == TimeSpan.FromDays(7), "7 days, the same in Contracts");
        Console.WriteLine($"PASS: {checks} profile sharing checks (issue 573, D547).");
    }

    private static bool Throws(Action action) { try { action(); return false; } catch (ArgumentException) { return true; } }
}
