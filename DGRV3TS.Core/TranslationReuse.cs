namespace DGRV3TS.Core;

/// <summary>v25 translation-memory reuse without changing existing work or duplicating provenance.</summary>
public static class TranslationReuse
{
    public const string Marker = "<SIGNAL_AutoTL>";

    public static bool IsUntranslated(TranslationEntry entry) =>
        !entry.HasTranslation && string.IsNullOrWhiteSpace(entry.Translation);

    public static bool SupportsAutomaticReuse(string? path) => Path.GetExtension(path ?? "").ToLowerInvariant()
        is ".po" or ".vo" or ".xlsx";

    /// <summary>Keeps a known language-neutral cue when memory has no suitable translation.</summary>
    public static string? GetUnchangedCue(string original)
    {
        var source = CandidateText(original);
        if (!source.Contains("...", StringComparison.Ordinal) && !source.Contains('…')) return null;
        var content = TranslationTools.PreviewText(source).Trim();
        if (content is "..." or "…") return source;
        if (source.StartsWith("<CLT=cltSYSTEM>", StringComparison.Ordinal)
            && content.Equals("*click...*", StringComparison.OrdinalIgnoreCase)) return source;
        return null;
    }

    /// <summary>Keep all game controls. Only an earlier AutoTL marker and its provenance tail are removed.</summary>
    public static string CandidateText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var marker = text.IndexOf(Marker, StringComparison.Ordinal);
        return marker < 0 ? text : text[..marker];
    }

    public static string PrepareTranslation(string text)
    {
        var body = CleanCandidateText(text);
        if (string.IsNullOrWhiteSpace(body) || body.Contains("[EMPTY_LINE]", StringComparison.Ordinal))
            throw new ArgumentException("Il suggerimento non contiene una traduzione utilizzabile.", nameof(text));
        return body + Marker;
    }

    public static IReadOnlyList<TranslationSuggestion> FindSuggestions(
        TranslationMemory memory, TranslationEntry entry, int language,
        IEnumerable<string> variableTokens, bool requireCompatible = true, string? excludedFile = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(variableTokens);
        if (entry.Original.Length <= 1 || entry.Original.Contains("[EMPTY_LINE]", StringComparison.Ordinal)) return [];
        var tokens = variableTokens.ToArray();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var excludedPath = excludedFile is null ? null : Path.GetFullPath(excludedFile);
        var source = CandidateText(entry.Original);
        var sourceWithEscapes = TranslationTools.EscapeLineBreaks(TranslationTools.TrimTrailingLineBreaks(source));
        // Filter before speaker preference and deduplication: unusable/current-file rows
        // must not hide a usable translation from another donor.
        return memory.Find(entry.Original, entry.Speaker, language, s =>
            {
                if (excludedPath is not null && string.Equals(Path.GetFullPath(s.SourceFile), excludedPath, comparison)) return false;
                var text = CleanCandidateText(s.Text);
                return !string.IsNullOrWhiteSpace(text) && !text.Contains("[EMPTY_LINE]", StringComparison.Ordinal)
                    && !string.Equals(sourceWithEscapes, TranslationTools.EscapeLineBreaks(text), StringComparison.Ordinal)
                    && (!requireCompatible || TranslationTools.Validate(source, text, tokens).Count == 0);
            })
            .Select(s => s with { Text = CleanCandidateText(s.Text) })
            .DistinctBy(s => TranslationTools.EscapeLineBreaks(s.Text), StringComparer.Ordinal).ToArray();
    }

    private static string CleanCandidateText(string text) => TranslationTools.TrimTrailingLineBreaks(CandidateText(text));
}
