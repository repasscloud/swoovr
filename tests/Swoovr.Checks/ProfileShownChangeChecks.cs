using Swoovr.Domain;

/// <summary>Issue 568 (D436, PR 582 review): "Profile updated" moves only when the profile as shown changes.</summary>
static class ProfileShownChangeChecks
{
    public static void Run()
    {
        static void Check(string label, bool ok) { if (!ok) throw new Exception("Profile shown change: " + label); }
        var t0 = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        static string P(string id) => $$"""{"id":"{{id}}","sha256":"h{{id}}","isMain":false}""";
        static string M(string id) => $$"""{"id":"{{id}}","sha256":"h{{id}}","isMain":true}""";
        static string Mode(string main, string photos, string about = "null", bool share = false) =>
            $$"""{"enabled":true,"visible":true,"shownName":"Fictional","modeAbout":{{about}},"shareCoreAbout":{{(share ? "true" : "false")}},"shownAbout":{{about}},"intentions":[],"mainPhoto":{{main}},"photos":[{{photos}}]}""";
        ProfileVersion V(string mode, int day, string json) => new() { ModeId = mode, CapturedAt = t0.AddDays(day), ContentJson = json };
        string[] friends = ["friends"], both = ["dating", "friends"];

        // The main photo leads and isn't repeated, so reordering [A, B] to [B, A] behind main A shows the same gallery.
        var reorder = new[] { V("friends", 0, Mode(M("a"), P("a") + "," + P("b"))), V("friends", 5, Mode(M("a"), P("b") + "," + P("a"))) };
        Check("reorder behind the main photo", ProfileShownChange.Last(reorder, friends, "friends", false) == t0);
        // A photo already shown by an earlier mode isn't shown again, so moving it in a later mode changes nothing.
        var duplicate = new[] { V("dating", 0, Mode("null", P("a"))), V("friends", 0, Mode("null", P("a") + "," + P("b"))), V("friends", 5, Mode("null", P("b") + "," + P("a"))) };
        Check("a repeat in a later mode", ProfileShownChange.Last(duplicate, both, "dating", false) == t0);
        Check("but it shows on its own view", ProfileShownChange.Last(duplicate, friends, "friends", false) == t0.AddDays(5));
        // Another mode's main photo isn't shown; the viewed mode's is.
        var main = new[] { V("dating", 0, Mode("null", "")), V("friends", 0, Mode(M("a"), P("a") + "," + P("b"))), V("friends", 5, Mode(M("b"), P("a") + "," + P("b"))) };
        Check("another mode's main photo", ProfileShownChange.Last(main, both, "dating", false) == t0);
        Check("the viewed mode's main photo", ProfileShownChange.Last(main, friends, "friends", false) == t0.AddDays(5));
        // A setting nobody sees (Share my About behind the mode's own words).
        var consent = new[] { V("friends", 0, Mode("null", "", "\"Words\"")), V("friends", 5, Mode("null", "", "\"Words\"", share: true)) };
        Check("a hidden consent", ProfileShownChange.Last(consent, friends, "friends", false) == t0);
        // The core text picture counts only while it is what's shown; an unshown mode never counts.
        var core = new[] { V("friends", 0, Mode("null", "")), V("core", 3, """{"displayName":"Fictional","about":"x","pictureText":"Hi"}"""), V("dating", 4, Mode("null", P("z"))) };
        Check("text picture shown", ProfileShownChange.Last(core, friends, "friends", true) == t0.AddDays(3));
        Check("text picture hidden, unshown mode", ProfileShownChange.Last(core, friends, "friends", false) == t0);
        // Issue 835 (D542): only the member's own changes move it. A staff removal still changes what's shown, so the member's
        // next change is compared with the profile as it then stood, but the staff moment never counts.
        ProfileVersion By(ProfileVersion v, ProfileChangeOrigin? origin) { v.Origin = origin; return v; }
        var staff = new[] { By(V("friends", 0, Mode(M("a"), P("a") + "," + P("b"))), null), By(V("friends", 5, Mode(M("a"), P("a"))), ProfileChangeOrigin.Staff) };
        Check("a staff removal", ProfileShownChange.Last(staff, friends, "friends", false) == t0);
        Check("a system change", ProfileShownChange.Last([staff[0], By(V("friends", 6, Mode(M("a"), P("a"))), ProfileChangeOrigin.System)], friends, "friends", false) == t0);
        var after = staff.Append(By(V("friends", 9, Mode(M("a"), P("a") + "," + P("c"))), ProfileChangeOrigin.Member)).ToArray();
        Check("the member's next change", ProfileShownChange.Last(after, friends, "friends", false) == t0.AddDays(9));
        var withDetails = Mode("null", "").TrimEnd('}') + ",\"details\":[{\"detail\":\"height\",\"values\":[\"170 cm\"]}]}";
        var details = new[] { V("friends", 0, Mode("null", "")), V("friends", 4, withDetails) };
        Check("published details are shown", ProfileShownChange.Last(details, friends, "friends", false) == t0.AddDays(4));

        // D542: what stamps the member's own "public content updated" time.
        static string Hidden(string json) => json.Replace("\"visible\":true", "\"visible\":false");
        Check("first visible version", ProfileShownChange.Meaningful("friends", null, Mode("null", P("a")), true));
        Check("no change", !ProfileShownChange.Meaningful("friends", Mode("null", P("a")), Mode("null", P("a")), true));
        Check("a hidden mode's edit", !ProfileShownChange.Meaningful("friends", Hidden(Mode("null", "")), Hidden(Mode("null", "", "\"New\"")), true));
        Check("turning a mode off", !ProfileShownChange.Meaningful("friends", Mode("null", ""), Hidden(Mode("null", "", "\"New\"")), true));
        Check("a hidden consent", !ProfileShownChange.Meaningful("friends", Mode("null", "", "\"Words\""), Mode("null", "", "\"Words\"", share: true), true));
        Check("a reorder the gallery hides (main A, [A, B] to [B, A])", !ProfileShownChange.Meaningful("friends", Mode(M("a"), P("a") + "," + P("b")), Mode(M("a"), P("b") + "," + P("a")), true));
        Check("a reorder the gallery shows", ProfileShownChange.Meaningful("friends", Mode("null", P("a") + "," + P("b")), Mode("null", P("b") + "," + P("a")), true));
        Check("a main-photo flag only", !ProfileShownChange.Meaningful("friends", Mode("null", P("a")), Mode("null", P("a").Replace("false", "true")), true));
        Check("new About", ProfileShownChange.Meaningful("friends", Mode("null", ""), Mode("null", "", "\"New\""), true));
        Check("a photo added", ProfileShownChange.Meaningful("friends", Mode("null", P("a")), Mode("null", P("a") + "," + P("b")), true));
        Check("details", ProfileShownChange.Meaningful("friends", details[0].ContentJson, details[1].ContentJson, true));
        Check("core text picture", ProfileShownChange.Meaningful("core", "{\"displayName\":\"F\",\"about\":\"x\"}", "{\"displayName\":\"F\",\"about\":\"x\",\"pictureText\":\"Hi\"}", true));
        Check("core About alone (it shows through the modes)", !ProfileShownChange.Meaningful("core", "{\"displayName\":\"F\",\"about\":\"x\"}", "{\"displayName\":\"F\",\"about\":\"y\"}", true));

        // PR 912 review: the text picture counts only where it shows; a photo's public caption counts.
        Check("core text picture behind photos", !ProfileShownChange.Meaningful("core", "{\"displayName\":\"F\",\"about\":\"x\"}", "{\"displayName\":\"F\",\"about\":\"x\",\"pictureText\":\"Hi\"}", false));
        static string Captioned(string id, string caption) => $$"""{"id":"{{id}}","sha256":"h{{id}}","isMain":false,"caption":{{caption}}}""";
        Check("a caption edit", ProfileShownChange.Meaningful("friends", Mode("null", Captioned("a", "\"Old\"")), Mode("null", Captioned("a", "\"New\"")), false));
        Check("a caption edit moves the viewer's band", ProfileShownChange.Last([V("friends", 0, Mode("null", Captioned("a", "null"))), V("friends", 3, Mode("null", Captioned("a", "\"Hi\"")))], friends, "friends", false) == t0.AddDays(3));

        // D542: the bands, whole UTC days, never a date; reminders once per stale update.
        var now = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        Check("no band without an update", ProfileFreshness.Band(null, now) is null);
        Check("bands", ProfileFreshness.Band(now, now) == ProfileFreshness.Month && ProfileFreshness.Band(now.AddDays(-31), now) == ProfileFreshness.Month
            && ProfileFreshness.Band(now.AddDays(-32), now) == ProfileFreshness.ThreeMonths && ProfileFreshness.Band(now.AddDays(-92), now) == ProfileFreshness.ThreeMonths
            && ProfileFreshness.Band(now.AddDays(-93), now) == ProfileFreshness.SixMonths && ProfileFreshness.Band(now.AddDays(-183), now) == ProfileFreshness.SixMonths
            && ProfileFreshness.Band(now.AddDays(-184), now) == ProfileFreshness.Older);
        Check("the hour of an edit never shows", ProfileFreshness.Band(now.AddDays(-31).AddHours(-8), now) == ProfileFreshness.Month);
        var stale = new MemberProfile { PublicContentUpdatedAt = now.AddDays(-180), OnboardingCompletedAt = now.AddDays(-400) };
        Check("due at the reminder age", ProfileFreshness.ReminderBasis(stale, now, 180) == now.AddDays(-180));
        Check("not before", ProfileFreshness.ReminderBasis(new MemberProfile { PublicContentUpdatedAt = now.AddDays(-179) }, now, 180) is null);
        Check("off at 0", ProfileFreshness.ReminderBasis(stale, now, 0) is null);
        Check("never for a bot", ProfileFreshness.ReminderBasis(new MemberProfile { Bot = true, PublicContentUpdatedAt = now.AddDays(-400) }, now, 180) is null);
        Check("falls back to the end of the profile steps", ProfileFreshness.ReminderBasis(new MemberProfile { OnboardingCompletedAt = now.AddDays(-200) }, now, 180) == now.AddDays(-200));
        Check("one key per update", ProfileFreshness.Dedupe(now) == ProfileFreshness.Dedupe(now) && ProfileFreshness.Dedupe(now) != ProfileFreshness.Dedupe(now.AddDays(1)));
        Check("an update after a reminder settles it", ProfileFreshness.Handled(now, now.AddMinutes(1)) && !ProfileFreshness.Handled(now, now.AddDays(-1)) && !ProfileFreshness.Handled(now, null));
        var basis = now.AddDays(-200);
        Check("PR 912 review round 6: an update after the reminder's basis settles it, whatever the clocks read",
            ProfileFreshness.Handled(now, now.AddMinutes(-1), ProfileFreshness.Dedupe(basis)) && !ProfileFreshness.Handled(now, basis, ProfileFreshness.Dedupe(basis))
            && ProfileFreshness.BasisOf(ProfileFreshness.Dedupe(basis)) == basis && ProfileFreshness.BasisOf("profile-review:x") is null && ProfileFreshness.BasisOf(null) is null);
        var labels = new[] { ProfileFreshness.Month, ProfileFreshness.ThreeMonths, ProfileFreshness.SixMonths, ProfileFreshness.Older }.Select(Swoovr.Client.ProfileFreshnessText.Label).ToList();
        Check("the words", labels.SequenceEqual(["Profile updated in the last month", "Profile updated in the last 3 months", "Profile updated in the last 6 months", "Profile updated more than 6 months ago"])
            && Swoovr.Client.ProfileFreshnessText.Label(null) is null && Swoovr.Client.ProfileFreshnessText.Label("2026-12-04") is null);
        Check("never a claim that photos are recent", !labels.Any(l => l!.Contains("photo", StringComparison.OrdinalIgnoreCase)) && Swoovr.Client.ProfileFreshnessText.Meaning.Contains("doesn't say when any photo was taken"));
        Console.WriteLine("PASS profile shown change: gallery as shown (lead main photo, each photo once), hidden settings and modes ignored; D542 member-only stamps, bands and reminders.");
    }
}
