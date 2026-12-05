using System.IO.Compression;
using System.Text;
using DGRV3TS.Core;

internal static class SaveRoundTripTests
{
    public static void CheckCanonicalFiles(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "unchanged-canonical-files")).FullName;
        foreach (var extension in new[] { ".po", ".txt", ".vo", ".json", ".stx" })
        {
            var path = Path.Combine(folder, "dialogues" + extension);
            CreateDocument().Save(path);
            var before = File.ReadAllBytes(path);
            TranslationDocument.Load(path).Save(path);
            ExpectBytes(before, File.ReadAllBytes(path), $"{extension} unchanged save");
            ExpectBytes(before, File.ReadAllBytes(path + ".bak"), $"{extension} untouched backup");

            var copy = Path.Combine(folder, "copy" + extension);
            TranslationDocument.Load(path).Save(copy);
            ExpectBytes(before, File.ReadAllBytes(copy), $"{extension} unchanged Save As");
        }
    }

    public static void CheckWrappedPo(string root)
    {
        var path = Path.Combine(root, "original-wrapped.po");
        var original = """
            #. Sample note
            #: sample:12
            msgctxt ""
            "0012 | station | "
            "Timekeeper"
            msgid ""
            "First platform\n"
            "Second platform"
            msgstr ""
            "Primo binario\n"
            "Secondo binario"
            """;
        File.WriteAllText(path, original.ReplaceLineEndings("\n"));
        var firstBytes = File.ReadAllBytes(path);
        TranslationDocument.Load(path).Save(path);
        ExpectBytes(firstBytes, File.ReadAllBytes(path + ".bak"), "wrapped PO backup");

        var canonical = """
            msgid ""
            msgstr "Content-Type: text/plain; charset=UTF-8\n"

            #. Sample note
            #: sample:12
            msgctxt "0012 | station | Timekeeper"
            msgid "First platform\nSecond platform"
            msgstr "Primo binario\nSecondo binario"
            """.ReplaceLineEndings("\n") + "\n";
        var saved = File.ReadAllBytes(path);
        ExpectBytes(Encoding.UTF8.GetBytes(canonical), saved, "wrapped PO normalized output");
        TranslationDocument.Load(path).Save(path);
        ExpectBytes(saved, File.ReadAllBytes(path), "normalized PO second save");
    }

    public static void CheckWorkbookParts(string root)
    {
        var path = Path.Combine(root, "unchanged-workbook.xlsx");
        CreateDocument().Save(path);
        using (var workbook = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            workbook.GetEntry("xl/worksheets/sheet1.xml")!.LastWriteTime = new DateTimeOffset(2001, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var metadata = workbook.CreateEntry("custom/sample.txt").Open();
            metadata.Write("Invented workbook metadata"u8);
        }

        var before = File.ReadAllBytes(path);
        var originalParts = ReadParts(path);
        TranslationDocument.Load(path).Save(path);
        ExpectBytes(before, File.ReadAllBytes(path + ".bak"), "XLSX original package backup");
        var actualParts = ReadParts(path);
        if (originalParts.Count != actualParts.Count) throw new InvalidOperationException("An unchanged XLSX save changed the number of parts.");
        // The ZIP container may be repacked. The worksheet and other part payloads must be identical.
        foreach (var (name, bytes) in originalParts)
        {
            if (!actualParts.TryGetValue(name, out var saved)) throw new InvalidOperationException($"Missing XLSX part: {name}.");
            ExpectBytes(bytes, saved, $"XLSX part {name}");
        }
    }

    public static void CheckPairedPoExport(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "unchanged-po-export")).FullName;
        var po = Path.Combine(folder, "station.po");
        var companion = Path.Combine(folder, "station.TXT");
        var export = Path.Combine(folder, "export.txt");
        CreateDocument().Save(po);
        var originalTxt = new UTF8Encoding(true);
        File.WriteAllText(companion, "{\r\nInizio\\nVAR_SAMPLE_MAP\r\nUntranslated sample\r\n}\r\n", originalTxt);
        var expected = File.ReadAllBytes(companion);

        var loaded = TranslationDocument.Load(po);
        loaded.Save(export);
        ExpectBytes(expected, File.ReadAllBytes(export), "PO export with a matching sibling");
        loaded.Save(export);
        ExpectBytes(expected, File.ReadAllBytes(export), "second PO export with an unchanged text");

        loaded = TranslationDocument.Load(po);
        loaded.UpdateTranslation(loaded.Entries[0], "Testo aggiornato");
        loaded.Save(export);
        var changed = TranslationDocument.Load(export);
        if (changed.Entries.Count != 2 || changed.Entries[0].Original != "Testo aggiornato")
            throw new InvalidOperationException("The sibling TXT must not replace newly translated text.");
        ExpectBytes(expected, File.ReadAllBytes(companion), "unmodified sibling TXT");
    }

    private static TranslationDocument CreateDocument()
    {
        var document = TranslationDocument.Create();
        document.AddEntry("First section\nSecond section");
        document.Entries[0].Speaker = "Mapmaker";
        document.UpdateTranslation(document.Entries[0], @"Inizio\nVAR_SAMPLE_MAP");
        document.AddEntry("Untranslated sample");
        return document;
    }

    private static Dictionary<string, byte[]> ReadParts(string path)
    {
        using var workbook = ZipFile.OpenRead(path);
        return workbook.Entries.ToDictionary(part => part.FullName, part =>
        {
            using var stream = part.Open();
            using var contents = new MemoryStream();
            stream.CopyTo(contents);
            return contents.ToArray();
        }, StringComparer.Ordinal);
    }

    private static void ExpectBytes(byte[] expected, byte[] actual, string description)
    {
        if (!expected.AsSpan().SequenceEqual(actual))
            throw new InvalidOperationException($"{description}: byte contents differ ({expected.Length} expected, {actual.Length} actual).");
    }
}
