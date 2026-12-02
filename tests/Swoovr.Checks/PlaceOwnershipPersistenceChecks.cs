using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Swoovr.Api.Places;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D531 (issue 826) on real PostgreSQL, in its own throwaway database: existing places stay unclaimed through the migration
/// (a stray D491 hook or "Claimed" status without an approved claim is cleared); one organisation owns several places; one
/// approved owner per place, also when two approvals or two assignments race; transfer and revocation keep history;
/// rejected and pending claims never set ownership; the partner scope never reaches another tenant's organisation or
/// places; audit entries carry ids only; members' type-ahead and place card never carry the owner. Fictional data only.
/// </summary>
static class PlaceOwnershipPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "place_owners_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            // Pooling stays on here: the race checks open several connections at once.
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await ExistingDataAsync(options, check);
            await RunAsync(options, check);
            NpgsqlConnection.ClearAllPools();
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    static SwoovrPlace Place(string name, SwoovrPlaceStatus status = SwoovrPlaceStatus.Listed)
    {
        var now = DateTimeOffset.UtcNow; var staff = Guid.NewGuid();
        return new SwoovrPlace
        {
            Id = Guid.NewGuid(), Name = name, NameKey = PlaceNames.Key(name), Kind = SwoovrPlaceKind.Cafe, AddressLine1 = "7 Fictional St", Suburb = "Adelaide",
            SuburbKey = PlaceNames.Key("Adelaide"), State = "SA", Postcode = "5000", CountryCode = "AU", Status = status, AddedBy = staff, AddedAt = now, UpdatedBy = staff, UpdatedAt = now,
        };
    }

    /// <summary>Migrate to the migration before PlaceOwnership, seed rows shaped like D491's, then migrate on.</summary>
    static async Task ExistingDataAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        await using var db = new SwoovrDbContext(options);
        var all = db.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith("_PlaceOwnership", StringComparison.Ordinal));
        check("ownership: the PlaceOwnership migration exists", index > 0);
        await db.GetService<IMigrator>().MigrateAsync(all[index - 1]);
        Guid listed = Guid.NewGuid(), claimed = Guid.NewGuid(), retired = Guid.NewGuid();
        foreach (var (id, status, hook) in new[] { (listed, "Listed", (Guid?)null), (claimed, "Claimed", Guid.NewGuid()), (retired, "Retired", Guid.NewGuid()) })
            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO swoovr_places (id, name, name_key, kind, address_line1, suburb, suburb_key, country_code, status, claimed_by_venue_id, added_by, added_at, updated_by, updated_at)
                VALUES ({id}, {"Fictional Existing " + status}, {"fictional existing " + status.ToLowerInvariant()}, 'Cafe', '1 Fictional Rd', 'Adelaide', 'adelaide', 'AU', {status}, {hook}, {Guid.NewGuid()}, now(), {Guid.NewGuid()}, now())");
        await db.Database.MigrateAsync();
        var rows = await db.SwoovrPlaces.AsNoTracking().Where(p => p.Id == listed || p.Id == claimed || p.Id == retired).ToDictionaryAsync(p => p.Id);
        check("ownership: existing places are all unclaimed after the migration", rows.Values.All(p => p.ClaimedByVenueId is null) && !await db.PlaceClaims.AnyAsync());
        check("ownership: a Claimed status without an approved claim becomes Listed", rows[claimed].Status == SwoovrPlaceStatus.Listed);
        check("ownership: listed and retired places keep their status", rows[listed].Status == SwoovrPlaceStatus.Listed && rows[retired].Status == SwoovrPlaceStatus.Retired);
        await db.SwoovrPlaces.Where(p => p.Id == listed || p.Id == claimed || p.Id == retired).ExecuteDeleteAsync();
    }

    static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var (adminA, adminB) = (Guid.NewGuid(), Guid.NewGuid());
        var now = DateTimeOffset.UtcNow;
        var cafes = Enumerable.Range(1, 3).Select(i => Place($"Fictional Chain Café {i}")).ToList();
        var corner = Place("Fictional Corner Bar"); var retiredPlace = Place("Fictional Retired Grill", SwoovrPlaceStatus.Retired);
        await using (var seed = new SwoovrDbContext(options)) { seed.SwoovrPlaces.AddRange([.. cafes, corner, retiredPlace]); await seed.SaveChangesAsync(); }
        SwoovrDbContext Db() => new(options);
        async Task<SwoovrPlace> Load(Guid id) { await using var db = Db(); return await db.SwoovrPlaces.AsNoTracking().SingleAsync(p => p.Id == id); }
        async Task<List<PlaceClaim>> Claims(Guid place) { await using var db = Db(); return await db.PlaceClaims.AsNoTracking().Where(c => c.PlaceId == place).ToListAsync(); }

        // ---- Assign: a new organisation, verified; then the same organisation for more locations ----
        PlaceOwnershipResult first;
        await using (var db = Db()) first = await new PlaceOwnershipService(db).AssignAsync(cafes[0].Id, null, "Fictional Chain Pty Ltd", "Partner agreement PA-0001", null, adminA, now, default);
        check("ownership: assigning an unclaimed place to a new organisation works", first.Ok && first.Claim is { Status: PlaceClaimStatus.Approved });
        Guid chain;
        await using (var db = Db()) chain = (await db.VenueOrganisations.SingleAsync(o => o.NameKey == PlaceNames.Key("Fictional Chain Pty Ltd"))).Id;
        var owned = await Load(cafes[0].Id);
        check("ownership: the place is claimed by the organisation", owned is { Status: SwoovrPlaceStatus.Claimed } && owned.ClaimedByVenueId == chain && owned.UpdatedBy == adminA);
        check("ownership: the approved claim records who verified it, when and how", first.Claim is { RequestedBy: { } r, DecidedBy: { } d, DecidedAt: not null, Reference: "Partner agreement PA-0001" } && r == adminA && d == adminA);
        foreach (var cafe in cafes.Skip(1))
            await using (var db = Db()) check($"ownership: the same organisation owns another location ({cafe.Name})",
                (await new PlaceOwnershipService(db).AssignAsync(cafe.Id, chain, null, "Partner agreement PA-0001", null, adminA, now, default)).Ok);
        await using (var db = Db())
            check("ownership: one organisation owns many places", await db.SwoovrPlaces.CountAsync(p => p.ClaimedByVenueId == chain) == 3
                && await db.PlaceClaims.CountAsync(c => c.OrganisationId == chain && c.Status == PlaceClaimStatus.Approved) == 3);

        // ---- Refusals: no reference, no organisation, both, a twin name, the owner the caller didn't see, the same owner ----
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("ownership: approval needs a verification reference", (await service.AssignAsync(corner.Id, chain, null, "  ", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.Invalid);
            check("ownership: needs an organisation", (await service.AssignAsync(corner.Id, null, null, "PA-2", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.Invalid);
            check("ownership: an id and a new name together are refused", (await service.AssignAsync(corner.Id, chain, "Other", "PA-2", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.Invalid);
            check("ownership: an unknown organisation is refused", (await service.AssignAsync(corner.Id, Guid.NewGuid(), null, "PA-2", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.OrganisationNotFound);
            check("ownership: a twin organisation name is refused (case and accents ignored)",
                (await service.AssignAsync(corner.Id, null, "FICTIONAL CHÁIN PTY LTD", "PA-2", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.NameTaken);
            check("ownership: assigning over an owner the caller didn't see is refused",
                (await service.AssignAsync(cafes[0].Id, null, "Fictional Newcomer", "PA-3", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.OwnerChanged);
            check("ownership: the same owner again is refused", (await service.AssignAsync(cafes[0].Id, chain, null, "PA-3", chain, adminA, now, default)).Outcome == PlaceOwnershipOutcome.AlreadyOwner);
            check("ownership: an unknown place is refused", (await service.AssignAsync(Guid.NewGuid(), chain, null, "PA-3", null, adminA, now, default)).Outcome == PlaceOwnershipOutcome.NotFound);
            check("ownership: nothing a refusal touched was saved", !await db.VenueOrganisations.AnyAsync(o => o.NameKey == PlaceNames.Key("Fictional Newcomer")));
        }
        check("ownership: refused changes leave the corner bar unclaimed", (await Load(corner.Id)).ClaimedByVenueId is null && (await Claims(corner.Id)).Count == 0);

        // ---- The database holds one approved owner per place, whatever the code does ----
        Guid other;
        await using (var db = Db())
        {
            other = Guid.NewGuid();
            db.VenueOrganisations.Add(new VenueOrganisation { Id = other, Name = "Fictional Other Group", NameKey = PlaceNames.Key("Fictional Other Group"), CreatedAt = now, CreatedBy = adminA });
            await db.SaveChangesAsync();
        }
        await using (var db = Db())
        {
            db.PlaceClaims.Add(new PlaceClaim { Id = Guid.NewGuid(), PlaceId = cafes[0].Id, OrganisationId = other, Status = PlaceClaimStatus.Approved, RequestedAt = now, DecidedAt = now, Reference = "x" });
            check("ownership: a second approved claim for a place is refused by the database (ix_place_claims_one_owner)", await Throws(db.SaveChangesAsync()));
        }
        await using (var db = Db())
        {
            db.SwoovrPlaces.Attach(corner); corner.ClaimedByVenueId = Guid.NewGuid();
            check("ownership: the owner hook must name a real organisation (foreign key)", await Throws(db.SaveChangesAsync()));
        }

        // ---- Races: two Admins approve competing pending claims, or assign the same unclaimed place, at the same time ----
        for (var round = 0; round < 5; round++)
        {
            var contested = Place($"Fictional Contested {round}");
            Guid pendingA, pendingB;
            await using (var db = Db())
            {
                db.SwoovrPlaces.Add(contested);
                (pendingA, pendingB) = (Guid.NewGuid(), Guid.NewGuid());
                db.PlaceClaims.AddRange(
                    new PlaceClaim { Id = pendingA, PlaceId = contested.Id, OrganisationId = chain, Status = PlaceClaimStatus.Pending, RequestedAt = now },
                    new PlaceClaim { Id = pendingB, PlaceId = contested.Id, OrganisationId = other, Status = PlaceClaimStatus.Pending, RequestedAt = now });
                await db.SaveChangesAsync();
            }
            await using var dbA = Db(); await using var dbB = Db();
            var results = await Task.WhenAll(new PlaceOwnershipService(dbA).ApproveAsync(pendingA, "PA-race", adminA, now, default),
                new PlaceOwnershipService(dbB).ApproveAsync(pendingB, "PA-race", adminB, now, default));
            var claims = await Claims(contested.Id);
            check($"ownership: concurrent approvals leave exactly one owner (round {round})", results.Count(r => r.Ok) == 1
                && results.Count(r => r.Outcome == PlaceOwnershipOutcome.OwnerChanged) == 1 && claims.Count(c => c.Status == PlaceClaimStatus.Approved) == 1
                && claims.Count(c => c.Status == PlaceClaimStatus.Pending) == 1 && (await Load(contested.Id)).ClaimedByVenueId == claims.Single(c => c.Status == PlaceClaimStatus.Approved).OrganisationId);

            var open = Place($"Fictional Open {round}");
            await using (var db = Db()) { db.SwoovrPlaces.Add(open); await db.SaveChangesAsync(); }
            await using var dbC = Db(); await using var dbD = Db();
            var assigns = await Task.WhenAll(new PlaceOwnershipService(dbC).AssignAsync(open.Id, chain, null, "PA-race", null, adminA, now, default),
                new PlaceOwnershipService(dbD).AssignAsync(open.Id, other, null, "PA-race", null, adminB, now, default));
            check($"ownership: concurrent assignments leave exactly one owner (round {round})", assigns.Count(r => r.Ok) == 1
                && assigns.Count(r => r.Outcome == PlaceOwnershipOutcome.OwnerChanged) == 1 && (await Claims(open.Id)).Count(c => c.Status == PlaceClaimStatus.Approved) == 1);
        }

        // ---- PR 882 review: retire and restore take the same row lock, so status always matches ownership ----
        static bool Consistent(SwoovrPlace p) => p.Status == SwoovrPlaceStatus.Retired || (p.Status == SwoovrPlaceStatus.Claimed) == (p.ClaimedByVenueId is not null);
        for (var round = 0; round < 5; round++)
        {
            // A retired unclaimed place restored while it is assigned: whichever runs first, it ends claimed by its owner.
            var back = Place($"Fictional Restore Assign {round}", SwoovrPlaceStatus.Retired);
            await using (var db = Db()) { db.SwoovrPlaces.Add(back); await db.SaveChangesAsync(); }
            await using (var dbA = Db()) await using (var dbB = Db())
            {
                var both = await Task.WhenAll(new PlaceOwnershipService(dbA).RetireAsync(back.Id, false, adminA, now, default),
                    new PlaceOwnershipService(dbB).AssignAsync(back.Id, chain, null, "PA-race", null, adminB, now, default));
                var after = await Load(back.Id);
                check($"ownership: restore racing an assignment ends claimed by its owner (round {round})", both.All(r => r.Ok)
                    && after is { Status: SwoovrPlaceStatus.Claimed } && after.ClaimedByVenueId == chain);
            }
            // A retired owned place restored while its owner is revoked: listed, unclaimed.
            await using (var dbA = Db()) await using (var dbB = Db())
            {
                await using (var db = Db()) await new PlaceOwnershipService(db).RetireAsync(back.Id, true, adminA, now, default);
                var both = await Task.WhenAll(new PlaceOwnershipService(dbA).RetireAsync(back.Id, false, adminA, now, default),
                    new PlaceOwnershipService(dbB).RevokeAsync(back.Id, chain, adminB, now, default));
                check($"ownership: restore racing a revocation ends listed and unclaimed (round {round})", both.All(r => r.Ok)
                    && await Load(back.Id) is { Status: SwoovrPlaceStatus.Listed, ClaimedByVenueId: null });
            }
            // Retire racing an assignment: retired, and the owner kept.
            await using (var dbA = Db()) await using (var dbB = Db())
            {
                var both = await Task.WhenAll(new PlaceOwnershipService(dbA).RetireAsync(back.Id, true, adminA, now, default),
                    new PlaceOwnershipService(dbB).AssignAsync(back.Id, other, null, "PA-race", null, adminB, now, default));
                var after = await Load(back.Id);
                check($"ownership: retire racing an assignment ends retired with its owner (round {round})", both.All(r => r.Ok)
                    && after is { Status: SwoovrPlaceStatus.Retired } && after.ClaimedByVenueId == other && Consistent(after));
            }
        }
        await using (var db = Db())
            check("ownership: every place's status matches its ownership", (await db.SwoovrPlaces.AsNoTracking().ToListAsync()).All(Consistent));
        await using (var db = Db())
            check("ownership: restoring an unknown place is not found", (await new PlaceOwnershipService(db).RetireAsync(Guid.NewGuid(), false, adminA, now, default)).Outcome == PlaceOwnershipOutcome.NotFound);

        // ---- Transfer and revocation keep history ----
        await using (var db = Db())
            check("ownership: transfer to another organisation", (await new PlaceOwnershipService(db).AssignAsync(cafes[2].Id, other, null, "Sale contract SC-7", chain, adminB, now.AddMinutes(1), default)).Ok);
        var moved = await Claims(cafes[2].Id);
        check("ownership: the old claim ends as transferred, the new one is approved", moved.Count == 2
            && moved.Single(c => c.OrganisationId == chain) is { Status: PlaceClaimStatus.Revoked, EndReason: PlaceOwnershipPolicy.Transferred, EndedBy: { } by, EndedAt: not null } && by == adminB
            && moved.Single(c => c.OrganisationId == other).Status == PlaceClaimStatus.Approved && (await Load(cafes[2].Id)) is { Status: SwoovrPlaceStatus.Claimed } t && t.ClaimedByVenueId == other);
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("ownership: revoking needs the owner the caller saw", (await service.RevokeAsync(cafes[1].Id, other, adminA, now, default)).Outcome == PlaceOwnershipOutcome.OwnerChanged);
            check("ownership: revoke", (await service.RevokeAsync(cafes[1].Id, chain, adminA, now.AddMinutes(2), default)).Ok);
            check("ownership: revoking an unclaimed place is refused", (await service.RevokeAsync(cafes[1].Id, chain, adminA, now, default)).Outcome == PlaceOwnershipOutcome.OwnerChanged);
        }
        check("ownership: a revoked place is unclaimed and listed, its claim kept as revoked", (await Load(cafes[1].Id)) is { Status: SwoovrPlaceStatus.Listed, ClaimedByVenueId: null }
            && (await Claims(cafes[1].Id)).Single() is { Status: PlaceClaimStatus.Revoked, EndReason: PlaceOwnershipPolicy.Revoked });
        // A retired place can be owned and revoked; it stays retired, and restoring it follows its owner.
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("ownership: a retired place can be assigned and stays retired", (await service.AssignAsync(retiredPlace.Id, chain, null, "PA-9", null, adminA, now, default)).Ok
                && (await Load(retiredPlace.Id)) is { Status: SwoovrPlaceStatus.Retired } rp && rp.ClaimedByVenueId == chain);
            check("ownership: revoking a retired place keeps it retired", (await service.RevokeAsync(retiredPlace.Id, chain, adminA, now, default)).Ok
                && (await Load(retiredPlace.Id)) is { Status: SwoovrPlaceStatus.Retired, ClaimedByVenueId: null });
        }

        // ---- Partner scope (issue 827 extension point): tenant isolation, pending claims don't own ----
        var partner = Guid.NewGuid();
        var scopeChain = new PlacePartnerScope(partner, new HashSet<Guid> { chain });
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("partner: lists its own organisation's places (multi-location)", (await service.PartnerPlacesAsync(scopeChain, chain, default))!.Select(p => p.Id).Order()
                .SequenceEqual(new[] { cafes[0].Id }.Concat(await db.SwoovrPlaces.Where(p => p.ClaimedByVenueId == chain && p.Id != cafes[0].Id).Select(p => p.Id).ToListAsync()).Order()));
            check("partner: another tenant's organisation is denied", await service.PartnerPlacesAsync(scopeChain, other, default) is null);
            check("partner: another tenant's place is not found", await service.PartnerPlaceAsync(scopeChain, cafes[2].Id, default) is null);
            check("partner: its own place is found", (await service.PartnerPlaceAsync(scopeChain, cafes[0].Id, default))?.Id == cafes[0].Id);
            check("partner: an unclaimed place is not its to manage", await service.PartnerPlaceAsync(scopeChain, corner.Id, default) is null);
            check("partner: can't request a claim for another tenant's organisation", (await service.PartnerRequestAsync(scopeChain, other, corner.Id, now, default)).Outcome == PlaceOwnershipOutcome.Denied);
            check("partner: an empty scope reaches nothing", await service.PartnerPlacesAsync(new PlacePartnerScope(partner, new HashSet<Guid>()), chain, default) is null);
        }
        PlaceOwnershipResult request;
        await using (var db = Db()) request = await new PlaceOwnershipService(db).PartnerRequestAsync(scopeChain, chain, corner.Id, now, default);
        check("partner: a claim request stays pending and owns nothing", request is { Ok: true, Claim.Status: PlaceClaimStatus.Pending } && (await Load(corner.Id)).ClaimedByVenueId is null
            && request.Claim!.RequestedBy == partner);
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("partner: a second request while one waits is refused", (await service.PartnerRequestAsync(scopeChain, chain, corner.Id, now, default)).Outcome == PlaceOwnershipOutcome.AlreadyRequested);
            check("partner: a retired place can't be requested", (await service.PartnerRequestAsync(scopeChain, chain, retiredPlace.Id, now, default)).Outcome == PlaceOwnershipOutcome.NotFound);
            check("ownership: approving needs a reference", (await service.ApproveAsync(request.Claim!.Id, "", adminA, now, default)).Outcome == PlaceOwnershipOutcome.Invalid);
            check("ownership: Admin rejects it", (await service.RejectAsync(request.Claim!.Id, adminA, now, default)).Ok);
            check("ownership: a rejected claim can't be approved later", (await service.ApproveAsync(request.Claim!.Id, "PA-4", adminA, now, default)).Outcome == PlaceOwnershipOutcome.NotPending);
        }
        check("ownership: a rejected claim set no owner", (await Load(corner.Id)).ClaimedByVenueId is null && (await Claims(corner.Id)).Single().Status == PlaceClaimStatus.Rejected);
        await using (var db = Db()) request = await new PlaceOwnershipService(db).PartnerRequestAsync(scopeChain, chain, corner.Id, now, default);
        await using (var db = Db())
            check("ownership: Admin approves a new request after checking", (await new PlaceOwnershipService(db).ApproveAsync(request.Claim!.Id, "Partner agreement PA-0001", adminA, now, default)).Ok);
        await using (var db = Db())
        {
            var service = new PlaceOwnershipService(db);
            check("partner: the approved place is now its to manage", (await service.PartnerPlaceAsync(scopeChain, corner.Id, default))?.Id == corner.Id);
            await service.RevokeAsync(corner.Id, chain, adminA, now, default);
            check("partner: after revocation the place is no longer its to manage", await service.PartnerPlaceAsync(scopeChain, corner.Id, default) is null);
        }

        // ---- Audit: every change, ids only ----
        await using (var db = Db())
        {
            var entries = await db.AuditEntries.AsNoTracking().Where(e => e.Action.StartsWith("swoovr-place.owner") || e.Action.StartsWith("swoovr-place.claim") || e.Action == "venue-organisation.created").ToListAsync();
            check("audit: assign, transfer, revoke, request, approve, reject and organisation creation are recorded", new[] { "swoovr-place.owner-assigned", "swoovr-place.owner-transferred",
                "swoovr-place.owner-revoked", "swoovr-place.claim-requested", "swoovr-place.claim-approved", "swoovr-place.claim-rejected", "venue-organisation.created" }.All(a => entries.Any(e => e.Action == a)));
            check("audit: the transfer names both organisations by id", entries.Any(e => e.Action == "swoovr-place.owner-transferred" && e.TargetId == cafes[2].Id.ToString()
                && e.Detail!.Contains($"from={chain}") && e.Detail.Contains($"to={other}") && e.ActorAccountId == adminB));
            check("audit: the partner's request is recorded against the partner account", entries.Any(e => e.Action == "swoovr-place.claim-requested" && e.ActorAccountId == partner));
            check("audit: no names or references, ids only", entries.All(e => e.Detail is null || !(e.Detail.Contains("Fictional") || e.Detail.Contains("PA-") || e.Detail.Contains("Sale"))));
            check("audit: refused and raced changes left no entry of their own", entries.Count(e => e.Action == "swoovr-place.claim-approved") == 5 + 1);
        }

        // ---- Members never see the owner ----
        var memberCard = JsonSerializer.Serialize(SwoovrPlaceDetailsMapping.Details(await Load(cafes[0].Id), now), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var match = JsonSerializer.Serialize(SwoovrPlaceEndpoints.Match(await Load(cafes[0].Id)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        check("members: the place card and the type-ahead say claimed, without the owner", memberCard.Contains("\"claimed\":true") && match.Contains("\"claimed\":true")
            && !memberCard.Contains(chain.ToString()) && !match.Contains(chain.ToString()) && !memberCard.Contains("Chain Pty") && !memberCard.Contains("organisation", StringComparison.OrdinalIgnoreCase));
    }

    static async Task<bool> Throws(Task task)
    {
        try { await task; return false; }
        catch (DbUpdateException) { return true; }
    }
}
