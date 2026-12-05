namespace DGRV3TS.Core;

/// <summary>Replaces explicit alternative translations recorded in the scanned PO files.</summary>
public sealed class PoMemoryReplacements
{
    private sealed record Replacement(string Translation, string ComparableText, HashSet<string> PreviousValues);

    private readonly Dictionary<string, Dictionary<string, Replacement>> files = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public IReadOnlyCollection<string> Files => files.Keys;

    public static PoMemoryReplacements Plan(IEnumerable<TranslationMemory> memories, IReadOnlyDictionary<string, string> choices)
    {
        var updates = new PoMemoryReplacements();
        foreach (var (original, text) in choices)
        {
            var key = TranslationTools.EscapeLineBreaks(original);
            var selected = TranslationTools.EscapeLineBreaks(TranslationReuse.CleanCandidateText(text));
            var prepared = TranslationReuse.PrepareTranslation(text);
            foreach (var candidate in memories.SelectMany(memory => memory.PoVersions(original)))
            {
                var previous = TranslationReuse.CleanCandidateText(candidate.Text);
                if (!TranslationReuse.IsReusableCandidateText(previous) || TranslationTools.EscapeLineBreaks(previous) == selected)
                    continue;

                if (!updates.files.TryGetValue(candidate.SourceFile, out var file)) updates.files[candidate.SourceFile] = file = new();
                if (!file.TryGetValue(key, out var replacement))
                    file[key] = replacement = new Replacement(prepared, selected, new HashSet<string>(StringComparer.Ordinal));
                replacement.PreviousValues.Add(candidate.Text);
            }
        }
        return updates;
    }

    /// <summary>Applies known variants and keeps any values edited since the scan.</summary>
    public (int Replaced, int NewVersions) Apply(TranslationDocument document, CancellationToken cancellationToken = default)
    {
        if (document.FilePath is not { } path || !files.TryGetValue(path, out var replacements)) return (0, 0);

        int replaced = 0, newVersions = 0;
        foreach (var entry in document.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!replacements.TryGetValue(TranslationTools.EscapeLineBreaks(entry.Original), out var replacement)) continue;
            if (replacement.PreviousValues.Contains(entry.Translation))
            {
                document.UpdateTranslation(entry, replacement.Translation);
                replaced++;
            }
            else
            {
                var current = TranslationReuse.CleanCandidateText(entry.Translation);
                if (!TranslationReuse.IsUntranslated(entry) && TranslationReuse.IsReusableCandidateText(current)
                    && TranslationTools.EscapeLineBreaks(current) != replacement.ComparableText) newVersions++;
            }
        }
        return (replaced, newVersions);
    }
}
