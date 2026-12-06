using Swoovr.Client;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// Notification rules (#49; policy §10): blocked, barred or deleted people never cause one; a barred recipient gets account
/// notices only; switches, muted modes and quiet hours stop pushes and emails but not the centre; messages are never
/// emailed; lock screens stay private by default and emails always do.
/// </summary>
static class NotificationChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Notification check failed: " + what); checks++; }
        NotificationFacts Facts(NotificationKind kind = NotificationKind.Request, bool active = true, bool barred = false, bool actor = true, bool allowed = true,
            bool on = true, bool muted = false, bool quiet = false, bool push = true, bool email = true, bool online = false, bool? modeEmailOff = null) =>
            new(kind, active, barred, actor, allowed, on, muted, quiet, push, email, online, modeEmailOff ?? muted);
        var send = NotificationPolicy.Send;

        // Who may cause or receive one.
        Expect(NotificationPolicy.Decide(Facts()) == new NotificationDecision(true, send, send), "a request from an allowed member goes everywhere");
        Expect(NotificationPolicy.Decide(Facts(allowed: false)) == NotificationDecision.None, "a blocked, barred or deleted sender causes nothing at all");
        Expect(NotificationPolicy.Decide(Facts(active: false)) == NotificationDecision.None, "nothing reaches an account pending deletion or deleted");
        Expect(NotificationPolicy.Decide(Facts(barred: true)) == NotificationDecision.None, "a barred recipient hears about nobody");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Account, barred: true, actor: false)).Centre, "but still gets account notices");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Travel, actor: false)).Centre, "reminders need no other person");

        // Switches, muted modes and quiet hours stop channels, not the centre.
        Expect(NotificationPolicy.Decide(Facts(on: false)) == new NotificationDecision(true, NotificationPolicy.Off, NotificationPolicy.Off), "a kind switched off still lists");
        Expect(NotificationPolicy.Decide(Facts(muted: true)) == new NotificationDecision(true, NotificationPolicy.Off, NotificationPolicy.Off), "a muted mode still lists");
        Expect(NotificationPolicy.Decide(Facts(quiet: true)) == new NotificationDecision(true, NotificationPolicy.Quiet, NotificationPolicy.Quiet), "quiet hours hold pushes and emails");
        Expect(NotificationPolicy.Decide(Facts(push: false)).Push == NotificationPolicy.Off && NotificationPolicy.Decide(Facts(push: false)).Email == send, "push and email are separate");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Account, actor: false, on: false, muted: true)).Push == send, "account notices can't be switched off");
        // D516 (#817, owner): a chat message to someone online makes nothing (no centre item, no push); anything else still does.
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Message, online: true)) == NotificationDecision.None, "no message notification while the recipient is online");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Message)).Centre, "an offline recipient still gets it");
        Expect(NotificationPolicy.Decide(Facts(online: true)) == new NotificationDecision(true, send, send), "online changes nothing for requests");
        var sessions = new Swoovr.Api.Connections.MessagesConnections();
        var someone = Guid.NewGuid();
        sessions.Add("c1", new(someone, DateTimeOffset.UtcNow, null, () => { }));
        Expect(sessions.IsOnline(someone) && !sessions.IsOnline(Guid.NewGuid()), "online means a live messaging connection");
        sessions.Remove("c1");
        Expect(!sessions.IsOnline(someone), "and stops when it closes");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Message)).Email == NotificationPolicy.NotForKind, "messages are never emailed");
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Account, actor: false)).Email == NotificationPolicy.NotForKind, "account notices keep D135's own email");
        // D454 (#530): a Photo Verified decision is a centre item only (no push or email), like a photo decision.
        { var pv = NotificationPolicy.Decide(Facts(NotificationKind.PhotoVerified, actor: false)); Expect(pv.Centre && pv.Push == NotificationPolicy.NotForKind && pv.Email == NotificationPolicy.NotForKind, "Photo Verified decisions: centre only"); }
        Expect(NotificationPolicy.Decide(Facts(NotificationKind.Connection)).Email == send && NotificationPolicy.Decide(Facts(NotificationKind.Travel, actor: false)).Email == send,
            "connections and travel reminders may be emailed");
        var defaults = new NotificationSettings();
        Expect(defaults is { Messages: true, Requests: true, Connections: true, Travel: true, Push: true, Email: true, PrivatePreviews: true, ChatPhotos: true, QuietFrom: null },
            "defaults: everything on, private previews, no quiet hours, photos accepted");
        Expect(NotificationPolicy.KindOn(new NotificationSettings { Requests = false }, NotificationKind.Request) == false
            && NotificationPolicy.KindOn(new NotificationSettings { Requests = false }, NotificationKind.Account), "per-kind switches");

        // Quiet hours, including across midnight.
        TimeOnly T(int h, int m = 0) => new(h, m);
        Expect(NotificationPolicy.InQuietHours(T(22), T(7), T(23, 30)) && NotificationPolicy.InQuietHours(T(22), T(7), T(6, 59)), "22:00–07:00 covers the night");
        Expect(!NotificationPolicy.InQuietHours(T(22), T(7), T(7)) && !NotificationPolicy.InQuietHours(T(22), T(7), T(12)), "and ends at 07:00");
        Expect(NotificationPolicy.InQuietHours(T(13), T(14), T(13, 30)) && !NotificationPolicy.InQuietHours(T(13), T(14), T(14)), "a daytime window");
        Expect(!NotificationPolicy.InQuietHours(T(9), T(9), T(9)) && !NotificationPolicy.InQuietHours(null, T(9), T(9)), "equal or missing ends mean none");
        var adelaideNight = new NotificationSettings { QuietFrom = T(22), QuietUntil = T(7), TimeZone = "Australia/Adelaide" };
        Expect(NotificationPolicy.InQuietHours(adelaideNight, new DateTimeOffset(2026, 10, 28, 13, 0, 0, TimeSpan.Zero)), "23:30 in Adelaide (UTC+10:30) is quiet");
        Expect(!NotificationPolicy.InQuietHours(adelaideNight, new DateTimeOffset(2026, 10, 28, 2, 0, 0, TimeSpan.Zero)), "12:30 in Adelaide isn't");
        Expect(NotificationPolicy.Zone("Australia/Adelaide") is not null && NotificationPolicy.Zone("Mars/Base") is null && NotificationPolicy.Zone("") is null, "time zones are checked");

        // What a lock screen and an email may say.
        var (title, body) = NotificationPolicy.Push(NotificationKind.Message, true, "Fictional Ana", "Dating", "secret text", null);
        Expect(title == "Swoovr" && body == "You have a new message.", "private previews: no name or text");
        (title, body) = NotificationPolicy.Push(NotificationKind.Request, true, "Fictional Ana", "Dating", null, null);
        Expect(!(title + body).Contains("Ana") && !(title + body).Contains("Dating"), "private previews: no name or mode on a request");
        (title, body) = NotificationPolicy.Push(NotificationKind.Message, false, "Fictional Ana", null, "Hello\nthere " + new string('x', 100), null);
        Expect(title == "Fictional Ana" && body.StartsWith("Hello there") && body.Length == 80 && body.EndsWith('…'), "full previews show the name and 80 characters on one line");
        (_, body) = NotificationPolicy.Push(NotificationKind.Request, false, "Fictional Ana", "Dating", null, null);
        Expect(body == "Fictional Ana sent you a Dating request.", "full previews may name the mode");
        (_, body) = NotificationPolicy.Push(NotificationKind.Account, false, null, null, null, null);
        Expect(body == "There's a notice about your account.", "account notices never go into detail");
        foreach (var kind in new[] { NotificationKind.Request, NotificationKind.Connection, NotificationKind.Travel })
        {
            var (subject, text) = NotificationPolicy.Email(kind);
            Expect(subject == "Something new on Swoovr" && !text.Contains("Dating") && !text.Contains("Ana"), $"the {kind} email says only what kind of thing is waiting");
        }

        // Devices.
        Expect(NotificationPolicy.ValidPlatform("ios") && NotificationPolicy.ValidPlatform("android") && !NotificationPolicy.ValidPlatform("web") && !NotificationPolicy.ValidPlatform(null), "platforms");
        Expect(NotificationPolicy.ValidToken("simulated-abc") && !NotificationPolicy.ValidToken("") && !NotificationPolicy.ValidToken("a b")
            && !NotificationPolicy.ValidToken(new string('a', 513)) && !NotificationPolicy.ValidToken("tok\u0000"), "tokens are printable and bounded");

        // Shared wording.
        // Issue 472 (D397): the unread badge is hidden at 0 and before the count is known, and caps at "99+".
        Expect(NotificationText.Badge(null) is null && NotificationText.Badge(0) is null && NotificationText.Badge(-1) is null, "no badge at 0");
        Expect(NotificationText.Badge(1) == "1" && NotificationText.Badge(99) == "99" && NotificationText.Badge(100) == "99+" && NotificationText.Badge(4321) == "99+", "badge counts cap at 99+");
        var view = new NotificationSettingsView(true, true, true, true, true, true, true, "22:00", "07:00", "Australia/Adelaide", ["dating"], true, 1);
        Expect(NotificationText.Summary(view) == "Quiet 22:00–07:00 · 1 mode muted", "the settings summary");
        Expect(NotificationText.Update(view) is { QuietFrom: "22:00", MutedModes: ["dating"] }, "an update that keeps the settings");
        // #300 (D380): the limit round-trips, Off is 0 on the wire, and both clients say what the API says.
        Expect(view.UnansweredLimit == 0 && NotificationText.Update(view).UnansweredLimit == 0, "Off by default on the wire");
        Expect(NotificationText.Update(view with { UnansweredLimit = 5 }).UnansweredLimit == 5, "an update keeps the chosen limit");
        Expect(new NotificationSettingsUpdate(null, null, null, null, null, null, null, null, null, null, null, null).UnansweredLimit is null, "an older client's update omits it (kept)");
        Expect(MessageText.LimitChoices.Select(c => c.Value).SequenceEqual([0, .. MessagingPolicy.UnansweredLimits]) && MessageText.LimitChoices[0].Label == "Off", "the choices offered are Off, 3, 5 and 10");
        Expect(MessageText.AwaitingReply == Swoovr.Api.Connections.MessagingEndpoints.UnansweredLimitRefusal, "web, app and API share the neutral wording");
        Expect(!MessageText.AwaitingReply.Any(char.IsDigit) && !MessageText.LimitChoices.Any(c => c.Value > 0 && MessageText.AwaitingReply.Contains(c.Value.ToString())), "the refusal never names a number");
        var reply = new MessageView(Guid.NewGuid(), Guid.NewGuid(), false, "text", "hi", DateTimeOffset.UnixEpoch, false);
        Expect(MessageText.IsReply(reply) && MessageText.IsReply(reply with { Kind = "photo" }) && MessageText.IsReply(reply with { Kind = "meetup" }) && MessageText.IsReply(reply with { Kind = "location" }) && MessageText.IsReply(reply with { Kind = "album" }), "their text, photo, meet-up, location (#544) or shared album (PR 672 review) is a reply");
        Expect(!MessageText.IsReply(reply with { Mine = true }) && !MessageText.IsReply(reply with { Kind = "system" }) && !MessageText.IsReply(reply with { Kind = "farewell" }), "mine, system events and farewells aren't");
        Expect(NotificationText.Unread(0) == "No unread notifications" && NotificationText.Unread(2) == "2 unread", "unread wording");

        // Issue 835 (D542): profile review reminders follow their own switch, push and email, quiet hours, and never say more.
        {
            var reminder = NotificationPolicy.Decide(Facts(NotificationKind.ProfileReminder, actor: false));
            Expect(reminder == new NotificationDecision(true, send, send), "a review reminder may push and email");
            Expect(NotificationPolicy.Decide(Facts(NotificationKind.ProfileReminder, actor: false, quiet: true)) == new NotificationDecision(true, NotificationPolicy.Quiet, NotificationPolicy.Quiet), "quiet hours hold it");
            Expect(NotificationPolicy.Decide(Facts(NotificationKind.ProfileReminder, actor: false, barred: true)) == NotificationDecision.None, "never to a barred member");
            Expect(!NotificationPolicy.KindOn(new NotificationSettings { ProfileReminders = false }, NotificationKind.ProfileReminder)
                && NotificationPolicy.KindOn(new NotificationSettings(), NotificationKind.ProfileReminder), "its switch, on by default");
            foreach (var previews in new[] { true, false })
                Expect(NotificationPolicy.Push(NotificationKind.ProfileReminder, previews, "Fictional Ana", "Dating", "x", null) == ("Swoovr", ProfileFreshness.ReminderLine), "the same private line on every lock screen");
            var (reminderSubject, reminderText) = NotificationPolicy.Email(NotificationKind.ProfileReminder);
            Expect(reminderSubject == "Something new on Swoovr" && reminderText.Contains("a reminder to review your profile"), "its email says only that");
            Expect(!ProfileFreshness.ReminderLine.Contains("Dating") && !ProfileFreshness.ReminderLine.Contains("mode"), "it never names a mode");
            Expect(view.ProfileReminders && NotificationText.Update(view with { ProfileReminders = false }).ProfileReminders == false, "the switch round-trips");
            Expect(new NotificationSettingsUpdate(null, null, null, null, null, null, null, null, null, null, null, null).ProfileReminders is null, "an older client's update omits it (kept)");
            Expect(NotificationText.KindLabel("profileReminder") == "Your profile", "it files under Your profile");
        }

        // Issue 841 (D554): per-mode channels, the device's time zone, IANA ids and essential security.
        {
            var pushOnly = NotificationPolicy.Decide(Facts(muted: true, modeEmailOff: false));
            Expect(pushOnly == new NotificationDecision(true, NotificationPolicy.Off, send), "a mode's push off leaves its email on");
            var emailOnly = NotificationPolicy.Decide(Facts(muted: false, modeEmailOff: true));
            Expect(emailOnly == new NotificationDecision(true, send, NotificationPolicy.Off), "a mode's email off leaves its push on");
            Expect(NotificationPolicy.Decide(Facts(push: false, muted: false)).Push == NotificationPolicy.Off, "the global push switch wins over a mode that allows push");
            Expect(NotificationPolicy.Decide(Facts(email: false, modeEmailOff: false)).Email == NotificationPolicy.Off, "the global email switch wins too");
            Expect(NotificationPolicy.Decide(Facts(quiet: true, muted: false)).Push == NotificationPolicy.Quiet, "quiet hours still hold (no replay: recorded, never resent)");
            // A chat in two modes: a channel is off only when every mode connecting the pair has it off; the member hears once.
            var prefs = new Dictionary<string, (bool Push, bool Email)> { ["dating"] = (false, true), ["friends"] = (true, false) };
            string[] both = ["dating", "friends"];
            Expect(!NotificationPolicy.ChannelOff(both, m => !prefs[m].Push) && !NotificationPolicy.ChannelOff(both, m => !prefs[m].Email), "any mode allowing a channel is enough");
            Expect(NotificationPolicy.ChannelOff(["dating"], m => !prefs[m].Push) && !NotificationPolicy.ChannelOff([], _ => true), "one mode decides alone; no mode is never off");
            // Zones: the device's while following it, else the fixed one; invalid and Windows ids are refused.
            var follow = new NotificationSettings { QuietFrom = T(22), QuietUntil = T(7), TimeZone = "Australia/Adelaide", DeviceTimeZone = "Europe/London" };
            Expect(NotificationPolicy.EffectiveZone(follow).Id == "Europe/London", "quiet hours follow the device");
            Expect(NotificationPolicy.EffectiveZone(new NotificationSettings { TimeZone = "Asia/Kolkata", ZoneFollowsDevice = false, DeviceTimeZone = "Europe/London" }).Id == "Asia/Kolkata", "a fixed zone overrides the device");
            Expect(NotificationPolicy.EffectiveZone(new NotificationSettings { TimeZone = "Asia/Kolkata" }).Id == "Asia/Kolkata", "no device report yet: the fixed zone");
            Expect(NotificationPolicy.EffectiveZone(new NotificationSettings { TimeZone = "Asia/Kolkata", DeviceTimeZone = "Mars/Base" }).Id == "Asia/Kolkata", "an invalid device zone falls back");
            Expect(NotificationPolicy.Zone("Australia/Adelaide") is not null && NotificationPolicy.Zone("Mars/Base") is null && NotificationPolicy.Zone(new string('x', 65)) is null, "IANA ids; unknown or overlong refused");
            // PR 924 review: a Windows id stored as a fixed zone before D554 resolves to its IANA zone and is saved as IANA.
            Expect(NotificationPolicy.IanaId("AUS Central Standard Time") == "Australia/Darwin" && NotificationPolicy.IanaId("Eastern Standard Time") == "America/New_York", "a Windows id becomes its IANA zone");
            var legacy = new NotificationSettings { QuietFrom = T(22), QuietUntil = T(7), TimeZone = "Eastern Standard Time", ZoneFollowsDevice = false };
            Expect(NotificationPolicy.EffectiveZone(legacy).Id == "America/New_York", "a legacy Windows fixed zone keeps its quiet hours (no silent Adelaide fallback)");
            // 23:30 in London is quiet; the same instant in Adelaide (09:00) isn't.
            var instant = new DateTimeOffset(2026, 12, 6, 23, 30, 0, TimeSpan.Zero);
            Expect(NotificationPolicy.InQuietHours(follow, instant) && !NotificationPolicy.InQuietHours(new NotificationSettings { QuietFrom = T(22), QuietUntil = T(7), TimeZone = "Australia/Adelaide", ZoneFollowsDevice = false, DeviceTimeZone = "Europe/London" }, instant), "travel: the device's zone decides");
            // Non-hour offsets: Adelaide is UTC+10:30 in December, Kathmandu UTC+5:45.
            var kathmandu = new NotificationSettings { QuietFrom = T(22), QuietUntil = T(7), DeviceTimeZone = "Asia/Kathmandu" };
            Expect(NotificationPolicy.InQuietHours(kathmandu, new DateTimeOffset(2026, 12, 6, 16, 15, 0, TimeSpan.Zero)) && !NotificationPolicy.InQuietHours(kathmandu, new DateTimeOffset(2026, 12, 6, 16, 14, 0, TimeSpan.Zero)),
                "Kathmandu (+5:45): quiet from 22:00 local exactly");
            // DST: Adelaide moves 02:00 → 03:00 on 4 October 2026 (the gap) and 03:00 → 02:00 on 5 April 2026 (the overlap).
            var adelaide = new NotificationSettings { QuietFrom = T(2, 30), QuietUntil = T(3), DeviceTimeZone = "Australia/Adelaide" };
            Expect(!NotificationPolicy.InQuietHours(adelaide, new DateTimeOffset(2026, 10, 3, 16, 29, 0, TimeSpan.Zero)) && !NotificationPolicy.InQuietHours(adelaide, new DateTimeOffset(2026, 10, 3, 16, 30, 0, TimeSpan.Zero)), "a window inside the spring-forward gap never starts (01:59 then 03:00)");
            Expect(NotificationPolicy.InQuietHours(adelaide, new DateTimeOffset(2026, 4, 4, 16, 0, 0, TimeSpan.Zero)) && NotificationPolicy.InQuietHours(adelaide, new DateTimeOffset(2026, 4, 4, 17, 0, 0, TimeSpan.Zero)),
                "in the autumn overlap 02:30 happens twice and both are quiet");
            // Midnight-crossing quiet hours in the device zone.
            var night = new NotificationSettings { QuietFrom = T(23), QuietUntil = T(1), DeviceTimeZone = "Australia/Adelaide" };
            Expect(NotificationPolicy.InQuietHours(night, new DateTimeOffset(2026, 12, 6, 13, 0, 0, TimeSpan.Zero)) && !NotificationPolicy.InQuietHours(night, new DateTimeOffset(2026, 12, 6, 14, 30, 0, TimeSpan.Zero)),
                "23:00–01:00 crosses midnight in the device zone");
            // Essential security: no in-app kind, so account notices, reminders and announcements follow the member's settings.
            Expect(NotificationPolicy.EssentialSecurityKinds.Count == 0 && Enum.GetValues<NotificationKind>().All(k => !NotificationPolicy.EssentialSecurity(k)), "no in-app kind is essential security");
            Expect(new NotificationSettings().ZoneFollowsDevice, "new members follow their device");
            // PR 924 review: saving keeps channels for modes not shown (unavailable, or the mode list failed to load).
            var loaded = new Dictionary<string, ModeChannelsView> { ["dating"] = new("dating", false, true), ["business"] = new("business", false, false) };
            var saved = NotificationText.ChannelsToSave(loaded, ["dating", "friends"]).ToDictionary(c => c.Mode);
            Expect(saved.Count == 3 && saved["business"] == new ModeChannelsView("business", false, false) && saved["dating"] == loaded["dating"] && saved["friends"] == new ModeChannelsView("friends", true, true),
                "an unavailable mode's stored opt-out is sent back, shown modes default on");
            Expect(NotificationText.ChannelsToSave(loaded, []).Count == 2, "a failed mode list never becomes an empty replacement");
            // PR 924 review: a device that really is on UTC reports it; WebAssembly's UTC fallback alone does not.
            Expect(NotificationText.DeviceZone("UTC", "UTC", true) == "UTC" && NotificationText.DeviceZone("Etc/UTC", "UTC", true) == "Etc/UTC", "the browser's own UTC is reported");
            Expect(NotificationPolicy.Zone("UTC") is not null && NotificationPolicy.Zone("Etc/UTC") is not null, "the server accepts UTC as an IANA zone");
            Expect(NotificationText.DeviceZone(null, "UTC", true) is null && NotificationText.DeviceZone(" ", "UTC", true) is null, "only .NET's UTC fallback reports nothing");
            Expect(NotificationText.DeviceZone(null, "Europe/London", true) == "Europe/London" && NotificationText.DeviceZone(null, "Europe/London", false) is null, "without the browser, a real IANA local zone is used");
            Expect(NotificationText.DeviceZone("Australia/Adelaide", "UTC", true) == "Australia/Adelaide", "the browser wins over .NET's fallback");
        }
        Console.WriteLine($"PASS: notification rules ({checks} checks).");
    }
}
