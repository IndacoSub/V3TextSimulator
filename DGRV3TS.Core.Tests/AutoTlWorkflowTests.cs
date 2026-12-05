using DGRV3TS.Core;

internal static class AutoTlWorkflowTests
{
    public static void CheckConflicts(string root)
    {
        var folder = CreateFolder(root, "donor-conflicts");
        const string original = "<CLT=cltSYSTEM>Which lantern is ready?";
        const string candidate = "<CLT=cltSYSTEM>VAR_LANTERN_READY";
        const string alternative = "<CLT=cltSYSTEM>La lanterna di carta.";
        var entry = new TranslationEntry { Original = original, Speaker = "Caretaker" };
        string[] tokens = ["VAR_LANTERN_READY"];

        WritePo(folder, "01-glossary", original, candidate);
        WritePo(folder, "02-reviewed", original, candidate + TranslationReuse.Marker + "Previous review note");
        WritePo(folder, "03-control-lost", original, "VAR_LANTERN_READY");
        WritePo(folder, "04-different-original", original + " ", alternative);

        var unique = TranslationReuse.FindSuggestions(TranslationMemory.Scan(folder), entry, 0, tokens);
        Check(unique.Count == 1 && unique[0].Text == candidate, "Tagged copies must agree on one candidate and incompatible donors must be ignored.");

        WritePo(folder, "05-alternative", original, alternative);
        var conflict = TranslationReuse.FindSuggestions(TranslationMemory.Scan(folder), entry, 0, tokens);
        Check(conflict.Count == 2 && conflict.Any(s => s.Text == candidate) && conflict.Any(s => s.Text == alternative),
            "Repeated copies of one translation must not win over a different compatible translation.");
    }

    public static void CheckPoMemoryReplacements(string root)
    {
        var folder = CreateFolder(root, "po-memory-replacements");
        const string original = "Look through\nthe window.";
        const string chosen = "Guarda\ndalla finestra.";
        const string other = "Dai un'occhiata.";
        var preferred = WritePo(folder, "preferred", original, chosen);
        var alternative = WritePo(folder, "alternative", original, other);
        var duplicate = WritePo(folder, "duplicate", original, other + TranslationReuse.Marker);
        var edited = WritePo(folder, "edited", original, other);
        var intentionallyEmpty = WritePo(folder, "empty-line", original, "[EMPTY_LINE]");
        var differentlyWorded = WritePo(folder, "unrelated", original + " ", other);
        var plans = PoMemoryReplacements.Plan([TranslationMemory.Scan(folder)], new Dictionary<string, string>
        {
            [@"Look through\nthe window."] = chosen
        });
        Check(plans.Files.Count == 3 && plans.Files.Contains(alternative) && plans.Files.Contains(duplicate) && plans.Files.Contains(edited),
            "All copies of the alternative must be planned with the same original and equivalent line break encoding.");

        var changed = TranslationDocument.Load(edited);
        changed.UpdateTranslation(changed.Entries.Single(), "Revisione in corso.");
        changed.Save(edited);
        Check(plans.Apply(changed) == (0, 1) && changed.Entries.Single().Translation == "Revisione in corso.",
            "Replacements must preserve a version written after scanning.");

        foreach (var target in new[] { alternative, duplicate })
        {
            var before = File.ReadAllBytes(target);
            var document = TranslationDocument.Load(target);
            Check(plans.Apply(document) == (1, 0), "The recorded variant must be replaced exactly once.");
            Check(plans.Apply(document) == (0, 0), "A repeated application must leave the chosen version unchanged.");
            document.Save(target);
            Check(TranslationDocument.Load(target).Entries.Single().Translation == chosen + TranslationReuse.Marker
                && before.SequenceEqual(File.ReadAllBytes(target + ".bak")), "Saving rewritten POs must preserve the backup and the chosen text.");
        }

        foreach (var untouched in new[] { preferred, intentionallyEmpty, differentlyWorded })
            Check(plans.Apply(TranslationDocument.Load(untouched)) == (0, 0), "Unrelated or already chosen sources must be untouched.");
    }

    public static void CheckPairedFiles(string root)
    {
        var folder = CreateFolder(root, "reordered-exports");
        var donor = Path.Combine(folder, "scrambled.po");
        File.WriteAllText(donor, """
            msgctxt "0000 | sample | Cartographer"
            msgid "First direction"
            msgstr ""

            msgctxt "0002 | sample | Cartographer"
            msgid "Third direction"
            msgstr ""

            msgctxt "0001 | sample | Cartographer"
            msgid "Second direction"
            msgstr ""
            """);
        File.WriteAllLines(Path.Combine(folder, "scrambled.txt"), ["Prima", "Seconda", "Terza"]);
        WritePo(folder, "aligned", "North passage", "");
        var export = Path.Combine(folder, "aligned.txt");
        File.WriteAllText(export, "Passaggio nord");
        var memory = TranslationMemory.Scan(folder);
        Check(memory.Find("First direction").Count == 0 && memory.Find("Second direction").Count == 0
            && memory.Find("Third direction").Count == 0 && memory.Warnings.Count == 1,
            "An equal row count must not allow a reordered export to donate any text.");
        Check(memory.Find("North passage").Single().SourceFile == export,
            "A misaligned pair must not prevent a valid one-based pair from being indexed.");
    }

    public static void CheckSavedTranslation(string root)
    {
        var folder = CreateFolder(root, "saved-donor-translation");
        const string original = "<CLT=cltSYSTEM>Open the observatory map?";
        const string translation = "<CLT=cltSYSTEM>Testo\nVAR_FOLDOUT_MAP";
        var catalogPath = Path.Combine(folder, "vars_bak.txt");
        File.WriteAllText(catalogPath, "VAR_FOLDOUT_MAP, Mappa pieghevole");
        var catalog = VariableCatalog.Load(catalogPath);
        var donor = WritePo(folder, "reference", original, translation);
        var target = WritePo(folder, "work", original, "");
        var donorBefore = File.ReadAllBytes(donor);
        var targetBefore = File.ReadAllBytes(target);

        var document = TranslationDocument.Load(target);
        var entry = document.Entries.Single();
        var memory = TranslationMemory.Scan(folder, target);
        var suggestion = TranslationReuse.FindSuggestions(memory, entry, 0, catalog.Variables.Select(v => v.Token),
            excludedFile: target).Single();
        document.UpdateTranslation(entry, TranslationReuse.PrepareTranslation(suggestion.Text));
        Check(File.ReadAllBytes(target).SequenceEqual(targetBefore), "Indexing and reuse must leave the target on disk untouched until save.");
        document.Save(target);

        var stored = TranslationDocument.Load(target).Entries.Single();
        Check(stored.Original == original && stored.Context == entry.Context
            && stored.Translation == translation + TranslationReuse.Marker,
            "Saving and reopening must preserve the original, context, escape and raw glossary token.");
        var preview = PreviewTextRules.Prepare(catalog.Resolve(stored.Translation), "DR", "");
        Check(preview.AutoTranslated && preview.Text == "<CLT=cltSYSTEM>Testo\nMappa pieghevole",
            "The preview must expand the token after the escaped newline and hide the review marker.");
        Check(File.ReadAllBytes(donor).SequenceEqual(donorBefore) && File.ReadAllBytes(target + ".bak").SequenceEqual(targetBefore),
            "The donor must remain byte-identical and the backup must contain the untouched target.");
    }

    private static string CreateFolder(string root, string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;

    private static string WritePo(string folder, string name, string original, string translation)
    {
        var document = TranslationDocument.Create();
        document.AddEntry(original);
        var entry = document.Entries.Single();
        entry.Origin = "sample";
        entry.Speaker = "Caretaker";
        if (translation.Length > 0) document.UpdateTranslation(entry, translation);
        var path = Path.Combine(folder, name + ".po");
        document.Save(path);
        return path;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
