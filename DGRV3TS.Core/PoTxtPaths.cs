namespace DGRV3TS.Core;

public static class PoTxtPaths
{
    /// <summary>Maps a PO in DGRV3PO to the same location in the sibling DGRV3 directory.</summary>
    public static string MirroredDestination(string poPath)
    {
        poPath = Path.GetFullPath(poPath);
        if (!Path.GetExtension(poPath).Equals(".po", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Scegli un file PO.", nameof(poPath));

        for (var directory = new FileInfo(poPath).Directory; directory?.Parent is { } parent; directory = parent)
        {
            if (!directory.Name.Equals("DGRV3PO", StringComparison.OrdinalIgnoreCase)) continue;
            var destinationRoot = Path.Combine(parent.FullName, "DGRV3");
            if (!Directory.Exists(destinationRoot))
                throw new DirectoryNotFoundException($"Cartella DGRV3 assente accanto a DGRV3PO ({destinationRoot}).");
            return Path.Combine(destinationRoot, Path.ChangeExtension(Path.GetRelativePath(directory.FullName, poPath), ".txt"));
        }

        throw new DirectoryNotFoundException($"Il PO deve trovarsi nella cartella DGRV3PO o in una sua sottocartella ({poPath}).");
    }
}
