/// <summary>
/// Privacy Notice 0.24 (D485, Q203 A, #705), effective 30 November 2026: the name-review sentence the owner chose appears word for
/// word in "identity", straight after the date-of-birth review paragraph. Version, status, acknowledgement key and hash match.
/// </summary>
static class PrivacyNotice024Checks
{
    public const string NameReview = "If the name on your Swoovr account doesn't match the name on your ID, a Swoovr administrator may view the name from your ID check result, to complete your verification. The same safeguards apply.";

    public static void Run()
    {
        var identity = Swoovr.Client.PrivacyNotice.Sections.Single(s => s.Id == "identity").Paragraphs.ToList();
        var at = identity.IndexOf(NameReview);
        if (at < 1 || !identity[at - 1].StartsWith("If the date of birth on your Swoovr account doesn't match your ID", StringComparison.Ordinal))
            throw new Exception("Privacy notice 0.24: the name-review sentence must follow the date of birth review paragraph, word for word");
        if (Swoovr.Client.PrivacyNotice.Version != "0.24, 30 November 2026" || Swoovr.Client.PrivacyNotice.StatusLabel != "Privacy notice — approved 30 November 2026.")
            throw new Exception("Privacy notice 0.24: version or status");
        if (Swoovr.Contracts.PrivacyNoticeVersion.ContentSha256 != Swoovr.Client.PrivacyNoticeText.Hash())
            throw new Exception("Privacy notice 0.24: PrivacyNoticeVersion.ContentSha256 must be " + Swoovr.Client.PrivacyNoticeText.Hash());
        if (Swoovr.Contracts.PrivacyNoticeVersion.AcknowledgementKey != "privacy-0.24")
            throw new Exception("Privacy notice 0.24: acknowledgement key");
        if (Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview("0.23, 29 November 2026", new(2027, 1, 1))
            || Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview("0.24, 30 November 2026", new(2026, 11, 29))
            || !Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview(Swoovr.Contracts.PrivacyNoticeVersion.Current, new(2026, 11, 30)))
            throw new Exception("Privacy notice 0.24: name review gate");
        Console.WriteLine("PASS: privacy notice 0.24 (name review sentence word for word; version, status, key, hash and gate).");
    }
}
