/// <summary>
/// Privacy Notice 0.25 (D512, Q214 A/A, #775), effective 2 December 2026, legal approved on #775: the owner's bot handoff
/// sharing sentence still appears word for word straight after the chat location paragraph in "messages". 0.26 (D540, Q220.1 A)
/// replaced the 0.25 mode and retention sentences with ones that also cover messages sent while a request is open; those are
/// checked in PrivacyNotice026Checks, as are the version, status, acknowledgement key and hash. The 0.25 gate is unchanged.
/// </summary>
static class PrivacyNotice025Checks
{
    public const string Share = "If you ask a Swoovr bot to pass a question to our team, we share that question, your display name and which bot with our support staff so they can reply, and keep it for 90 days after it's resolved.";
    /// <summary>The 0.25 sentences that 0.26 replaced (kept here so the checks prove they are gone, not left beside the new ones).</summary>
    public const string Mode = "We also share the mode in which you asked the question, but not the rest of your bot conversation. Staff replies are labelled Swoovr team.";
    public const string Retention = "For bot handoffs, we delete the shared question text 90 days after the handoff is resolved or cancelled. We keep only counts, without question text, for 13 months.";

    public static void Run()
    {
        var all = Swoovr.Client.PrivacyNotice.Sections.ToDictionary(s => s.Id, s => s.Paragraphs.ToList());
        var section = all.Single(s => s.Value.Contains(Share));
        var at = section.Value.IndexOf(Share);
        if (at < 1 || !section.Value[at - 1].StartsWith("If you choose to share a location in a chat", StringComparison.Ordinal))
            throw new Exception("Privacy notice 0.25: the handoff sentence must follow the chat location paragraph, word for word");
        if (all.Values.Any(p => p.Contains(Mode) || p.Contains(Retention)))
            throw new Exception("Privacy notice 0.25: the mode and retention sentences were replaced in 0.26 (Q220.1 A) and must not remain");
        if (Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff("0.24, 30 November 2026", new(2027, 1, 1))
            || Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff("0.25, 2 December 2026", new(2026, 12, 1))
            || !Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff("0.25, 2 December 2026", new(2026, 12, 2))
            || !Swoovr.Contracts.PrivacyNoticeVersion.CoversBotHandoff(Swoovr.Contracts.PrivacyNoticeVersion.Current, new(2026, 12, 6)))
            throw new Exception("Privacy notice 0.25: bot handoff gate");
        Console.WriteLine("PASS: privacy notice 0.25 (handoff sharing sentence still word for word in 0.26; replaced sentences gone; gate).");
    }
}
