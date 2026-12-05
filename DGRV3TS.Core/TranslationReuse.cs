namespace DGRV3TS.Core;

/// <summary>v25 translation-memory reuse without changing existing work or duplicating provenance.</summary>
public static class TranslationReuse
{
    public const string Marker = "<SIGNAL_AutoTL>";
    private const string MindControl = "<CLT=cltMIND>";
    private const string SystemControl = "<CLT=cltSYSTEM>";

    public static bool IsUntranslated(TranslationEntry entry) =>
        (!entry.HasTranslation && string.IsNullOrWhiteSpace(entry.Translation))
        || IsControlDraft(entry.Original, entry.Translation);

    /// <summary>Copies the leading control into an empty PO translation after reuse has no match.</summary>
    public static bool PrefillPoControl(TranslationDocument document, TranslationEntry entry)
    {
        if (entry.HasTranslation || !string.IsNullOrWhiteSpace(entry.Translation)
            || InitialControl(entry.Original) is not { } control
            || IsBareControl(CleanCandidateText(entry.Original))) return false;
        document.UpdateTranslation(entry, control);
        return true;
    }

    internal static bool IsControlDraft(string original, string translation) =>
        InitialControl(original) is { } control && original.Length > control.Length
        && translation.StartsWith(control, StringComparison.Ordinal)
        && CleanCandidateText(translation).AsSpan().TrimEnd().SequenceEqual(control);

    private static bool IsBareControl(string text)
    {
        var trimmed = text.AsSpan().Trim();
        return trimmed.SequenceEqual(MindControl) || trimmed.SequenceEqual(SystemControl);
    }

    private static string? InitialControl(string original)
    {
        if (original.StartsWith(MindControl, StringComparison.Ordinal)) return MindControl;
        if (original.StartsWith(SystemControl, StringComparison.Ordinal)) return SystemControl;
        return null;
    }

    public static bool SupportsAutomaticReuse(string? path) => Path.GetExtension(path ?? "").ToLowerInvariant()
        is ".po" or ".vo" or ".xlsx";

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
        if (!IsReusableCandidateText(body))
            throw new ArgumentException("Il suggerimento non contiene una traduzione utilizzabile.", nameof(text));
        return body + Marker;
    }

    /// <summary>Applies unique compatible suggestions to untranslated entries in the active language.</summary>
    public static (int Applied, int Conflicts) ApplyUnambiguous(TranslationDocument document, TranslationMemory memory,
        IEnumerable<string> variableTokens, CancellationToken cancellationToken = default)
    {
        var language = document.SelectedLanguage;
        int applied = 0, conflicts = 0;
        foreach (var entry in document.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsUntranslated(entry)) continue;

            var suggestions = FindSuggestions(memory, entry, language, variableTokens, excludedFile: document.FilePath);
            if (suggestions.Count == 1)
            {
                document.UpdateTranslation(entry, PrepareTranslation(suggestions[0].Text));
                applied++;
            }
            else if (suggestions.Count > 1) conflicts++;
        }
        return (applied, conflicts);
    }

    public static IReadOnlyList<TranslationSuggestion> FindSuggestions(
        TranslationMemory memory, TranslationEntry entry, int language,
        IEnumerable<string> variableTokens, bool requireCompatible = true, string? excludedFile = null)
    {
        ArgumentNullException.ThrowIfNull(memory);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(variableTokens);
        if (string.IsNullOrWhiteSpace(entry.Original) || entry.Original.Contains("[EMPTY_LINE]", StringComparison.Ordinal)) return [];
        var tokens = variableTokens.ToArray();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var excludedPath = excludedFile is null ? null : Path.GetFullPath(excludedFile);
        var source = CandidateText(entry.Original);
        var sourceBody = TranslationTools.TrimTrailingLineBreaks(source);
        if (IsBareControl(sourceBody)) return [];
        var sourceWithEscapes = TranslationTools.EscapeLineBreaks(sourceBody);
        // Filter before speaker preference and deduplication: unusable/current-file rows
        // must not hide a usable translation from another donor.
        return memory.Find(entry.Original, entry.Speaker, language, s =>
            {
                if (excludedPath is not null && string.Equals(Path.GetFullPath(s.SourceFile), excludedPath, comparison)) return false;
                var text = CleanCandidateText(s.Text);
                // A PO donor is indexed from a populated msgstr, including intentionally identical translations.
                var explicitPoTranslation = Path.GetExtension(s.SourceFile).Equals(".po", StringComparison.OrdinalIgnoreCase);
                return IsReusableCandidateText(text)
                    && (explicitPoTranslation || !string.Equals(sourceWithEscapes, TranslationTools.EscapeLineBreaks(text), StringComparison.Ordinal))
                    && (!requireCompatible || TranslationTools.Validate(source, text, tokens).Count == 0);
            })
            .Select(s => s with { Text = CleanCandidateText(s.Text) })
            .DistinctBy(s => TranslationTools.EscapeLineBreaks(s.Text), StringComparer.Ordinal).ToArray();
    }

    internal static string CleanCandidateText(string text) => TranslationTools.TrimTrailingLineBreaks(CandidateText(text));

    internal static bool IsReusableCandidateText(string text) => !string.IsNullOrWhiteSpace(text)
        && !text.Contains("[EMPTY_LINE]", StringComparison.Ordinal) && !IsBareControl(text);
}
