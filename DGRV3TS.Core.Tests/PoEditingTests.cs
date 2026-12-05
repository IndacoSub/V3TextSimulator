using DGRV3TS.Core;

internal static class PoEditingTests
{
    public static void CheckMirroredCopy(string root)
    {
        var workspace = Path.Combine(root, "mirror");
        var source = Path.Combine(workspace, "DGRV3PO", "chapter2", "station.po");
        var txtRoot = Path.Combine(workspace, "DGRV3");
        var destination = Path.Combine(txtRoot, "chapter2", "station.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(source, "msgid \"Open the door.\"\r\nmsgstr \"Apri la porta.\"\r\n");
        var sourceBefore = File.ReadAllBytes(source);
        try
        {
            PoTxtPaths.MirroredDestination(source);
            throw new InvalidOperationException("A missing DGRV3 root must be reported.");
        }
        catch (DirectoryNotFoundException) { }
        Equal(false, Directory.Exists(txtRoot), "A missing repository must not be created");

        Directory.CreateDirectory(txtRoot);
        Equal(destination, PoTxtPaths.MirroredDestination(source), "Relative path in the sibling repository");
        var document = TranslationDocument.Load(source);
        document.UpdateTranslation(document.Entries.Single(), "Apri\r\nVAR_SAMPLE_DOOR");
        document.ExportTxt(destination);
        Equal("{\r\nApri\\nVAR_SAMPLE_DOOR\r\n}\r\n", File.ReadAllText(destination), "TXT from the active edit");
        Equal(source, document.FilePath, "Open PO path after export");
        Equal(true, document.IsDirty, "The PO edit still needs to be saved");
        Equal(true, sourceBefore.SequenceEqual(File.ReadAllBytes(source)), "The copy leaves the PO untouched");

        document.Save(source);
        var reference = Path.Combine(workspace, "ordinary-conversion.txt");
        TranslationDocument.Load(source).Save(reference);
        Equal(true, File.ReadAllBytes(reference).SequenceEqual(File.ReadAllBytes(destination)), "Normal conversion and mirrored export agree");

        document.UpdateTranslation(document.Entries.Single(), "Nuova versione");
        document.ExportTxt(destination);
        document.ExportTxt(destination);
        Equal("{\r\nApri\\nVAR_SAMPLE_DOOR\r\n}\r\n", File.ReadAllText(destination + ".bak"), "Repeated export of identical bytes preserves the previous backup");
    }

    public static void CheckControlDrafts(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "po-control-drafts")).FullName;
        var target = Path.Combine(folder, "working.po");
        var donor = Path.Combine(folder, "donor.po");
        const string mind = "<CLT=cltMIND>";
        const string system = "<CLT=cltSYSTEM>";
        const string original = mind + "Check the workshop.";
        const string reused = mind + "Controlla il laboratorio.";
        File.WriteAllText(target, $$"""
            msgid "{{original}}"
            msgstr ""

            msgid "{{system}}Inspect the dial."
            msgstr ""

            msgid "{{mind}}"
            msgstr ""

            msgid "{{system}}\n"
            msgstr ""

            msgid "<CLT=cltOTHER>Bring the key."
            msgstr ""
            """);
        File.WriteAllText(donor, $$"""
            msgid "{{original}}"
            msgstr "{{mind}}"

            msgid "{{mind}}"
            msgstr "{{mind}}Not a suggestion."

            msgid "{{system}}\n"
            msgstr "{{system}}Not a suggestion either."
            """);
        var document = TranslationDocument.Load(target);
        var memory = TranslationMemory.Scan(folder, target);
        foreach (var entry in document.Entries)
            Equal(0, TranslationReuse.FindSuggestions(memory, entry, 0, []).Count, "Control-only sources and candidates stay out of AutoTL");

        Equal(true, TranslationReuse.PrefillPoControl(document, document.Entries[0]), "Fill the mind prefix");
        Equal(true, TranslationReuse.PrefillPoControl(document, document.Entries[1]), "Fill the system prefix");
        foreach (var entry in document.Entries.Skip(2))
            Equal(false, TranslationReuse.PrefillPoControl(document, entry), "Only eligible originals with dialogue receive the prefix");
        Equal(mind, document.Entries[0].Translation, "Mind draft");
        Equal(system, document.Entries[1].Translation, "System draft");
        Equal(true, TranslationReuse.IsUntranslated(document.Entries[0]), "A tag alone does not complete the dialogue");
        document.Save(target);
        document = TranslationDocument.Load(target);
        Equal(mind, document.Entries[0].Translation, "Prefix is written to and read from msgstr");
        Equal(true, TranslationReuse.IsUntranslated(document.Entries[0]), "Reloaded prefix is still a draft");
        var txt = Path.Combine(root, "drafts.txt");
        document.ExportTxt(txt);
        Equal(original, TranslationDocument.Load(txt).Entries[0].Original, "A draft exports the untranslated source text");

        File.WriteAllText(donor, $"msgid \"{original}\"\nmsgstr \"{reused}\"\n");
        memory = TranslationMemory.Scan(folder);
        Equal((1, 0), TranslationReuse.ApplyUnambiguous(document, memory, []), "A complete translation can replace a prefix draft");
        Equal(reused + TranslationReuse.Marker, document.Entries[0].Translation, "Reusing a real suggestion preserves the tag and marks the result");
        Equal(false, TranslationReuse.IsUntranslated(document.Entries[0]), "A translated body completes the dialogue");
    }

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{description}. Expected [{expected}], actual [{actual}].");
    }
}
