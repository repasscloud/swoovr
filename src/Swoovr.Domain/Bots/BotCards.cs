using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Swoovr.Domain;

/// <summary>
/// D507 (#765): what choosing an option does. A closed list: nothing a card says can run code, open a web address or pick a
/// provider. <see cref="Link"/> opens a Swoovr screen named by a key from <see cref="BotLinks"/>, in the member's own client.
/// </summary>
public enum BotCardAction { Goto, Link, Back, Menu, HandoffOffer, HandoffAccept, HandoffDecline, HandoffCancel, Restart, End }

/// <summary>One option on a card: a stable id (what the member's choice names), the label they see, the action and its target
/// (a step id for Goto, a link key for Link, nothing otherwise).</summary>
public sealed record BotCardOption(string Id, string Label, BotCardAction Action, string? Target = null);

/// <summary>A card the bot sends: a prompt and its options. NodeId names a card that isn't a flow step (D510's waiting card).</summary>
public sealed record BotCardOutput(string Prompt, IReadOnlyList<BotCardOption> Options, string? NodeId = null) : BotOutput;

/// <summary>
/// D507: an official bot's card in a chat, one per BotCard message (cascade). Only the newest card in a conversation can be
/// answered: a newer card supersedes it, and a choice closes it. The options are stored as the bot sent them, so a later flow
/// edit never changes what a member was offered.
/// </summary>
public sealed class BotCard
{
    public Guid MessageId { get; set; }
    public Guid ConversationId { get; set; }
    public int SchemaVersion { get; set; } = BotCardPolicy.SchemaVersion;
    public Guid? FlowVersionId { get; set; }
    public string? NodeId { get; set; }
    public string Prompt { get; set; } = "";
    /// <summary>The options as JSON (<see cref="BotCardPolicy.Write"/>).</summary>
    public string Options { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SupersededAt { get; set; }
    public string? ChosenOptionId { get; set; }
    public DateTimeOffset? ChosenAt { get; set; }
}

public enum BotChoiceRefusal { None, NotFound, Stale, UnknownOption, LinkOnly }

/// <summary>
/// D507: card rules. Limits, a readable text version for clients and notifications that don't know cards (also what typing
/// a number or a label matches), and the checks on a member's choice.
/// </summary>
public static partial class BotCardPolicy
{
    public const int SchemaVersion = 1, MaxOptions = 8, PromptMax = 600, LabelMax = 60, IdMax = 32;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,31}$")]
    private static partial Regex IdPattern();

    public static bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>Whether a card may be sent: a clean prompt, 1–8 options with unique valid ids, clean short labels, and a target
    /// exactly where the action needs one (a known link key for Link).</summary>
    public static bool Valid(BotCardOutput card)
    {
        if (MessagingPolicy.CleanText(card.Prompt) != card.Prompt || card.Prompt.Length > PromptMax) return false;
        if (card.Options.Count is 0 or > MaxOptions || card.Options.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count() != card.Options.Count) return false;
        return card.Options.All(o => ValidId(o.Id) && MessagingPolicy.CleanText(o.Label) == o.Label && o.Label.Length <= LabelMax && !o.Label.Contains('\n')
            && o.Action switch
            {
                BotCardAction.Goto => ValidId(o.Target),
                BotCardAction.Link => BotLinks.Known(o.Target),
                _ => o.Target is null,
            });
    }

    /// <summary>The card as plain text: the prompt, then the options numbered. Stored as the message body.</summary>
    public static string Fallback(string prompt, IReadOnlyList<BotCardOption> options)
    {
        var text = new StringBuilder(prompt).Append("\n\n");
        for (var i = 0; i < options.Count; i++) text.Append(i + 1).Append(". ").Append(options[i].Label).Append(i < options.Count - 1 ? "\n" : "");
        var result = text.ToString();
        return result.Length <= MessagingPolicy.TextMax ? result : result[..MessagingPolicy.TextMax].TrimEnd();
    }

    /// <summary>The action's wire name (kebab case: "handoff-offer"), as clients and stored options spell it.</summary>
    public static string ActionWire(BotCardAction action) => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(action.ToString());

    public static string Write(IReadOnlyList<BotCardOption> options) => System.Text.Json.JsonSerializer.Serialize(options, Json);

    public static IReadOnlyList<BotCardOption> Read(string json)
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<List<BotCardOption>>(json, Json) ?? []; }
        catch (System.Text.Json.JsonException) { return []; }
    }

    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web)
    { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.KebabCaseLower) } };

    /// <summary>
    /// Whether a member may choose this option now. Only the conversation's newest open card can be answered, once; an id the
    /// card never offered is refused; a link is opened in the client, never "chosen".
    /// </summary>
    public static BotChoiceRefusal CanChoose(BotCard? card, string? optionId)
    {
        if (card is null) return BotChoiceRefusal.NotFound;
        if (card.SupersededAt is not null || card.ChosenAt is not null) return BotChoiceRefusal.Stale;
        var option = Read(card.Options).FirstOrDefault(o => o.Id == optionId);
        if (option is null) return BotChoiceRefusal.UnknownOption;
        return option.Action == BotCardAction.Link ? BotChoiceRefusal.LinkOnly : BotChoiceRefusal.None;
    }

    /// <summary>Lower case, accents and punctuation removed, spaces collapsed: what typed text and labels are compared as.</summary>
    public static string Normalise(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var decomposed = text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var kept = new StringBuilder();
        foreach (var c in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            kept.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }
        return string.Join(' ', kept.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Typed text that picks an option of the open card: its number ("2"), or its label exactly (ignoring case, accents and
    /// punctuation). Null when nothing, or more than one option, matches. Link options aren't typed choices.
    /// </summary>
    public static BotCardOption? Typed(string? text, IReadOnlyList<BotCardOption> options)
    {
        var typed = Normalise(text);
        if (typed.Length == 0) return null;
        if (int.TryParse(typed, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            return number >= 1 && number <= options.Count && options[number - 1].Action != BotCardAction.Link ? options[number - 1] : null;
        var matches = options.Where(o => o.Action != BotCardAction.Link && Normalise(o.Label) == typed).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }
}

/// <summary>
/// D507: the Swoovr screens a card may link to. Keys only: each client maps a key to its own route (the web in
/// <c>BotCardText.Path</c>). Unknown keys can't be published or sent.
/// </summary>
public static class BotLinks
{
    public const string Explore = "explore", Profile = "profile", Photos = "photos", Safety = "safety", SafetyAdvice = "safety-advice", Report = "report",
        MeetingSafety = "meeting-safety", Support = "support", Connections = "connections", Travel = "travel", Guidelines = "community-guidelines";

    public static readonly IReadOnlyList<string> All = [Explore, Profile, Photos, Safety, SafetyAdvice, Report, MeetingSafety, Support, Connections, Travel, Guidelines];

    public static bool Known(string? key) => key is not null && All.Contains(key);
}
