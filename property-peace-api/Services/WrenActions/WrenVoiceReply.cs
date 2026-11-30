using System.Globalization;
using System.Text.RegularExpressions;
using brownstone_hub_api.Dtos.AICopilot;

namespace brownstone_hub_api.Services.WrenActions;

public static class WrenVoiceReply
{
    private const int MaxReplyLength = 900;
    private const string Confirm = "Select Confirm when you're ready.";
    private static readonly CultureInfo CurrencyCulture = CultureInfo.GetCultureInfo("en-US");
    private static readonly Regex NonSpeechMarkup = SpeechPattern(
        @"```[\s\S]*?(?:```|\z)|`[^`\r\n]+`|!?\[[^\]\r\n]*\]\([^\r\n]*?\)|<[^>\r\n]+>|^[ \t]*(?:#{1,6}|[-*+]|\d+[.)])\s+|\*\*|__",
        RegexOptions.Multiline);
    private static readonly Regex SentenceBoundary = SpeechPattern(@"(?<=[.!?])\s+|[\r\n]+");
    private static readonly Regex SpokenWhitespace = SpeechPattern(@"\s+");
    private static readonly Regex WordBoundary = SpeechPattern(@"[^\p{L}\p{N}]+");
    private static readonly Regex PrivateOrOpaqueText = SpeechPattern(
        @"\[[A-Z][A-Z_]+\]|\b(?:https?://|www\.)\S+|(?<!\S)/(?:api|landlord|tenant|vendor)/\S+|\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex VisualDeferral = SpeechPattern(
        @"(?:^|[,;]\s+|\s+and\s+)(?:(?:the\s+)?details\s+(?:are|is)|I(?:['’]ve|\s+have|\s+put|\s+included)|(?:for|with)\s+(?:more|additional|the\s+full)\s+details|(?:please\s+)?(?:see|check|review|read|look\s+at|refer\s+to)|you(?:\s+(?:can|will)|['’]ll)\s+(?:see|find))\b.*\b(?:chat|above|below|more details|the details|cards?|table|breakdown)\b",
        RegexOptions.IgnoreCase);

    public static string Build(WrenChatResponseDto response, IEnumerable<string?> sensitiveValues,
        IEnumerable<string?>? exactAllowedDisplayValues = null)
    {
        if (response.Sources.Any(source => source.Kind == "tenant-contacts"))
            return response.Items.Count switch
            {
                0 => "I couldn't find a matching tenant.",
                1 => "I found a matching tenant. Tenant contact information is private.",
                _ => "I found multiple tenant records. Tenant contact information is private."
            };

        // The visual response keeps its full detail. Only server-approved display labels can bypass exact-name redaction in speech.
        var speech = new WrenChatResponseDto
        {
            Content = response.Content,
            FollowUpQuestion = response.FollowUpQuestion,
            Metrics = response.Metrics,
            Items = response.Items
        };
        var allowedLabels = exactAllowedDisplayValues?.Where(value =>
        {
            var redacted = WrenDataBoundary.Redact(value, WrenRedactionProfile.GeneratedOutput);
            return redacted.RedactionCount == 0 ||
                redacted.RedactionCount == 1 && redacted.Text.Contains("[ADDRESS]", StringComparison.Ordinal);
        });
        WrenDataBoundary.SanitizeResponse(speech, sensitiveValues, allowedLabels);

        var pending = string.Equals(response.PendingConfirmation?.Status, "pending", StringComparison.OrdinalIgnoreCase);
        var lastPart = pending ? Confirm : Sentence(SpeechClauses(speech.FollowUpQuestion).FirstOrDefault());
        var budget = MaxReplyLength - (lastPart.Length == 0 ? 0 : lastPart.Length + 1);
        var spoken = string.Empty;
        bool Add(string text)
        {
            var part = Sentence(text);
            if (part.Length == 0 || ContainsPhrase(spoken, part)) return false;
            var answer = JoinParts(spoken, part);
            if (answer.Length > budget) return false;
            spoken = answer;
            return true;
        }

        foreach (var clause in SpeechClauses(speech.Content).Take(4)) Add(clause);

        var newDetails = 0;
        foreach (var metric in speech.Metrics)
        {
            var label = SpeechField(metric.Label);
            var value = SpeechField(metric.Value);
            if (label.Length == 0 || value.Length == 0) continue;
            if (metric.Money && decimal.TryParse(value, NumberStyles.Currency, CurrencyCulture, out var amount))
                value = amount.ToString("C", CurrencyCulture);
            if (ContainsPhrase(spoken, label) && ContainsPhrase(spoken, value)) continue;
            if (Add($"{label.TrimEnd('.')}, {value}") && ++newDetails == 3) break;
        }

        foreach (var item in speech.Items)
        {
            if (newDetails == 3) break;
            var title = SpeechField(item.Title);
            if (title.Length == 0) continue;
            var detail = SpeechClauses(item.Detail).Concat(SpeechClauses(item.Value))
                .Where(value => !ContainsPhrase(spoken, value) && !ContainsPhrase(title, value))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (detail.Length == 0 && (!string.IsNullOrWhiteSpace(item.Detail) || !string.IsNullOrWhiteSpace(item.Value))) continue;
            var description = detail.Length == 0 ? title : $"{title.TrimEnd('.')}, {string.Join(' ', detail.Select(Sentence))}";
            if (Add(description)) newDetails++;
        }

        if (pending && spoken.Length == 0) spoken = "I've prepared the requested change.";
        if (lastPart.Length > 0 && !ContainsPhrase(spoken, lastPart)) spoken = JoinParts(spoken, lastPart);
        return spoken.Length == 0 ? "I couldn't give a reliable spoken answer to that." : spoken;
    }

    private static IEnumerable<string> SpeechClauses(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) yield break;
        foreach (var fragment in SentenceBoundary.Split(NonSpeechMarkup.Replace(value, " ")))
        {
            var text = CleanClause(fragment);
            if (text.Length > 0) yield return text;
        }
    }

    private static string SpeechField(string value) => CleanClause(NonSpeechMarkup.Replace(value, " "));

    private static string CleanClause(string value)
    {
        var text = SpokenWhitespace.Replace(value, " ").Trim();
        var deferral = VisualDeferral.Match(text);
        if (deferral.Success) text = text[..deferral.Index].TrimEnd(' ', ',', ';');
        return PrivateOrOpaqueText.IsMatch(text) || !text.Any(char.IsLetterOrDigit) ? "" : text;
    }

    private static string Sentence(string? value)
    {
        var text = value?.Trim().TrimEnd(' ', ':', ',', ';') ?? "";
        return text.Length == 0 || text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    private static bool ContainsPhrase(string text, string phrase)
    {
        var words = WordBoundary.Replace(phrase, " ").Trim();
        return words.Length > 0 && $" {WordBoundary.Replace(text, " ").Trim()} "
            .Contains($" {words} ", StringComparison.OrdinalIgnoreCase);
    }

    private static string JoinParts(string first, string second) => first.Length == 0 ? second : $"{first} {second}";

    private static Regex SpeechPattern(string pattern, RegexOptions options = RegexOptions.None) =>
        new(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
}
