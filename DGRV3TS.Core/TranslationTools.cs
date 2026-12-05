using System.Text;
using System.Text.RegularExpressions;

namespace DGRV3TS.Core;

public sealed record TranslationIssue(string Message);

/// <summary>Checks raw translation tokens and produces a separate readable preview.</summary>
public static class TranslationTools
{
    private static readonly Regex Tokens = new(
        @"<[^<>\r\n]+>|(?<![\p{L}\p{N}_])MAKE_[\p{L}\p{N}_]+(?=\()|(?<!\{)\{(?:[0-9]+|[\p{L}_][\p{L}\p{N}_]*)(?:,-?[0-9]+)?(?::[^{}\r\n]+)?\}(?!\})|%%|%(?:[0-9]+\$)?[-+#0 ']*(?:\*|[0-9]+)?(?:\.(?:\*|[0-9]+))?(?:hh|ll|[hlLjzt])?[diuoxXfFeEgGaAcspn]",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PreviewControls = new(
        @"</?CLT(?:=[^<>\r\n]*)?>|<PLATFORM_(?:PC|CONSOLE)>|<SIGNAL_(?:NDR|ALT|NOSWAP|CBL|OE|AutoTL)>",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public static IReadOnlyList<TranslationIssue> Validate(string original, string translation, IEnumerable<string> variableTokens)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(translation);
        ArgumentNullException.ThrowIfNull(variableTokens);
        if (string.IsNullOrWhiteSpace(translation)) return Array.Empty<TranslationIssue>();
        var variables = variableTokens.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal)
            .OrderByDescending(t => t.Length).ThenBy(t => t, StringComparer.Ordinal).ToArray();
        var before = Count(original, variables);
        var after = Count(translation, variables);
        return before.Keys.Union(after.Keys, StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal)
            .Where(t => before.GetValueOrDefault(t) != after.GetValueOrDefault(t)
                && (before.ContainsKey(t) || !IsTextVariable(t)))
            .Select(t => new TranslationIssue($"Token {t}: {before.GetValueOrDefault(t)} nell'originale, {after.GetValueOrDefault(t)} nella traduzione."))
            .ToArray();
    }

    // A known glossary token can express new translated prose. Tokens already in the
    // source, controls and format placeholders still have to keep their original count.
    private static bool IsTextVariable(string token) =>
        token.Length > 4 && token.StartsWith("VAR_", StringComparison.Ordinal) && token.All(VariableCatalog.IsWord);

    private static Dictionary<string, int> Count(string text, string[] variables)
    {
        text = GameTextEscapes.MaskLineBreaks(text);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var occupied = new bool[text.Length];
        var matches = Tokens.Matches(text).Cast<Match>().ToArray();
        // Reserve complete dictionary tokens first, including v25's <NAME>_MS suffixes.
        // A shorter dictionary word inside a game tag must never consume that tag.
        foreach (var token in variables)
            for (var index = 0; index <= text.Length - token.Length;)
            {
                var found = text.IndexOf(token, index, StringComparison.Ordinal);
                if (found < 0) break;
                var end = found + token.Length;
                if ((!VariableCatalog.IsWord(token[0]) || found == 0 || !VariableCatalog.IsWord(text[found - 1]))
                    && (!VariableCatalog.IsWord(token[^1]) || end == text.Length || !VariableCatalog.IsWord(text[end]))
                    && !occupied.AsSpan(found, token.Length).Contains(true)
                    && !matches.Any(match => match.Index < end && match.Index + match.Length > found
                        && (match.Index < found || match.Index + match.Length > end)))
                {
                    Add(token);
                    Array.Fill(occupied, true, found, token.Length);
                }
                index = end;
            }
        foreach (var match in matches)
            if (match.Value != "%%" && !occupied.AsSpan(match.Index, match.Length).Contains(true)) Add(match.Value);
        return counts;
        void Add(string token) => counts[token] = counts.GetValueOrDefault(token) + 1;
    }

    public static string PreviewText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return GameTextEscapes.Expand(PreviewControls.Replace(text, ""));
    }

    /// <summary>Removes physical and game-style line breaks at the end of dialogue text.</summary>
    public static string TrimTrailingLineBreaks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || text[^1] is not ('n' or '\r' or '\n')) return text;

        var end = 0;
        for (var index = 0; index < text.Length;)
        {
            var length = GameTextEscapes.ReadEscape(text.AsSpan(index), out var value);
            if (length == 0)
            {
                length = 1;
                value = text[index];
            }
            index += length;
            if (value is not ('\r' or '\n')) end = index;
        }
        return end == text.Length ? text : text[..end];
    }

    internal static string PrepareTranslationForExport(string text) =>
        GameTextEscapes.NormalizeLineBreaks(TrimTrailingLineBreaks(text));

    /// <summary>Encodes dialogue line breaks for formats that store game text directly.</summary>
    public static string EscapeLineBreaks(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = GameTextEscapes.NormalizeLineBreaks(text);
        var index = text.IndexOf('\n');
        if (index < 0) return text;

        var result = new StringBuilder(text.Length);
        var start = 0;
        while (index >= 0)
        {
            // A literal "\r" before the break must not become part of a game-style CRLF escape.
            var slashEnd = index > start && text[index - 1] == 'r' ? index - 1 : index;
            var slashStart = slashEnd;
            while (slashStart > start && text[slashStart - 1] == '\\') slashStart--;
            result.Append(text.AsSpan(start, slashEnd - start));
            if ((slashEnd - slashStart) % 2 != 0) result.Append('\\');
            result.Append(text.AsSpan(slashEnd, index - slashEnd));
            result.Append(@"\n");
            start = index + 1;
            index = text.IndexOf('\n', start);
        }
        return result.Append(text.AsSpan(start)).ToString();
    }
}
