using DGRV3TS.Core;

namespace DGRV3TS;

internal sealed class AutoTlPlan(TranslationDocument document, IReadOnlyList<string> tokens)
{
    internal TranslationDocument Document { get; } = document;
    internal int Language { get; } = document.SelectedLanguage;
    internal IReadOnlyList<string> Tokens { get; } = tokens;
    internal List<(TranslationEntry Entry, string? Text)> Rows { get; } = [];
}

internal sealed class AutoTlChoices(Form owner)
{
    private readonly Dictionary<(string Original, int Language), string> allOccurrences = [];
    private readonly Dictionary<string, string> poSourceChoices = new(StringComparer.Ordinal);

    internal PoMemoryReplacements PlanPoReplacements(IEnumerable<TranslationMemory> memories) =>
        PoMemoryReplacements.Plan(memories, poSourceChoices);

    internal bool Choose(AutoTlPlan plan, TranslationEntry entry, IReadOnlyList<TranslationSuggestion> suggestions)
    {
        var repeat = ForAll(plan, entry);
        if (repeat is not null || suggestions.Count < 2)
        {
            plan.Rows.Add((entry, repeat ?? suggestions.FirstOrDefault()?.Text));
            return true;
        }

        var isPo = string.Equals(Path.GetExtension(plan.Document.FilePath), ".po", StringComparison.OrdinalIgnoreCase);
        using var dialog = new SuggestionDialog(suggestions, requireSelection: true, original: entry.Original, canReplaceOtherFiles: isPo)
        {
            Text = $"Traduzioni in conflitto · {Path.GetFileName(plan.Document.FilePath)} · battuta {entry.Id} · {entry.Speaker}"
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK || dialog.SelectedText is not { } selected) return false;

        plan.Rows.Add((entry, selected));
        var key = Key(plan, entry);
        if (dialog.ApplyToAll) allOccurrences[key] = selected;
        if (dialog.ReplaceOtherFiles) poSourceChoices[key.Original] = selected;
        return true;
    }

    internal (int Applied, int Prefilled) Apply(AutoTlPlan plan, bool prefillPo = false, CancellationToken cancellationToken = default)
    {
        if (plan.Document.SelectedLanguage != plan.Language) return (0, 0);
        int applied = 0, prefilled = 0;
        foreach (var (entry, proposed) in plan.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TranslationReuse.IsUntranslated(entry)) continue;

            var text = ForAll(plan, entry) ?? proposed;
            if (text is not null)
            {
                plan.Document.UpdateTranslation(entry, TranslationReuse.PrepareTranslation(text));
                applied++;
            }
            else if (prefillPo && TranslationReuse.PrefillPoControl(plan.Document, entry)) prefilled++;
        }
        return (applied, prefilled);
    }

    private string? ForAll(AutoTlPlan plan, TranslationEntry entry)
    {
        if (allOccurrences.Count > 0 && allOccurrences.TryGetValue(Key(plan, entry), out var text)
            && TranslationTools.Validate(TranslationReuse.CandidateText(entry.Original), text, plan.Tokens).Count == 0) return text;
        return null;
    }

    private static (string Original, int Language) Key(AutoTlPlan plan, TranslationEntry entry) =>
        (TranslationTools.EscapeLineBreaks(entry.Original), plan.Language);
}
