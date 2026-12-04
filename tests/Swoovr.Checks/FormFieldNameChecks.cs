using System.Text.RegularExpressions;

/// <summary>
/// Issue 891: a form field named after a property of the form element hides that property in the browser. In an enhanced
/// Admin form (data-enhance="true") blazor.web.js reads form.action, form.method, form.target and form.enctype to build the
/// request, so radios named "action" made "Record decision" on Social links post to "/[object RadioNodeList]" and 404.
/// No field in a .razor file under src/ may use one of these names, enhanced or not, because a form can become enhanced
/// later and site scripts call form.requestSubmit(). "id" and "name" aren't listed: nothing reads form.id or form.name, and
/// existing place and safety-resource forms post a field called "name".
/// </summary>
static class FormFieldNameChecks
{
    static readonly string[] Reserved = ["action", "method", "target", "enctype", "encoding", "submit", "reset", "elements", "length",
        "requestSubmit", "acceptCharset", "noValidate", "checkValidity", "reportValidity", "autocomplete"];

    public static void Run()
    {
        var root = Root();
        var src = Path.Combine(root, "src");
        var field = new Regex("<(input|select|textarea|button)\\b[^>]*?\\bname=\"(" + string.Join("|", Reserved) + ")\"", RegexOptions.Compiled);
        var files = 0;
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*.razor", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")) continue;
            files++;
            var text = File.ReadAllText(file);
            foreach (Match m in field.Matches(text))
            {
                var line = text[..m.Index].Count(c => c == '\n') + 1;
                problems.Add($"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{line} names a field \"{m.Groups[2].Value}\"");
            }
        }
        if (files < 50) throw new Exception($"Form field name check failed: only {files} .razor files found under src/.");
        if (problems.Count > 0)
            throw new Exception("Form field name check failed (Issue 891: a field named after a form property hides it, and enhanced forms post to the wrong address): "
                + string.Join("; ", problems));
        Console.WriteLine($"PASS: no form field in {files} .razor files hides a form property (Issue 891: action, method, target, enctype and the rest).");
    }

    static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Swoovr.sln"))) return dir.FullName;
        throw new Exception("Form field name checks need the repository (Swoovr.sln not found above the checks).");
    }
}
