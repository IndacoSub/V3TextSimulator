using System.IO.Compression;
using System.Xml.Linq;
using DGRV3TS.Core;

internal static class ExportLineBreakTests
{
    public static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "dialogue-line-breaks")).FullName;
        var input = Path.Combine(folder, "input.po");
        File.WriteAllText(input, """
            #. Invented sample
            msgctxt ""
            "0001 | workshop | "
            "Sample Cartographer"
            msgid ""
            "First\r\n"
            "second\rthird"
            msgstr ""
            "Previous\n"
            "version"

            msgctxt "0002 | workshop"
            msgid "Another dialogue"
            msgstr ""
            """);
        var document = TranslationDocument.Load(input);
        const string edited = "Uno\r\nDue\rTre\nVAR_SAMPLE";
        const string normalized = "Uno\nDue\nTre\nVAR_SAMPLE";
        const string escaped = @"Uno\nDue\nTre\nVAR_SAMPLE";
        document.UpdateTranslation(document.Entries[0], edited);

        foreach (var extension in new[] { ".po", ".vo", ".json", ".txt", ".stx", ".xlsx" })
        {
            var path = Path.Combine(folder, "converted" + extension);
            document.Save(path);
            var roundTrip = TranslationDocument.Load(path);
            Equal(2, roundTrip.Entries.Count, extension);
            var first = roundTrip.Entries[0];
            switch (extension)
            {
                case ".txt":
                case ".stx":
                    Equal(escaped, first.Original, extension);
                    break;
                case ".xlsx":
                    Equal(@"First\nsecond\nthird", first.Original, extension);
                    Equal(escaped, first.Translation, extension);
                    break;
                default:
                    Equal("First\nsecond\nthird", first.Original, extension);
                    Equal(normalized, first.Translation, extension);
                    break;
            }
            Equal("Another dialogue", roundTrip.Entries[1].Original, extension);
            Equal(edited, document.Entries[0].Translation, "editor text after export");
        }

        var poLines = File.ReadAllLines(Path.Combine(folder, "converted.po"));
        Equal(0, poLines.Count(line => line.StartsWith('"')), "PO continuation lines");
        Equal(true, poLines.Contains(@"msgstr ""Uno\nDue\nTre\nVAR_SAMPLE"""), "PO escaped msgstr");
        Equal(true, poLines.Contains("#. Invented sample"), "PO comments");
        var txtLines = File.ReadAllLines(Path.Combine(folder, "converted.txt"));
        Equal(4, txtLines.Length, "TXT rows including braces");
        Equal(escaped, txtLines[1], "TXT escaped dialogue");
        const string backslash = "Segno \\\nAltra riga\n" + @"Già scritto\nqui";
        Equal(TranslationTools.PreviewText(backslash),
            TranslationTools.PreviewText(TranslationTools.EscapeLineBreaks(backslash)), "literal backslash before a newline");
        const string literalCarriageReturn = "Lettera \\r\nAltra riga";
        Equal(TranslationTools.PreviewText(literalCarriageReturn),
            TranslationTools.PreviewText(TranslationTools.EscapeLineBreaks(literalCarriageReturn)), "literal escape before a newline");
        CheckImportedWorkbook(Path.Combine(folder, "converted.xlsx"));
        CheckReuseAcrossFormats(folder);
    }

    private static void CheckReuseAcrossFormats(string folder)
    {
        var donors = Directory.CreateDirectory(Path.Combine(folder, "spreadsheet-donors")).FullName;
        var donor = TranslationDocument.Create();
        donor.AddEntry("First section\nSecond section");
        donor.UpdateTranslation(donor.Entries[0], "Prima parte\nSeconda parte");
        donor.AddEntry("Unchanged\nin the worksheet");
        donor.UpdateTranslation(donor.Entries[1], donor.Entries[1].Original);
        donor.Save(Path.Combine(donors, "translations.xlsx"));

        var memory = TranslationMemory.Scan(donors);
        var suggestions = TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "First section\nSecond section" }, 0, []);
        Equal(@"Prima parte\nSeconda parte", suggestions.Single().Text, "spreadsheet donor with escaped line breaks");
        Equal(0, TranslationReuse.FindSuggestions(memory,
            new TranslationEntry { Original = "Unchanged\nin the worksheet" }, 0, []).Count, "untranslated copy from a spreadsheet");

        donor.Save(Path.Combine(donors, "translations.po"));
        Equal(1, TranslationReuse.FindSuggestions(TranslationMemory.Scan(donors),
            new TranslationEntry { Original = "First section\nSecond section" }, 0, []).Count, "equivalent translations across formats");
    }

    private static void CheckImportedWorkbook(string path)
    {
        XNamespace sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string sheetPath = "xl/worksheets/sheet1.xml";
        using (var workbook = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            var entry = workbook.GetEntry(sheetPath)!;
            XDocument xml;
            using (var stream = entry.Open()) xml = XDocument.Load(stream);
            foreach (var cell in xml.Descendants(sheet + "c"))
            {
                switch ((string?)cell.Attribute("r"))
                {
                    case "B2": cell.Descendants(sheet + "t").Single().Value = "Riga A\nRiga B"; break;
                    case "C2": cell.Descendants(sheet + "t").Single().Value = "Texte A\nTexte B"; break;
                }
            }
            entry.Delete();
            using var output = workbook.CreateEntry(sheetPath).Open();
            xml.Save(output);
        }
        var loaded = TranslationDocument.Load(path);
        loaded.Save(path);
        var exported = TranslationDocument.Load(path);
        Equal(@"Riga A\nRiga B", exported.Entries[0].Original, "unchanged XLSX original cell");
        Equal(@"Texte A\nTexte B", exported.Entries[0].Translation, "unchanged XLSX translation cell");
    }

    private static void Equal<T>(T expected, T actual, string description)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{description}: expected [{expected}], actual [{actual}].");
    }
}
