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
            msgid ""
            "First platform\n"
            "Second platform"
            msgstr ""
            "Primo binario\n"
            "Secondo binario"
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

    public static void CheckIndependentPoExport(string root)
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "po-repository")).FullName;
        var reference = Directory.CreateDirectory(Path.Combine(root, "txt-repository")).FullName;
        var po = Path.Combine(source, "station.po");
        var originalTxt = Path.Combine(reference, "station.txt");
        var export = Path.Combine(root, "export.txt");
        CreateDocument().Save(po);
        File.WriteAllText(po, File.ReadAllText(po).ReplaceLineEndings("\r\n"));
        File.WriteAllText(originalTxt, "{\r\nInizio\\nVAR_SAMPLE_MAP\r\nUntranslated sample\r\n}\r\n");
        var expected = File.ReadAllBytes(originalTxt);

        var loaded = TranslationDocument.Load(po);
        loaded.Save(export);
        ExpectBytes(expected, File.ReadAllBytes(export), "PO export compared with an independent TXT");
        loaded.Save(export);
        ExpectBytes(expected, File.ReadAllBytes(export), "second PO export with an unchanged text");

        loaded = TranslationDocument.Load(po);
        loaded.UpdateTranslation(loaded.Entries[0], "Testo aggiornato");
        loaded.Save(export);
        ExpectBytes(Encoding.UTF8.GetBytes("{\r\nTesto aggiornato\r\nUntranslated sample\r\n}\r\n"),
            File.ReadAllBytes(export), "edited translation with the same TXT layout");
        ExpectBytes(expected, File.ReadAllBytes(originalTxt), "unmodified TXT in the reference repository");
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
