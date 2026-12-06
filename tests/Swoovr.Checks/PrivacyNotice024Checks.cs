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
        // From 0.26 (D540) the version, status, acknowledgement key and hash are checked in the latest revision's checks (PrivacyNotice027Checks); 0.24's wording stays.
        if (Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview("0.23, 29 November 2026", new(2027, 1, 1))
            || Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview("0.24, 30 November 2026", new(2026, 11, 29))
            || !Swoovr.Contracts.PrivacyNoticeVersion.CoversNameReview(Swoovr.Contracts.PrivacyNoticeVersion.Current, new(2026, 12, 6)))
            throw new Exception("Privacy notice 0.24: name review gate");
        Console.WriteLine("PASS: privacy notice 0.24 (name review sentence still word for word in 0.27; gate).");
    }
}
