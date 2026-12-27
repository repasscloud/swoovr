using Swoovr.Domain;

/// <summary>D562 (issue 944, B053, B128): the free founding Plus lasts three calendar months, with notice first. Pure rules.</summary>
static class FoundingPlusChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string what, bool condition) { if (!condition) throw new Exception($"Founding Plus: {what}"); count++; }
        var start = new DateTimeOffset(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2027, 2, 28, 9, 0, 0, TimeSpan.Zero);
        MemberProfile Founder(DateTimeOffset? endsAt = null, DateTimeOffset? from = null) => new() { FoundingMember = true, FounderPlace = 7, FoundingSince = start, FounderEntitlementFrom = from ?? start, FoundingPlusEndsAt = endsAt };

        Check("three calendar months, clamped to the month's last day", FoundingPlus.RecordedEnd(Founder()) == end);
        Check("the allocation time stands in for a missing start", FoundingPlus.RecordedEnd(new MemberProfile { FoundingMember = true, FoundingSince = start }) == end);
        Check("Plus until the moment before the end", FoundingPlus.Active(Founder(end), end.AddTicks(-1)));
        Check("no Plus from the end", !FoundingPlus.Active(Founder(end), end));
        Check("no Plus before its start", !FoundingPlus.Active(Founder(end), start.AddTicks(-1)));
        Check("no founding Plus without founding membership", !FoundingPlus.Active(new MemberProfile { FoundingPlusEndsAt = end }, start));
        Check("a founder from before D562 keeps Plus until noticed", FoundingPlus.Active(Founder(), end.AddMonths(2)));

        Check("nothing due eight days before", FoundingPlus.Due(Founder(end), end.AddDays(-8)) is null);
        Check("the 7-day notice", FoundingPlus.Due(Founder(end), end.AddDays(-7)) == (7, end));
        Check("the 1-day notice", FoundingPlus.Due(Founder(end), end.AddDays(-1)) == (1, end));
        Check("nothing due at the end", FoundingPlus.Due(Founder(end), end) is null);
        Check("nothing due without founding membership", FoundingPlus.Due(new MemberProfile { FoundingPlusEndsAt = end }, end.AddDays(-7)) is null);
        var late = end.AddMonths(2);
        Check("already past three months: seven more days from the notice", FoundingPlus.Due(Founder(), late) == (7, late.AddDays(7)));
        Check("no stored end, not due yet", FoundingPlus.Due(Founder(), end.AddDays(-8)) is null);
        Check("no stored end, noticed two days late: still seven days", FoundingPlus.Due(Founder(), end.AddDays(-5)) == (7, end.AddDays(2)));

        Check("the stored end is shown", FoundingPlus.ShownEnd(Founder(end.AddDays(3)), start) == end.AddDays(3));
        Check("the recorded end is shown before a notice", FoundingPlus.ShownEnd(Founder(), start) == end);
        Check("no past date is shown while Plus still runs", FoundingPlus.ShownEnd(Founder(), late) is null);

        var restored = new MemberProfile();
        FoundingPlus.Restore(restored, new FounderPlace { Place = 7, GrantedAt = start });
        Check("a restored founder keeps the place and dates", restored is { FoundingMember: true, FounderPlace: 7 } && restored.FoundingSince == start && restored.FounderEntitlementFrom == start);
        Check("a restore never restarts the free period", restored.FoundingPlusEndsAt == end && !FoundingPlus.Active(restored, late) && FoundingPlus.Due(restored, late) is null);

        var promised = new MemberProfile();
        FoundingPlus.Restore(promised, new FounderPlace { Place = 7, GrantedAt = start, PlusEndsAt = late.AddDays(5) });
        Check("a restore keeps an end already announced", promised.FoundingPlusEndsAt == late.AddDays(5) && FoundingPlus.Active(promised, late));

        Check("each notice has its own key", FoundingPlus.Dedupe(7) != FoundingPlus.Dedupe(1));
        var title = FoundingPlus.Title(end, end.AddDays(-7));
        Check("the notice gives the date, the plan after it and the badge", title.Contains("28 February 2027") && title.Contains("Swoovr Free") && title.Contains("badge"));
        Check("after the end it says ended", FoundingPlus.Title(end, end).Contains("ended on 28 February 2027"));

        var facts = new NotificationFacts(NotificationKind.FoundingPlusEnding, true, false, false, true, true, false, false, true, true);
        Check("the notice is pushed and emailed", NotificationPolicy.Decide(facts) is { Centre: true, Push: NotificationPolicy.Send, Email: NotificationPolicy.Send });
        Check("a suspended founder still gets the notice", NotificationPolicy.Decide(facts with { RecipientBarred = true }).Centre);
        Check("the member's email switch is respected", NotificationPolicy.Decide(facts with { EmailOn = false }).Email == NotificationPolicy.Off);
        Check("the push has its own line", NotificationPolicy.Push(NotificationKind.FoundingPlusEnding, false, null, null, null, null).Body.Contains("free Swoovr Plus"));
        Check("the email says what is waiting", NotificationPolicy.Email(NotificationKind.FoundingPlusEnding).Body.Contains("your free Swoovr Plus"));
        Console.WriteLine($"PASS: {count} founding Plus cases (D562).");
    }
}
