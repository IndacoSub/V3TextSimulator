using DGRV3TS.Core;

const string usage = "Uso: dotnet run --project tools/DGRV3TS.CompareText -- documento.po riferimento.txt";
if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(usage);
    return 0;
}
if (args.Length != 2 || !Path.GetExtension(args[0]).Equals(".po", StringComparison.OrdinalIgnoreCase)
    || !Path.GetExtension(args[1]).Equals(".txt", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine(usage);
    return 2;
}

try
{
    var po = TranslationDocument.Load(args[0]);
    var reference = TranslationDocument.Load(args[1]);
    var sourceBytes = File.ReadAllBytes(args[1]);
    var temporary = Directory.CreateTempSubdirectory("v3-compare-text-");
    try
    {
        var exportPath = Path.Combine(temporary.FullName, "export.txt");
        po.Save(exportPath);
        var exported = TranslationDocument.Load(exportPath);
        var exportBytes = File.ReadAllBytes(exportPath);
        var sharedRows = Math.Min(exported.Entries.Count, reference.Entries.Count);
        var differences = new List<int>();
        for (var index = 0; index < sharedRows; index++)
        {
            if (!string.Equals(exported.Entries[index].Original, reference.Entries[index].Original, StringComparison.Ordinal))
                differences.Add(index + 1);
        }

        var sameText = differences.Count == 0 && exported.Entries.Count == reference.Entries.Count;
        Console.WriteLine($"Battute del PO esportato: {exported.Entries.Count}. Battute del TXT: {reference.Entries.Count}.");
        Console.WriteLine(sameText ? "Testo identico." : "Testo diverso.");
        Console.WriteLine(exportBytes.AsSpan().SequenceEqual(sourceBytes) ? "File identici byte per byte." : "File diversi a livello di byte.");
        if (differences.Count > 0)
            Console.WriteLine($"Battute diverse: {differences.Count}. Prime posizioni: {string.Join(", ", differences.Take(10))}.");
        return sameText ? 0 : 1;
    }
    finally
    {
        temporary.Delete(recursive: true);
    }
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
    or NotSupportedException or System.Text.DecoderFallbackException or ArgumentException)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
