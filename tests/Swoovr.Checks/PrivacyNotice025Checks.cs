/// <summary>
/// Privacy Notice 0.25 (D512, Q214 A/A, #775), effective 2 December 2026, legal approved on #775: the owner's bot handoff
/// sentences appear word for word, the sharing ones straight after the chat location paragraph in "messages" and the retention
/// one straight after the support records paragraph in "retention". Version, status, acknowledgement key, hash and gate match.
/// </summary>
static class PrivacyNotice025Checks
{
    public const string Share = "If you ask a Swoovr bot to pass a question to our team, we share that question, your display name and which bot with our support staff so they can reply, and keep it for 90 days after it's resolved.";
    public const string Mode = "We also share the mode in which you asked the question, but not the rest of your bot conversation. Staff replies are labelled Swoovr team.";
    public const string Retention = "For bot handoffs, we delete the shared question text 90 days after the handoff is resolved or cancelled. We keep only counts, without question text, for 13 months.";

    public static void Run()
    {
        var all = Swoovr.Client.PrivacyNotice.Sections.ToDictionary(s => s.Id, s => s.Paragraphs.ToList());
        var section = all.Single(s => s.Value.Contains(Share));
        var at = section.Value.IndexOf(Share);
        if (at < 1 || !section.Value[at - 1].StartsWith("If you choose to share a location in a chat", StringComparison.Ordinal)
            || at + 1 >= section.Value.Count || section.Value[at + 1] != Mode)
            throw new Exception("Privacy notice 0.25: the handoff sentences must follow the chat location paragraph, word for word");
        var kept = all.Single(s => s.Value.Contains(Retention)).Value;
        var r = kept.IndexOf(Retention);
        if (r < 1 || !kept[r - 1].StartsWith("Customer support records are retained", StringComparison.Ordinal))
            throw new Exception("Privacy notice 0.25: the handoff retention sentence must follow the support records paragraph, word for word");
        if (Swoovr.Client.PrivacyNotice.Version != "0.25, 2 December 2026" || Swoovr.Client.PrivacyNotice.StatusLabel != "Privacy notice — approved 2 December 2026.")
            throw new Exception("Privacy notice 0.25: version or status");
        if (Swoovr.Contracts.PrivacyNoticeVersion.ContentSha256 != Swoovr.Client.PrivacyNoticeText.Hash())
            throw new Exception("Privacy notice 0.25: PrivacyNoticeVersion.ContentSha256 must be " + Swoovr.Client.PrivacyNoticeText.Hash());
        if (Swoovr.Contracts.PrivacyNoticeVersion.AcknowledgementKey != "privacy-0.25")
            throw new Exception("Privacy notice 0.25: acknowledgement key");
        if (Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff("0.24, 30 November 2026", new(2027, 1, 1))
            || Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff("0.25, 2 December 2026", new(2026, 12, 1))
            || !Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff(Swoovr.Contracts.PrivacyNoticeVersion.Current, new(2026, 12, 2)))
            throw new Exception("Privacy notice 0.25: bot handoff gate");
        Console.WriteLine("PASS: privacy notice 0.25 (bot handoff sentences word for word; version, status, key, hash and gate).");
    }
}
