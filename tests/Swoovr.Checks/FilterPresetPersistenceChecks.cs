using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swoovr.Api.Accounts;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;
using Swoovr.Infrastructure.Persistence;

/// <summary>
/// D538 (DEFAULT, #837) on real PostgreSQL: presets are per member and per mode (another mode or member never sees them),
/// at most five per mode (held by the database, also for two saves at once), names unique per mode ignoring case (save and
/// rename), renames only from the latest revision, saving needs Plus or Premium (D137, Q223) and a filter the rules refuse is refused rather than stored, a
/// preset saved on Plus applies narrowed after a downgrade, the snapshot is a JSON object of filter fields only, presets
/// are in the member's export and go with the account.
/// </summary>
static class FilterPresetPersistenceChecks
{
    public static async Task Run(DbContextOptions<SwoovrDbContext> sourceOptions, Action<string, bool> check)
    {
        await using var source = new SwoovrDbContext(sourceOptions); var original = source.Database.GetDbConnection().ConnectionString;
        await using var admin = new NpgsqlConnection(original); await admin.OpenAsync(); var name = "swoovr_filter_presets_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand("CREATE DATABASE " + name, admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(original) { Database = name, Pooling = false }.ConnectionString;
            var options = new DbContextOptionsBuilder<SwoovrDbContext>().UseNpgsql(connection).Options;
            await using (var migrate = new SwoovrDbContext(options)) await migrate.Database.MigrateAsync();
            await RunAsync(options, check);
        }
        finally { await using var drop = new NpgsqlCommand("DROP DATABASE " + name + " WITH (FORCE)", admin); await drop.ExecuteNonQueryAsync(); }
    }

    private static string? Code(FilterPresetEndpoints.Outcome outcome) =>
        outcome.Result is ProblemHttpResult problem && problem.ProblemDetails.Extensions.TryGetValue("code", out var code) ? code as string : null;

    private static async Task RunAsync(DbContextOptions<SwoovrDbContext> options, Action<string, bool> check)
    {
        var now = DateTimeOffset.UtcNow;
        const string friends = ConnectionModeIds.Friends, dating = ConnectionModeIds.Dating;
        Guid ana = Guid.NewGuid(), bob = Guid.NewGuid();
        await using (var db = new SwoovrDbContext(options))
        {
            foreach (var id in new[] { ana, bob })
                db.Accounts.Add(new Account { Id = id, Issuer = "https://issuer.example.test/realms/members", Subject = "filter-preset-" + id, Realm = AccountRealm.Members, Status = AccountStatus.Active, CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
        IReadOnlySet<Guid> chips;
        await using (var db = new SwoovrDbContext(options)) chips = await FilterPresetEndpoints.ChipsAsync(db, friends, default);
        var chip = chips.First();
        var plain = new FilterUpdate(25, 45, [chip], "any", [], true, "both", 25, "recent", [], false);
        async Task<FilterPresetEndpoints.Outcome> Save(Guid who, string mode, string presetName, FilterUpdate? filter = null, PlanTier tier = PlanTier.Plus)
        {
            await using var db = new SwoovrDbContext(options);
            var modeChips = await FilterPresetEndpoints.ChipsAsync(db, mode, default);
            return await FilterPresetEndpoints.CreateAsync(db, who, mode, presetName, (filter ?? plain) with { RequiredChips = mode == friends ? (filter ?? plain).RequiredChips : [] }, modeChips, tier, now, default);
        }
        async Task<FilterPresetList> List(Guid who, string mode, PlanTier tier = PlanTier.Plus) { await using var db = new SwoovrDbContext(options); return await FilterPresetEndpoints.ListAsync(db, who, mode, tier, default); }

        var weekend = await Save(ana, friends, "  Weekend  ");
        check("D538 a preset saves", weekend.Preset is { Name: "Weekend", Revision: 1 });
        await using (var db = new SwoovrDbContext(options))
        {
            var row = await db.FilterPresets.AsNoTracking().SingleAsync(p => p.AccountId == ana);
            using var stored = JsonDocument.Parse(row.Snapshot);
            check("D538 the snapshot is a versioned object of filter fields only", row.SchemaVersion == FilterPresetPolicy.SchemaVersion && row.Slot == 1
                && stored.RootElement.EnumerateObject().All(p => FilterPresetEndpoints.Fields.Contains(p.Name)) && stored.RootElement.GetProperty("minAge").GetInt32() == 25);
        }
        check("D538 names are unique per mode ignoring case", Code(await Save(ana, friends, "WEEKEND")) == ProblemCodes.PresetNameTaken);
        check("D538 the same name in another mode is a different preset", (await Save(ana, dating, "Weekend")).Preset is not null);
        check("D538 another member's names don't clash", (await Save(bob, friends, "Weekend")).Preset is not null);
        check("D538 mode isolation: each mode lists its own", (await List(ana, friends)).Presets.Count == 1 && (await List(ana, dating)).Presets.Count == 1);
        check("D538 member isolation: never another member's", (await List(bob, friends)).Presets.Single().Id != weekend.Preset!.Id);

        // D137, Q223 (CONFIRMED): saving is part of Plus and Premium; after the paid plan lapses the member's presets stay theirs.
        check("D538 Premium saves presets too (Q223)", (await Save(bob, dating, "Premium dating", tier: PlanTier.Premium)).Preset is not null);
        check("D538 saving a preset needs Plus or Premium", Code(await Save(ana, friends, "On Free", tier: PlanTier.Free)) == ProblemCodes.PlusRequired && (await List(ana, friends)).Presets.Count == 1);
        check("D538 the list says whether saving is open", (await List(ana, friends)).CanSave && (await List(ana, friends, PlanTier.Free)) is { CanSave: false, Presets.Count: 1 });
        // A filter the rules refuse is refused, never stored differently.
        var wide = plain with { MaxDistanceKm = 250, Sort = "compatibility" };
        check("D538 an invalid filter is refused", Code(await Save(ana, friends, "Odd", plain with { MinAge = 50, MaxAge = 30 })) == ProblemCodes.InvalidFilter);
        check("D538 an empty name is refused", Code(await Save(ana, friends, "   ")) == ProblemCodes.InvalidRequest);
        // Saved on Plus, applied after a downgrade: narrowed and told, never broadened.
        var plus = await Save(ana, friends, "Wide", wide);
        check("D538 the same filter saves on Plus", plus.Preset is not null);
        await using (var db = new SwoovrDbContext(options))
        {
            var row = await db.FilterPresets.AsNoTracking().SingleAsync(p => p.Id == plus.Preset!.Id);
            var (view, notices) = FilterPresetEndpoints.Restore(row.Snapshot, friends, chips, PlanTier.Free);
            check("D538 after a downgrade: narrowed and sorted most recent, with notices", view is { MaxDistanceKm: 50, Sort: "recent", MinAge: 25 }
                && notices.Select(n => n.Code).Order().SequenceEqual(["plan-distance", "plan-sort"]));
            var (again, none) = FilterPresetEndpoints.Restore(row.Snapshot, friends, chips, PlanTier.Plus);
            check("D538 back on Plus: as saved, no notices", again is { MaxDistanceKm: 250, Sort: "compatibility" } && none.Count == 0);
            // A preset is read only in its own mode: applied in Dating, Friends' intentions are left out and told.
            var (other, moved) = FilterPresetEndpoints.Restore(row.Snapshot, dating, await FilterPresetEndpoints.ChipsAsync(db, dating, default), PlanTier.Plus);
            check("D538 another mode's intentions never carry over", other!.RequiredChips.Count == 0 && moved.Any(n => n.Code == "chips-gone"));
        }

        // The limit: five per mode, held by the database even for two saves at once.
        for (var i = 3; i <= 4; i++) check($"D538 preset {i} saves", (await Save(ana, friends, "Preset " + i)).Preset is not null);
        var racing = await Task.WhenAll(Save(ana, friends, "Race one"), Save(ana, friends, "Race two"));
        check("D538 two saves at once for the last slot: one wins, one is told the limit", racing.Count(r => r.Preset is not null) == 1 && racing.Count(r => Code(r) == ProblemCodes.PresetLimit) == 1);
        check("D538 five at most", (await List(ana, friends)).Presets.Count == FilterPresetPolicy.MaxPerMode && Code(await Save(ana, friends, "Sixth")) == ProblemCodes.PresetLimit);
        await using (var db = new SwoovrDbContext(options))
        {
            db.FilterPresets.Add(new FilterPreset { Id = Guid.NewGuid(), AccountId = ana, ModeId = friends, Name = "Raw", NameKey = "raw", Slot = 6, Snapshot = "{}", SchemaVersion = 1, Revision = 1, CreatedAt = now, UpdatedAt = now });
            var refused = false;
            try { await db.SaveChangesAsync(); } catch (DbUpdateException) { refused = true; }
            check("D538 the database refuses a sixth slot", refused);
        }
        check("D538 another mode still has room", (await Save(ana, dating, "Second")).Preset is not null);

        // Renames: only from the latest revision, never onto another preset's name.
        await using (var db = new SwoovrDbContext(options))
        {
            var renamed = await FilterPresetEndpoints.RenameAsync(db, ana, friends, weekend.Preset!.Id, "Weekend nearby", 1, now, default);
            check("D538 rename from the latest revision", renamed.Preset is { Name: "Weekend nearby", Revision: 2 });
            check("D538 a rename from an older revision is refused", Code(await FilterPresetEndpoints.RenameAsync(db, ana, friends, weekend.Preset.Id, "Stale tab", 1, now, default)) == ProblemCodes.RevisionConflict);
            check("D538 rename onto another preset's name is refused", Code(await FilterPresetEndpoints.RenameAsync(db, ana, friends, weekend.Preset.Id, "wide", 2, now, default)) == ProblemCodes.PresetNameTaken);
            check("D538 changing only the case of its own name is fine", (await FilterPresetEndpoints.RenameAsync(db, ana, friends, weekend.Preset.Id, "WEEKEND NEARBY", 2, now, default)).Preset is { Revision: 3 });
            check("D538 another member can't rename it", Code(await FilterPresetEndpoints.RenameAsync(db, bob, friends, weekend.Preset.Id, "Mine now", 3, now, default)) == ProblemCodes.NotAvailable);
            check("D538 nor through another mode", Code(await FilterPresetEndpoints.RenameAsync(db, ana, dating, weekend.Preset.Id, "Moved", 3, now, default)) == ProblemCodes.NotAvailable);
        }

        // Export, deletion of one, and deletion with the account.
        await using (var db = new SwoovrDbContext(options))
        {
            var export = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == ana), now, default));
            check("D538 the export carries the member's presets with their values", export.Contains("\"filterPresets\":[", StringComparison.Ordinal)
                && export.Contains("WEEKEND NEARBY", StringComparison.Ordinal) && export.Contains("\"maxDistanceKm\":250", StringComparison.Ordinal));
            var bobs = JsonSerializer.Serialize(await DataExportBuilder.BuildAsync(db, await db.Accounts.SingleAsync(a => a.Id == bob), now, default));
            check("D538 never another member's presets", !bobs.Contains("WEEKEND NEARBY", StringComparison.Ordinal));
            await db.FilterPresets.Where(p => p.Id == weekend.Preset!.Id && p.AccountId == ana).ExecuteDeleteAsync();
            check("D538 a deleted preset frees its slot", (await List(ana, friends)).Presets.Count == 4 && (await Save(ana, friends, "Fresh")).Preset is not null);
        }
        await using (var db = new SwoovrDbContext(options))
        {
            db.Accounts.Remove(await db.Accounts.SingleAsync(a => a.Id == ana));
            await db.SaveChangesAsync();
            check("D538 presets go with the account", !await db.FilterPresets.AnyAsync(p => p.AccountId == ana) && await db.FilterPresets.AnyAsync(p => p.AccountId == bob));
        }
    }
}
