using System.Text.Json;
using System.Text.RegularExpressions;
using Swoovr.Client;
using Swoovr.Domain;

/// <summary>
/// D502 (1 December 2026): accessible photo and correction dialogs, and "report received" under Safety. These checks
/// cover the source: every modal overlay in the member web renders through ModalFocus (the one shared focus behaviour,
/// dialog-focus.js), MemberDialog uses it too, the correction prompts can't be dismissed, and the notification centre
/// labels the report-received note Safety. The accessibility-interactions browser suite presses the actual keys.
/// </summary>
static class DialogFocusChecks
{
    public static void Run()
    {
        var checks = 0;
        void Expect(bool condition, string what) { if (!condition) throw new Exception("Dialog focus check failed: " + what); checks++; }

        // The notification centre's groups: the report-received note sits under Safety (D487 note, D502 group).
        Expect(JsonNamingPolicy.CamelCase.ConvertName(nameof(NotificationKind.ReportReceived)) == "reportReceived", "the API names the kind reportReceived");
        Expect(NotificationText.KindLabel("reportReceived") == "Safety", "report received is grouped under Safety");
        Expect(NotificationText.KindLabel("account") == "Your account", "account notices stay under Your account");

        var root = Root();
        string Read(string file) => File.ReadAllText(Path.Combine(root, file));
        var script = Read("src/Swoovr.Web/wwwroot/dialog-focus.js");
        Expect(script.Contains("window.swoovrDialog") && script.Contains("open(root)") && script.Contains("release(back)"), "one shared helper opens and releases a dialog");
        Expect(Read("src/Swoovr.Web/Components/App.razor").Contains("@Assets[\"dialog-focus.js\"]"), "the member web loads the helper");
        var modal = Read("src/Swoovr.Web.Client/UI/ModalFocus.razor");
        Expect(modal.Contains("swoovrDialog.open") && modal.Contains("\"release\"") && modal.Contains("OnEscape.HasDelegate"), "ModalFocus uses the helper, and Escape closes only when the caller allows it");
        var member = Read("src/Swoovr.Web.Client/UI/MemberDialog.razor");
        Expect(member.Contains("<ModalFocus") && member.Contains("OnEscape=\"CloseAsync\"") && !member.Contains("data-focus-sentinel"), "MemberDialog shares the behaviour instead of its own sentinels");

        // Every overlay in the member web goes through ModalFocus. The lightbox and the person viewer keep their own
        // focus handling (sentinels, focus in and back), which predates D502 and their suites check.
        var own = new[] { "UI/PhotoLightbox.razor", "Profiles/PersonPhotoViewer.razor" };
        var client = Path.Combine(root, "src/Swoovr.Web.Client");
        foreach (var file in Directory.EnumerateFiles(client, "*.razor", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(client, file).Replace('\\', '/');
            var text = File.ReadAllText(file);
            if (own.Contains(relative)) { Expect(text.Contains("data-focus-sentinel") && text.Contains("FocusAsync"), relative + " keeps its own focus handling"); continue; }
            Expect(!Regex.IsMatch(text, "<div[^>]*class=\"[^\"]*\\b(ph-overlay|dialog-backdrop)\\b"), relative + ": an overlay renders through ModalFocus, not a plain div");
        }
        foreach (var file in new[] { "Profiles/PhotoPicker.razor", "Profiles/PhotoViewer.razor", "Profiles/PhotosPanel.razor", "Profiles/AlbumPanel.razor" })
        {
            var text = Read("src/Swoovr.Web.Client/" + file);
            var opened = Regex.Matches(text, "<ModalFocus Class=\"ph-overlay[^\"]*\"[^\n]*").Select(m => m.Value).ToList();
            Expect(opened.Count > 0 && opened.All(tag => tag.Contains("OnEscape=") && tag.Contains("OnBackdrop=")), file + ": the photo overlays close on Escape and on the backdrop");
        }

        // D166 / D429: the member must answer the correction prompts; no Escape, no backdrop close and no "later".
        foreach (var file in new[] { "Account/DobCorrectionPrompt.razor", "Account/NameCorrectionPrompt.razor" })
        {
            var text = Read("src/Swoovr.Web.Client/" + file);
            var tag = Regex.Match(text, "<ModalFocus[^\n]*").Value;
            Expect(tag.Length > 0 && !tag.Contains("OnEscape") && !tag.Contains("OnBackdrop"), file + " can't be dismissed");
            Expect(!Regex.IsMatch(text, ">\\s*(Later|Not now|Skip|Remind me later)\\s*<", RegexOptions.IgnoreCase), file + " has no later button");
            Expect(text.Contains("data-dialog-initial"), file + " moves focus to its heading");
        }

        // The desktop filter sheet is sticky: `inset: auto` must come before `top`, or it resets top and the sheet scrolls away
        // (the same pattern PR 726 fixed for the Me side nav).
        var css = Read("src/Swoovr.Web/wwwroot/app.css");
        var sheet = Regex.Match(css, @"\.sheet\[popover\] \{ display: block; position: sticky;[^}]*\}").Value;
        Expect(sheet.Length > 0 && sheet.IndexOf("inset: auto", StringComparison.Ordinal) < sheet.IndexOf("top:", StringComparison.Ordinal), "the desktop filter sheet sets inset before top, so it stays sticky");
        // WCAG 1.4.10: at 200% text on a 320px screen the policy pages' support address wraps inside its button.
        Expect(Regex.IsMatch(css, @"\.policy-help-actions a \{[^}]*min-width: 0;[^}]*overflow-wrap: anywhere;"), "the policy help buttons can wrap a long address");

        Console.WriteLine($"PASS: accessible dialogs and report received under Safety (D502), {checks} checks; the accessibility-interactions browser suite presses the keys.");
    }

    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Swoovr.sln"))) return dir.FullName;
        throw new Exception("Dialog focus checks need the repository (Swoovr.sln not found above the checks).");
    }
}
