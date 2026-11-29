using Swoovr.Domain;

static class AccountPolicyChecks
{
    public static void Run()
    {
        var count = 0;
        void Check(string name, bool condition)
        {
            if (!condition) throw new Exception($"Account policy: {name}");
            count++;
        }

        // Email normalisation: case and whitespace only, never provider rewriting.
        Check("lower-cases and trims", EmailAddress.Normalise("  Ada.Example@Example.TEST ") == "ada.example@example.test");
        Check("keeps dots and plus tags", EmailAddress.Normalise("a.b+c@example.test") == "a.b+c@example.test");
        foreach (var bad in new[] { null, "", " ", "no-at", "@example.test", "a@", "a@b", "a@@example.test", "a b@example.test", "a\n@example.test" })
            Check($"rejects {bad ?? "null"}", EmailAddress.Normalise(bad) is null);

        // Age entry (owner, 23 October 2026, refining D40).
        var today = new DateOnly(2026, 10, 23);
        Check("birthday today counts", AgePolicy.YearsOn(new DateOnly(2008, 10, 23), today) == 18);
        Check("birthday tomorrow does not", AgePolicy.YearsOn(new DateOnly(2008, 10, 24), today) == 17);
        Check("29 February birthday", AgePolicy.YearsOn(new DateOnly(2008, 2, 29), new DateOnly(2026, 2, 28)) == 17);
        var adult = AgePolicy.Evaluate(AgeStatus.Attested, new DateOnly(1990, 5, 1), null, today);
        Check("adult DOB is self-declared, not verified", adult is { Error: AgeChangeError.None, Status: AgeStatus.SelfDeclaredAdult, LocksAccount: false, Age: 36 });
        Check("DOB wins over an entered age", AgePolicy.Evaluate(AgeStatus.Attested, new DateOnly(1990, 5, 1), 20, today).Age == 36);
        Check("age alone", AgePolicy.Evaluate(AgeStatus.Attested, null, 30, today) is { Status: AgeStatus.SelfDeclaredAdult, Age: 30 });
        Check("both blank keeps attested", AgePolicy.Evaluate(AgeStatus.Attested, null, null, today) is { Status: AgeStatus.Attested, LocksAccount: false, Age: null });
        Check("clearing a self-declared age returns to attested", AgePolicy.Evaluate(AgeStatus.SelfDeclaredAdult, null, null, today).Status == AgeStatus.Attested);
        Check("under-18 DOB locks", AgePolicy.Evaluate(AgeStatus.Attested, new DateOnly(2008, 10, 24), null, today) is { Status: AgeStatus.Underage, LocksAccount: true });
        Check("under-18 age locks", AgePolicy.Evaluate(AgeStatus.Attested, null, 17, today) is { Status: AgeStatus.Underage, LocksAccount: true });
        Check("under-18 entry locks even when verified", AgePolicy.Evaluate(AgeStatus.Verified, null, 16, today).LocksAccount);
        Check("verified stays verified on an adult entry", AgePolicy.Evaluate(AgeStatus.Verified, null, 40, today).Status == AgeStatus.Verified);
        Check("staff override stays", AgePolicy.Evaluate(AgeStatus.AdultOverride, new DateOnly(1980, 1, 1), null, today).Status == AgeStatus.AdultOverride);
        Check("future DOB rejected", AgePolicy.Evaluate(AgeStatus.Attested, today.AddDays(1), null, today).Error == AgeChangeError.DateOfBirthInFuture);
        Check("ancient DOB rejected", AgePolicy.Evaluate(AgeStatus.Attested, new DateOnly(1900, 1, 1), null, today).Error == AgeChangeError.DateOfBirthTooOld);
        Check("negative age rejected", AgePolicy.Evaluate(AgeStatus.Attested, null, -1, today).Error == AgeChangeError.AgeOutOfRange);
        Check("age over 120 rejected", AgePolicy.Evaluate(AgeStatus.Attested, null, 121, today).Error == AgeChangeError.AgeOutOfRange);
        var declared = new MemberProfile { DeclaredAge = 30, DeclaredOn = new DateOnly(2024, 11, 1) };
        Check("declared age grows with time", AgePolicy.CurrentAge(declared, today) == 31);
        Check("no details, no age", AgePolicy.CurrentAge(new MemberProfile(), today) is null);

        // Badges (D55, D57, D58): one fact each; admin verified never shows or implies ID verified.
        var at = DateTimeOffset.Parse("2026-11-29T00:00:00Z");
        Check("no profile, no badges", BadgePolicy.For(null, at).Count == 0);
        // D480 (#693): an approved ID under a name or date-of-birth review shows no ID Verified until it's resolved.
        foreach (var (dob, name) in new[] { (DobCheck.CorrectionNeeded, NameCheck.None), (DobCheck.ManualReview, NameCheck.None), (DobCheck.None, NameCheck.CorrectionNeeded), (DobCheck.None, NameCheck.ManualReview) })
            Check($"ID Verified hidden during review ({dob}, {name})", BadgePolicy.For(new MemberProfile { IdStatus = VerificationStatus.Verified, DobCheck = dob, NameCheck = name }, at).Count == 0
                && !IdVerificationPolicy.Current(new MemberProfile { IdStatus = VerificationStatus.Verified, DobCheck = dob, NameCheck = name })
                && !ExplicitMediaPolicy.Allowed(new MemberProfile { IdStatus = VerificationStatus.Verified, DobCheck = dob, NameCheck = name }));
        Check("ID Verified shows once no review is open", BadgePolicy.For(new MemberProfile { IdStatus = VerificationStatus.Verified }, at).Select(b => b.Badge).SequenceEqual([Badge.IdVerified]));
        Check("admin verified has no badge", BadgePolicy.For(new MemberProfile { AdminVerified = true }, at).Count == 0);
        foreach (var status in Enum.GetValues<VerificationStatus>().Where(s => s != VerificationStatus.Verified))
            Check($"ID {status} shows nothing", BadgePolicy.For(new MemberProfile { IdStatus = status, PhotoStatus = status }, at).Count == 0);
        var everything = new MemberProfile
        {
            FoundingMember = true, PhotoStatus = VerificationStatus.Verified, IdStatus = VerificationStatus.Verified,
            IdCheckedAt = DateTimeOffset.UnixEpoch, Employee = true, AdminVerified = true,
        };
        var all = BadgePolicy.For(everything, at);
        Check("several badges at once, in the D74 order (Q11 rule 57)", all.Select(b => b.Badge).SequenceEqual([Badge.Founder, Badge.PhotoVerified, Badge.IdVerified, Badge.Staff]));
        Check("checked date carried", all.Single(b => b.Badge == Badge.IdVerified).CheckedAt == DateTimeOffset.UnixEpoch);
        Check("staff badge from the affiliation alone (rule 35: no verification implied)",
            BadgePolicy.For(new MemberProfile { Employee = true }, at).Select(b => b.Badge).SequenceEqual([Badge.Staff]));
        Check("admin verified adds nothing to staff (rule 36)", BadgePolicy.For(new MemberProfile { Employee = true, AdminVerified = true }, at).Count == 1);
        // Q11 rule 61: the order is configuration. A badge left out of the configuration still shows, last.
        Check("configured order", BadgePolicy.For(everything, [Badge.Staff, Badge.IdVerified, Badge.PhotoVerified, Badge.Founder, Badge.Bot], at)
            .Select(b => b.Badge).SequenceEqual([Badge.Staff, Badge.IdVerified, Badge.PhotoVerified, Badge.Founder]));
        Check("a badge missing from the configuration is never dropped", BadgePolicy.For(everything, [Badge.Staff], at)
            .Select(b => b.Badge).SequenceEqual([Badge.Staff, Badge.Founder, Badge.PhotoVerified, Badge.IdVerified]));
        Check("empty configuration keeps every badge", BadgePolicy.For(everything, [], at).Count == 4);
        // Rules 54 and 59: an official bot shows only the bot badge, whatever else its record says.
        var bot = BadgePolicy.For(new MemberProfile { Bot = true, FoundingMember = true, PhotoStatus = VerificationStatus.Verified,
            IdStatus = VerificationStatus.Verified, Employee = true, AdminVerified = true }, at);
        Check("a bot shows only the bot badge", bot.Count == 1 && bot[0] is { Badge: Badge.Bot, CheckedAt: null });

        // D469 (#656): Photo Verified shows only before PhotoVerifiedUntil, decided from the server's time, even while the
        // retention run hasn't recorded the expiry. A manual award (no end date) is unchanged.
        MemberProfile Photo(DateTimeOffset? until, bool manual = false) =>
            new() { PhotoStatus = VerificationStatus.Verified, PhotoCheckedAt = at.AddMonths(-12), PhotoVerifiedUntil = until, PhotoManual = manual };
        bool ShowsPhoto(MemberProfile p, DateTimeOffset when) => BadgePolicy.For(p, when).Any(b => b.Badge == Badge.PhotoVerified);
        Check("Photo verified shows before its end", ShowsPhoto(Photo(at), at.AddTicks(-1)));
        Check("Photo verified is gone at its end", !ShowsPhoto(Photo(at), at));
        Check("Photo verified is gone after its end, before retention runs", !ShowsPhoto(Photo(at), at.AddHours(1)));
        Check("an ended Photo verified leaves the other badges", BadgePolicy.For(new MemberProfile { FoundingMember = true, IdStatus = VerificationStatus.Verified,
            PhotoStatus = VerificationStatus.Verified, PhotoVerifiedUntil = at }, at).Select(b => b.Badge).SequenceEqual([Badge.Founder, Badge.IdVerified]));
        // A record with no end still reads as current (D476's migration gives every standing manual award an end).
        Check("a manual Photo verified with no end date still shows", ShowsPhoto(Photo(null, manual: true), at.AddYears(5)));
        Check("a manual Photo verified with a past end date doesn't", !ShowsPhoto(Photo(at, manual: true), at));
        Check("PhotoVerificationPolicy.Current matches the badge", PhotoVerificationPolicy.Current(Photo(at), at.AddTicks(-1)) && !PhotoVerificationPolicy.Current(Photo(at), at)
            && !PhotoVerificationPolicy.Current(new MemberProfile { PhotoStatus = VerificationStatus.Expired, PhotoVerifiedUntil = at.AddDays(1) }, at));

        // D476 (Q199, #656): a manual Photo Verified lasts 12 months like the photo check, and has its own reasons.
        var manual = new MemberProfile { PhotoStatus = VerificationStatus.NotStarted };
        PhotoVerificationPolicy.Override(manual, true, at);
        Check("a manual Photo verified ends 12 months after it is given", manual is { PhotoStatus: VerificationStatus.Verified, PhotoManual: true }
            && manual.PhotoCheckedAt == at && manual.PhotoVerifiedUntil == at.AddMonths(12));
        Check("a manual Photo verified shows until its end", ShowsPhoto(manual, at.AddMonths(12).AddTicks(-1)) && !ShowsPhoto(manual, at.AddMonths(12))
            && !PhotoVerificationPolicy.Current(manual, at.AddMonths(12)));
        PhotoVerificationPolicy.Override(manual, false, at.AddDays(1));
        Check("revoking a manual Photo verified clears its end", manual is { PhotoStatus: VerificationStatus.NotStarted, PhotoManual: false, PhotoVerifiedUntil: null }
            && manual.PhotoCheckedAt == at.AddDays(1));
        var reasons = Swoovr.Contracts.AccountReasons.ForOverride("photoVerified", true);
        Check("the photo badge never offers an ID reason", reasons.Count > 0 && reasons.All(r => !Swoovr.Contracts.AccountReasons.Valid(Swoovr.Contracts.AccountReasons.VerifyApply, r.Code))
            && !Swoovr.Contracts.AccountReasons.Valid(reasons, "staff-document-check") && !Swoovr.Contracts.AccountReasons.Valid(reasons, "staff-selfie-check"));
        Check("the photo badge reasons talk about photos", reasons.All(r => r.Label.Contains("photo", StringComparison.OrdinalIgnoreCase)));
        Check("ID Verified keeps its own reasons", Swoovr.Contracts.AccountReasons.ForOverride("idVerified", true) == Swoovr.Contracts.AccountReasons.VerifyApply
            && Swoovr.Contracts.AccountReasons.ForOverride("idVerified", false) == Swoovr.Contracts.AccountReasons.VerifyRevoke
            && !Swoovr.Contracts.AccountReasons.Valid(Swoovr.Contracts.AccountReasons.ForOverride("idVerified", true), "staff-live-photo-check"));
        Check("an unknown badge has no reasons", Swoovr.Contracts.AccountReasons.ForOverride("founding", true).Count == 0 && Swoovr.Contracts.AccountReasons.ForOverride(null, false).Count == 0);
        Check("photo reasons have labels", Swoovr.Contracts.AccountReasons.PhotoApply.Concat(Swoovr.Contracts.AccountReasons.PhotoRevoke)
            .All(r => Swoovr.Contracts.AccountReasons.Label(r.Code) == r.Label));
        // Issue 692: a manual award needs a note of what was checked (10 to 1,000 characters, trimmed); a revoke's is optional.
        Check("a manual award needs a note", !Swoovr.Contracts.VerificationOverrideRequest.NoteValid(true, null) && !Swoovr.Contracts.VerificationOverrideRequest.NoteValid(true, "   ")
            && !Swoovr.Contracts.VerificationOverrideRequest.NoteValid(true, "  " + new string('a', 9) + "  ") && Swoovr.Contracts.VerificationOverrideRequest.NoteValid(true, new string('a', 10))
            && !Swoovr.Contracts.VerificationOverrideRequest.NoteValid(true, new string('a', 1001)));
        Check("a revoke's note stays optional", Swoovr.Contracts.VerificationOverrideRequest.NoteValid(false, null) && Swoovr.Contracts.VerificationOverrideRequest.NoteValid(false, "x")
            && !Swoovr.Contracts.VerificationOverrideRequest.NoteValid(false, new string('a', 1001)));

        // Invitations: matched once, in the invited realm, by that realm's own sign-in method.
        var now = DateTimeOffset.Parse("2026-10-23T00:00:00Z");
        var venue = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var staffInvite = new Invitation { Realm = AccountRealm.Staff, Role = AccountRole.Support, Email = "staff@example.test", ExpiresAt = now.AddDays(7) };
        var venueInvite = new Invitation { Realm = AccountRealm.Venues, Role = AccountRole.VenuePartner, VenueId = venue, Email = "venue@example.test", ExpiresAt = now.AddDays(7) };
        Check("staff via Entra", InvitationPolicy.CanAccept(staffInvite, AccountRealm.Staff, SignInMethod.CorporateSso, true, "Staff@Example.test", now));
        Check("venue via password", InvitationPolicy.CanAccept(venueInvite, AccountRealm.Venues, SignInMethod.EmailPassword, true, "venue@example.test", now));
        Check("venue via email link", InvitationPolicy.CanAccept(venueInvite, AccountRealm.Venues, SignInMethod.EmailLink, true, "venue@example.test", now));
        foreach (var method in new[] { SignInMethod.Apple, SignInMethod.Google, SignInMethod.Passkey, SignInMethod.EmailPassword, SignInMethod.EmailLink, SignInMethod.Unknown })
            Check($"staff invite rejects {method}", !InvitationPolicy.CanAccept(staffInvite, AccountRealm.Staff, method, true, "staff@example.test", now));
        foreach (var method in new[] { SignInMethod.Apple, SignInMethod.Google, SignInMethod.Passkey, SignInMethod.CorporateSso, SignInMethod.Unknown })
            Check($"venue invite rejects {method}", !InvitationPolicy.CanAccept(venueInvite, AccountRealm.Venues, method, true, "venue@example.test", now));
        // A member whose email matches a staff or venue invitation gains nothing (no merge by email).
        Check("member realm never accepts a staff invite", !InvitationPolicy.CanAccept(staffInvite, AccountRealm.Members, SignInMethod.EmailPassword, true, "staff@example.test", now));
        Check("member realm never accepts a venue invite", !InvitationPolicy.CanAccept(venueInvite, AccountRealm.Members, SignInMethod.EmailPassword, true, "venue@example.test", now));
        Check("unverified email rejected", !InvitationPolicy.CanAccept(staffInvite, AccountRealm.Staff, SignInMethod.CorporateSso, false, "staff@example.test", now));
        Check("other email rejected", !InvitationPolicy.CanAccept(staffInvite, AccountRealm.Staff, SignInMethod.CorporateSso, true, "staff2@example.test", now));
        Check("expired rejected", !InvitationPolicy.CanAccept(staffInvite, AccountRealm.Staff, SignInMethod.CorporateSso, true, "staff@example.test", now.AddDays(7)));
        Check("revoked rejected", !InvitationPolicy.CanAccept(new Invitation { Realm = AccountRealm.Staff, Role = AccountRole.Support, Email = "staff@example.test", ExpiresAt = now.AddDays(7), RevokedAt = now }, AccountRealm.Staff, SignInMethod.CorporateSso, true, "staff@example.test", now));
        Check("accepted once only", !InvitationPolicy.CanAccept(new Invitation { Realm = AccountRealm.Staff, Role = AccountRole.Support, Email = "staff@example.test", ExpiresAt = now.AddDays(7), AcceptedAt = now }, AccountRealm.Staff, SignInMethod.CorporateSso, true, "staff@example.test", now));
        Check("role and realm must agree", !InvitationPolicy.CanAccept(new Invitation { Realm = AccountRealm.Venues, Role = AccountRole.Admin, Email = "staff@example.test", ExpiresAt = now.AddDays(7) }, AccountRealm.Venues, SignInMethod.EmailPassword, true, "staff@example.test", now));
        Check("null invitation", !InvitationPolicy.CanAccept(null, AccountRealm.Staff, SignInMethod.CorporateSso, true, "staff@example.test", now));
        Check("member role is never invited", !InvitationPolicy.IsValidRequest(AccountRole.Member, "a@example.test", null));
        Check("partner needs a venue", !InvitationPolicy.IsValidRequest(AccountRole.VenuePartner, "a@example.test", null));
        Check("partner empty venue", !InvitationPolicy.IsValidRequest(AccountRole.VenuePartner, "a@example.test", Guid.Empty));
        Check("staff takes no venue", !InvitationPolicy.IsValidRequest(AccountRole.Admin, "a@example.test", venue));
        Check("bad email", !InvitationPolicy.IsValidRequest(AccountRole.Admin, "not-an-email", null));
        Check("valid partner", InvitationPolicy.IsValidRequest(AccountRole.VenuePartner, "a@example.test", venue));

        // Private beta (D62): members only, verified email or a bound enrolment, revocation ends it.
        var account = Guid.NewGuid();
        var open = new BetaEnrolment { Email = "beta@example.test" };
        BetaAccess Beta(bool enabled, bool persistence, AccountRealm realm, bool verified, string? email, params BetaEnrolment[] list) =>
            BetaAccessPolicy.Evaluate(enabled, persistence, realm, account, verified, email, list);
        Check("verified email matches", Beta(true, true, AccountRealm.Members, true, "Beta@Example.test", open) == BetaAccess.Enrolled);
        Check("unverified email never matches", Beta(true, true, AccountRealm.Members, false, "beta@example.test", open) == BetaAccess.NotEnrolled);
        Check("other email", Beta(true, true, AccountRealm.Members, true, "other@example.test", open) == BetaAccess.NotEnrolled);
        Check("no enrolments", Beta(true, true, AccountRealm.Members, true, "beta@example.test") == BetaAccess.NotEnrolled);
        Check("revoked", Beta(true, true, AccountRealm.Members, true, "beta@example.test", new BetaEnrolment { Email = "beta@example.test", RevokedAt = now }) == BetaAccess.NotEnrolled);
        Check("bound to this account survives an email change", Beta(true, true, AccountRealm.Members, true, "new@example.test", new BetaEnrolment { Email = "beta@example.test", AccountId = account }) == BetaAccess.Enrolled);
        Check("bound to another account does not transfer", Beta(true, true, AccountRealm.Members, true, "beta@example.test", new BetaEnrolment { Email = "beta@example.test", AccountId = Guid.NewGuid() }) == BetaAccess.NotEnrolled);
        Check("revoked binding ends access", Beta(true, true, AccountRealm.Members, true, "beta@example.test", new BetaEnrolment { Email = "beta@example.test", AccountId = account, RevokedAt = now }) == BetaAccess.NotEnrolled);
        Check("no database fails closed", Beta(true, false, AccountRealm.Members, true, "beta@example.test", open) == BetaAccess.Unavailable);
        Check("beta off", Beta(false, false, AccountRealm.Members, true, null) == BetaAccess.NotRequired);
        foreach (var realm in new[] { AccountRealm.Venues, AccountRealm.Staff })
            Check($"{realm} not gated", Beta(true, true, realm, true, null) == BetaAccess.NotRequired);
        Check("allows enrolled and not required only", BetaAccessPolicy.Allows(BetaAccess.Enrolled) && BetaAccessPolicy.Allows(BetaAccess.NotRequired)
            && !BetaAccessPolicy.Allows(BetaAccess.NotEnrolled) && !BetaAccessPolicy.Allows(BetaAccess.Unavailable));

        // Founder recovery token (D65): HMAC of the verified email under a versioned secret.
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var other = Enumerable.Range(2, 32).Select(i => (byte)i).ToArray();
        var code = FounderTokenCodec.Issue(" Founder@Example.test ", 1, secret);
        Check("format FOUNDER-V1- + 64 hex", code.Length == "FOUNDER-V1-".Length + 64 && code.StartsWith("FOUNDER-V1-") && code[11..].All(Uri.IsHexDigit));
        // Same payload and HMAC as the owner's sketch (QUESTIONS.md), upper-case hex.
        var sketch = Convert.ToHexString(System.Security.Cryptography.HMACSHA256.HashData(secret, System.Text.Encoding.UTF8.GetBytes("swoovr:founder:v1:founder@example.test")));
        Check("matches the owner's sketch", code == "FOUNDER-V1-" + sketch);
        Check("deterministic", code == FounderTokenCodec.Issue("founder@example.test", 1, secret));
        Check("version is part of the payload", FounderTokenCodec.Issue("founder@example.test", 2, secret)[11..] != code[11..]);
        Check("parse canonical", FounderTokenCodec.TryParse(code, out var canonical, out var parsedVersion) && canonical == code && parsedVersion == 1);
        Check("parse lower case and spaces", FounderTokenCodec.TryParse("  " + code.ToLowerInvariant() + " ", out var lower, out _) && lower == code);
        foreach (var bad in new[] { null, "", "FOUNDER-", "FOUNDER-V1-", "FOUNDER-V0-" + sketch, "FOUNDER-V-" + sketch, "FOUNDER-V1-" + sketch[..63], "FOUNDER-V1-" + sketch + "0",
            "FOUNDER-V1-" + sketch[..62] + "ZZ", "FOUNDER-V+1-" + sketch, "COUPON-V1-" + sketch, sketch })
            Check($"reject {bad}", !FounderTokenCodec.TryParse(bad, out _, out _));
        Check("prefix routes to founder check", FounderTokenCodec.IsFounderCode("founder-anything") && !FounderTokenCodec.IsFounderCode("WELCOME10") && !FounderTokenCodec.IsFounderCode(null));
        Check("same email matches", FounderTokenCodec.Matches(code, 1, "FOUNDER@example.test", secret));
        Check("another email fails (sold or shared code)", !FounderTokenCodec.Matches(code, 1, "buyer@example.test", secret));
        Check("another secret fails", !FounderTokenCodec.Matches(code, 1, "founder@example.test", other));
        Check("another version fails", !FounderTokenCodec.Matches(code, 2, "founder@example.test", secret));
        Check("no email fails", !FounderTokenCodec.Matches(code, 1, null, secret));
        Check("short secret refused", !FounderTokenCodec.Matches(code, 1, "founder@example.test", secret[..16]));
        var row = new FounderToken { Code = code, SecretVersion = 1, Place = 7, Status = FounderTokenStatus.Valid };
        var fresh = new MemberProfile();
        FounderRedeemOutcome Redeem(FounderToken? t, bool verified = true, string? email = "founder@example.test", byte[]? key = null, MemberProfile? p = null) =>
            FounderRedeemPolicy.Evaluate(t, code, 1, verified, email, key ?? secret, p ?? fresh);
        Check("valid token, same email restores", Redeem(row) == FounderRedeemOutcome.Restored);
        Check("missing row refused", Redeem(null) == FounderRedeemOutcome.Rejected);
        Check("invalidated row refused", Redeem(new FounderToken { Code = code, SecretVersion = 1, Place = 7, Status = FounderTokenStatus.Invalidated }) == FounderRedeemOutcome.Rejected);
        Check("version mismatch refused", Redeem(new FounderToken { Code = code, SecretVersion = 2, Place = 7 }) == FounderRedeemOutcome.Rejected);
        Check("unverified email refused", Redeem(row, verified: false) == FounderRedeemOutcome.Rejected);
        Check("other email refused", Redeem(row, email: "buyer@example.test") == FounderRedeemOutcome.Rejected);
        Check("unknown secret version refused", FounderRedeemPolicy.Evaluate(row, code, 1, true, "founder@example.test", null, fresh) == FounderRedeemOutcome.Rejected);
        Check("already holding that place", Redeem(row, p: new MemberProfile { FoundingMember = true, FounderPlace = 7 }) == FounderRedeemOutcome.AlreadyFounder);

        Console.WriteLine($"PASS: {count} account policy cases (email normalisation, age entry and lock, badges, invitations, beta gate, founder token).");
    }
}
