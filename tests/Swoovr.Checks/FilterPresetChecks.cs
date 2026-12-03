using System.Text.Json;
using System.Text.Json.Nodes;
using Swoovr.Api.Profiles;
using Swoovr.Contracts;
using Swoovr.Domain;

/// <summary>
/// D538 (DEFAULT, #837): filter preset rules without a database. Names (trimmed, collapsed, 1–40, no control or invisible
/// characters, compared ignoring case), the five-slot limit, and applying a snapshot today: every member-settable filter
/// field is carried by name (so a field added later needs no change here), unknown and unreadable fields are ignored with
/// a notice, a plan that no longer includes a field narrows it (distance) or turns it off (Most in common first) with a
/// notice and never broadens, intentions and profile details no longer offered are left out with a notice, and a preset
/// that applies cleanly has no notices.
/// </summary>
static class FilterPresetChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Filter preset check failed: " + what); checks++; }
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // Names.
        Expect(FilterPresetPolicy.Name("  Weekend   nearby ", out var name) == PresetNameError.None && name == "Weekend nearby", "trimmed and collapsed");
        Expect(FilterPresetPolicy.Name("   ", out _) == PresetNameError.Empty && FilterPresetPolicy.Name(null, out _) == PresetNameError.Empty, "empty refused");
        Expect(FilterPresetPolicy.Name(new string('a', 40), out _) == PresetNameError.None && FilterPresetPolicy.Name(new string('a', 41), out _) == PresetNameError.TooLong, "40 characters at most");
        Expect(FilterPresetPolicy.Name("Late\u0000night", out _) == PresetNameError.Invalid && FilterPresetPolicy.Name("Hidden​name", out _) == PresetNameError.Invalid
            && FilterPresetPolicy.Name("Right‮left", out _) == PresetNameError.Invalid, "control and invisible formatting characters refused");
        Expect(FilterPresetPolicy.Name("Café ☕ friends", out _) == PresetNameError.None, "letters and symbols are fine");
        Expect(FilterPresetPolicy.Key("Weekend") == FilterPresetPolicy.Key("WEEKEND"), "names compare ignoring case");

        // D137, Q223 223.1 A (CONFIRMED): saving presets is part of both paid plans.
        Expect(!FilterPresetPolicy.CanSave(PlanTier.Free) && FilterPresetPolicy.CanSave(PlanTier.Plus) && FilterPresetPolicy.CanSave(PlanTier.Premium), "saving needs Plus or Premium");

        // The limit.
        Expect(FilterPresetPolicy.MaxPerMode == 5, "DEFAULT five per mode");
        Expect(FilterPresetPolicy.FreeSlot([]) == 1 && FilterPresetPolicy.FreeSlot([1, 2, 4]) == 3 && FilterPresetPolicy.FreeSlot([1, 2, 3, 4, 5]) is null, "lowest free slot, none when full");

        // Distance under a plan: never wider, never removed.
        Expect(FilterPresetPolicy.Distance(250, PlanTier.Free, out var narrowed, out _) == 50 && narrowed, "a Plus distance narrows to the Free maximum");
        Expect(FilterPresetPolicy.Distance(250, PlanTier.Plus, out narrowed, out _) == 250 && !narrowed, "kept on Plus");
        Expect(FilterPresetPolicy.Distance(30, PlanTier.Free, out narrowed, out _) == 50 && !narrowed, "snapped to its band (#90)");
        Expect(FilterPresetPolicy.Distance(null, PlanTier.Free, out narrowed, out var bad) is null && !narrowed && !bad, "any distance stays any");
        Expect(FilterPresetPolicy.Distance(900, PlanTier.Premium, out _, out bad) is null && bad, "out of range is invalid");

        // The snapshot's fields are the member-settable filter fields, never server-owned ones.
        foreach (var field in new[] { "minAge", "maxAge", "requiredChips", "requiredMatch", "excludedChips", "idVerifiedOnly", "visitors", "maxDistanceKm", "sort", "details", "photoVerifiedOnly", "availableNow", "hideDeclined" })
            Expect(FilterPresetEndpoints.Fields.Contains(field), "carried: " + field);
        foreach (var field in new[] { "mode", "plusAvailable", "distanceOptions", "detailOptions" })
            Expect(!FilterPresetEndpoints.Fields.Contains(field), "never stored: " + field);

        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), gone = Guid.NewGuid();
        var chips = new HashSet<Guid> { a, b };
        string Snap(FilterUpdate update) => JsonSerializer.Serialize(update, web);
        var full = new FilterUpdate(25, 40, [a], "all", [b], true, "current", 250, "compatibility", [new DetailFilter("smoking", "mustNot", ["often"])], true,
            AvailableNow: true, HideDeclined: true);

        // Applies cleanly on Plus: every value, no notices.
        var (view, notices) = FilterPresetEndpoints.Restore(Snap(full), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(view is not null && notices.Count == 0, "clean on Plus");
        Expect(view!.MinAge == 25 && view.MaxAge == 40 && view.RequiredChips.SequenceEqual([a]) && view.RequiredMatch == "all" && view.ExcludedChips.SequenceEqual([b])
            && view.IdVerifiedOnly && view.PhotoVerifiedOnly && view.Visitors == "current" && view.MaxDistanceKm == 250 && view.Sort == "compatibility"
            && view.Details is [{ Detail: "smoking", Mode: "mustNot" }], "every value carried");
        // Merge chain (3 December 2026): Available now (D526) and Hide people I've declined (D536) are saved and applied too.
        Expect(view.AvailableNow && view.HideDeclined, "Available now and Hide people I've declined carried");
        var (plain, _) = FilterPresetEndpoints.Restore(Snap(full with { AvailableNow = false, HideDeclined = false }), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(plain is { AvailableNow: false, HideDeclined: false }, "off stays off");
        Expect(view.Mode == ConnectionModeIds.Friends && view.PlusAvailable, "server-owned values come from today, not the preset");

        // Downgraded to Free: the distance narrows and sorting goes back to most recent, each with a notice; the rest applies.
        (view, notices) = FilterPresetEndpoints.Restore(Snap(full), ConnectionModeIds.Friends, chips, PlanTier.Free);
        Expect(view!.MaxDistanceKm == 50 && view.Sort == "recent" && !view.PlusAvailable, "plan fields narrowed or off");
        Expect(notices.Select(n => n.Code).Order().SequenceEqual(["plan-distance", "plan-sort"]), "both plan changes are told");
        Expect(notices.Single(n => n.Code == "plan-distance").Text.Contains("50 km", StringComparison.Ordinal), "the notice says what applies instead");
        Expect(view.MinAge == 25 && view.IdVerifiedOnly && view.PhotoVerifiedOnly && view.RequiredChips.SequenceEqual([a]) && view.AvailableNow && view.HideDeclined, "the rest still applies");

        // A server-owned value in a snapshot is ignored as unknown; it never overrides today's plan.
        var forged = JsonNode.Parse(Snap(full))!.AsObject(); forged["plusAvailable"] = true; forged["distanceOptions"] = new JsonArray(500);
        (view, notices) = FilterPresetEndpoints.Restore(forged.ToJsonString(), ConnectionModeIds.Friends, chips, PlanTier.Free);
        Expect(!view!.PlusAvailable && !view.DistanceOptions!.Contains(500) && notices.Any(n => n.Code == "unknown"), "server-owned values can't be forged");

        // Intentions and profile details no longer offered are left out and told.
        var stale = full with { RequiredChips = [a, gone], Details = [new DetailFilter("smoking", "mustNot", ["often"]), new DetailFilter("relationship-status", "must", ["single"])] };
        (view, notices) = FilterPresetEndpoints.Restore(Snap(stale), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(view!.RequiredChips.SequenceEqual([a]) && notices.Any(n => n.Code == "chips-gone" && n.Text.StartsWith("One intention", StringComparison.Ordinal)), "a removed intention");
        Expect(view.Details is [{ Detail: "smoking" }] && notices.Any(n => n.Code == "details-gone"), "a detail not filterable in this mode");

        // Unknown and unreadable fields: ignored, told, never fatal.
        var odd = JsonNode.Parse(Snap(full))!.AsObject();
        odd["retiredFilter"] = "x"; odd["minAge"] = "not a number";
        (view, notices) = FilterPresetEndpoints.Restore(odd.ToJsonString(), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(view!.MinAge is null && view.MaxAge == 40 && notices.Any(n => n.Code == "unknown") && notices.Any(n => n.Code == "invalid"), "unknown and unreadable fields");
        var badEnum = JsonNode.Parse(Snap(full))!.AsObject(); badEnum["visitors"] = "sometimes";
        (view, notices) = FilterPresetEndpoints.Restore(badEnum.ToJsonString(), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(view!.Visitors == "both" && notices.Any(n => n.Code == "invalid"), "a value no longer allowed");
        (view, notices) = FilterPresetEndpoints.Restore("[1,2]", ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(view is null, "not an object: can't be applied");

        // A field a later release adds (here: one this version doesn't have) is carried only once both records have it;
        // a field missing from an older preset takes the default (off), never the member's current value.
        var older = JsonNode.Parse(Snap(full))!.AsObject(); older.Remove("photoVerifiedOnly");
        (view, notices) = FilterPresetEndpoints.Restore(older.ToJsonString(), ConnectionModeIds.Friends, chips, PlanTier.Plus);
        Expect(!view!.PhotoVerifiedOnly && notices.Count == 0, "an older preset without a field takes its default");
        // Names are matched ignoring case (older writers).
        var cased = new JsonObject { ["MinAge"] = 30 };
        (view, notices) = FilterPresetEndpoints.Restore(cased.ToJsonString(), ConnectionModeIds.Friends, chips, PlanTier.Free);
        Expect(view!.MinAge == 30 && notices.Count == 0, "field names ignore case");

        Console.WriteLine($"PASS: {checks} filter preset checks (D538).");
    }
}
