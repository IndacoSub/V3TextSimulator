using DGRV3TS.Core;

internal static class AutoTlRegressionTests
{
    public static void Run(string root)
    {
        var directory = Path.Combine(root, "autotl-regressions");
        Directory.CreateDirectory(directory);
        string Donor(string name, string original, string speaker, string translation)
        {
            var document = TranslationDocument.Create();
            document.AddEntry(original);
            document.Entries[0].Speaker = speaker;
            document.UpdateTranslation(document.Entries[0], translation);
            var path = Path.Combine(directory, name + ".json");
            document.Save(path);
            return path;
        }

        var current = Donor("a-current", "Duplicate source", "HERO", "Traduzione duplicata");
        var external = Donor("b-external", "Duplicate source", "HERO", "Traduzione duplicata");
        Donor("c-invalid", "Hello <NAME>", "HERO", "Ciao senza variabile");
        Donor("d-valid", "Hello <NAME>", "OTHER", "Ciao <NAME>");
        Donor("e-source-copy", "Unchanged source", "HERO", "Unchanged source");
        Donor("f-translated", "Unchanged source", "OTHER", "Originale tradotto");
        Donor("g-variant", "Hello <NAME>_MS", "HERO", "Ciao <NAME>_MN");
        var memory = TranslationMemory.Scan(directory);

        var duplicate = TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "Duplicate source", Speaker = "HERO" }, 0, [], excludedFile: current);
        Check(duplicate.Count == 1 && duplicate[0].SourceFile == external,
            "Excluding the current file must retain an identical translation from another file.");

        var fallback = TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "Hello <NAME>", Speaker = "HERO" }, 0, ["<NAME>"]);
        Check(fallback.Count == 1 && fallback[0].Text == "Ciao <NAME>",
            "An incompatible same-speaker candidate must not hide a usable different-speaker candidate.");
        var unchanged = TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "Unchanged source", Speaker = "HERO" }, 0, []);
        Check(unchanged.Count == 1 && unchanged[0].Text == "Originale tradotto",
            "An untranslated source copy must not hide an actual translation by another speaker.");

        string[] tokens = ["<NAME>", "<NAME>_MS", "<NAME>_MN", "NAME"];
        Check(TranslationTools.Validate("Hello <NAME>_MS", "Ciao <NAME>_MN", tokens).Count == 2,
            "Whole-token case suffixes must be validated as distinct variables.");
        Check(TranslationTools.Validate("Hello <NAME>_MS", "Ciao <NAME>_MS", tokens).Count == 0,
            "Unchanged whole-token variants must remain compatible.");
        Check(TranslationTools.Validate("Hello <NAME>", "Ciao NAME", tokens).Count > 0,
            "A dictionary name inside a tag must not hide removal of the tag delimiters.");
        Check(TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "Hello <NAME>_MS", Speaker = "HERO" }, 0, tokens).Count == 0,
            "AutoTL must reject a donor that changes a protected case variant.");
    }

    public static void RunPoOnly(string root)
    {
        var directory = Path.Combine(root, "autotl-po-only");
        Directory.CreateDirectory(directory);
        const string original = "<CLT=cltSYSTEM>Enter the library?";
        const string translated = "<CLT=cltSYSTEM>VAR_LIBRARY_MENU";
        var current = Path.Combine(directory, "current.po");
        var donor = Path.Combine(directory, "donor.po");
        File.WriteAllText(current, $"""
            msgctxt "0050 | current | Guide"
            msgid "{original}"
            msgstr ""
            """);
        File.WriteAllText(donor, $"""
            msgctxt "0101 | donor | Guide"
            msgid "{original}"
            msgstr "{translated}"
            """);

        var document = TranslationDocument.Load(current);
        var memory = TranslationMemory.Scan(directory, current);
        var entry = document.Entries.Single();
        var suggestions = TranslationReuse.FindSuggestions(memory, entry, 0, ["VAR_LIBRARY_MENU"], excludedFile: current);
        Check(TranslationReuse.IsUntranslated(entry) && suggestions.Count == 1
            && suggestions[0].SourceFile == donor && suggestions[0].Text == translated,
            "AutoTL must reuse an exact translation from another PO, without a TXT companion.");
    }

    public static void RunDictionaryWords(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "autotl-dictionary-words")).FullName;
        const string original = "<CLT=cltMIND>This is the lens shop.\nThere is nobody inside.";
        const string translated = "<CLT=cltMIND>È il negozio di Vēn.\nNon c'è nessuno.";
        var dictionary = Path.Combine(directory, "vars_bak.txt");
        File.WriteAllText(dictionary, "// Invented names\nVēn\nVAR_LENS, lente\nLuma, lampada");
        var tokens = VariableCatalog.Load(dictionary).ValidationTokens;
        var index = 0;
        foreach (var suffix in new[] { "", @"\n", @"\\n" })
        {
            File.WriteAllText(Path.Combine(directory, $"donor-{index++}.po"),
                $"msgid \"{original.Replace("\n", "\\n")}\"\nmsgstr \"{translated.Replace("\n", "\\n")}{suffix}\"\n");
        }

        var memory = TranslationMemory.Scan(directory);
        var suggestions = TranslationReuse.FindSuggestions(memory, new TranslationEntry { Original = original }, 0, tokens);
        Check(suggestions.Count == 1 && suggestions[0].Text == translated,
            "A glossary name is prose and equivalent translations with trailing breaks must agree.");
        Check(TranslationTools.Validate("<CLT=cltMIND>Vēn brings VAR_LENS.", "Vēn porta un oggetto.", tokens).Count == 2,
            "A glossary name must not hide missing tags or real placeholder variables.");
        Check(TranslationTools.Validate("Luma", "lampada", tokens).Count == 1,
            "An explicitly mapped word remains a protected token.");
    }

    public static void RunIdenticalPoTranslation(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "autotl-identical-po")).FullName;
        const string original = "<CLT=cltSYSTEM>*beep*";
        const string blankOriginal = "A prompt without a reviewed translation";
        var donor = Path.Combine(directory, "reviewed.po");
        File.WriteAllText(donor, $"""
            msgctxt "0010 | lab"
            msgid "{original}"
            msgstr "{original}"

            msgctxt "0011 | lab"
            msgid "{blankOriginal}"
            msgstr ""
            """);
        var memory = TranslationMemory.Scan(directory);
        var explicitMatch = TranslationReuse.FindSuggestions(memory, new TranslationEntry { Original = original }, 0, []);
        Check(explicitMatch.Count == 1 && explicitMatch[0].SourceFile == donor && explicitMatch[0].Text == original,
            "A populated PO msgstr may intentionally retain the original text.");
        Check(TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = blankOriginal }, 0, []).Count == 0,
            "A blank PO msgstr cannot provide a translation.");
        Check(TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = original }, 0, [], excludedFile: donor).Count == 0,
            "An identical translation must come from an eligible donor.");
    }

    public static void RunPairedTxt(string root)
    {
        var directory = Path.Combine(root, "autotl-paired-exports");
        Directory.CreateDirectory(directory);
        const string original = "<CLT=cltSYSTEM>Open the observatory?";
        const string translated = "<CLT=cltSYSTEM>VAR_OBSERVATORY_MENU";
        string[] tokens = ["VAR_OBSERVATORY_MENU", "VAR_KEY"];
        var source = Path.Combine(directory, "chapter.po");
        var export = Path.Combine(directory, "chapter.TXT");
        File.WriteAllText(source, """
            msgctxt "0000 | chapter | Guide"
            msgid "<CLT=cltSYSTEM>Open the observatory?"
            msgstr ""

            msgctxt "0001 | chapter | Guide"
            msgid "Reviewed source"
            msgstr "Versione approvata"

            msgctxt "0002 | chapter | Guide"
            msgid "Unchanged\nacross two lines\n"
            msgstr ""
            """);
        File.WriteAllLines(export, ["{", translated, "Vecchia versione", @"Unchanged\nacross two lines", "}"]);
        File.WriteAllText(Path.Combine(directory, "wrong-count.po"), """
            msgctxt "0000"
            msgid "Incorrect line count"
            msgstr ""
            """);
        File.WriteAllLines(Path.Combine(directory, "wrong-count.txt"), ["Prima", "Seconda"]);
        File.WriteAllText(Path.Combine(directory, "wrong-id.po"), """
            msgctxt "0003"
            msgid "Incorrect ID"
            msgstr ""
            """);
        File.WriteAllText(Path.Combine(directory, "wrong-id.txt"), "Identificatore errato");
        File.WriteAllText(Path.Combine(directory, "no-id.po"), """
            msgid "Missing explicit ID"
            msgstr ""
            """);
        File.WriteAllText(Path.Combine(directory, "no-id.txt"), "Contesto mancante");

        var memory = TranslationMemory.Scan(directory);
        var target = new TranslationEntry { Original = original, Speaker = "Guide" };
        var suggestions = TranslationReuse.FindSuggestions(memory, target, 0, tokens);
        Check(suggestions.Count == 1 && suggestions[0].Text == translated && suggestions[0].SourceFile == export,
            "An aligned sibling TXT can supply a translation expressed as a new glossary token.");
        Check(TranslationReuse.PrepareTranslation(suggestions[0].Text) == translated + TranslationReuse.Marker,
            "Reusing an exported line must keep its raw variable and attach the AutoTL marker.");
        Check(memory.Find("Reviewed source").Single().Text == "Versione approvata",
            "An existing PO translation must take precedence over a stale TXT export.");
        Check(memory.Find("Unchanged\nacross two lines\n").Count == 0,
            "An original fallback must stay unindexed after escaping internal breaks and trimming trailing breaks.");
        Check(memory.Find("Incorrect line count").Count == 0 && memory.Find("Incorrect ID").Count == 0
            && memory.Find("Missing explicit ID").Count == 0 && memory.Warnings.Count == 3,
            "An unaligned or unnumbered pair must be ignored and reported.");
        Check(memory.Find(original, language: 1).Count == 0, "TXT exports belong to the first translation language.");
        var currentPo = TranslationMemory.Scan(directory, source);
        Check(currentPo.Find(original).Single().SourceFile == export && currentPo.Find("Reviewed source").Count == 0,
            "An open PO may supply alignment, while only its TXT may donate translations.");
        Check(TranslationMemory.Scan(directory, export).Find(original).Count == 0,
            "An open TXT must not donate to itself.");

        Check(TranslationTools.Validate("<CLT=cltSYSTEM>Use VAR_KEY with {0}.", "VAR_OBSERVATORY_MENU", tokens).Count == 3,
            "A new glossary token must not excuse removal of existing tags, variables or format placeholders.");
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
