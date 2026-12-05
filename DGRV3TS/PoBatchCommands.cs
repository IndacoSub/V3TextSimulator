using DGRV3TS.Core;

namespace DGRV3TS;

internal sealed partial class Operations
{
    private string[] SelectPoFiles(string title)
    {
        using var picker = new OpenFileDialog
        {
            Title = title,
            Filter = "Gettext PO (*.po)|*.po",
            Multiselect = true,
            InitialDirectory = Path.GetDirectoryName(_document.FilePath) ?? ""
        };
        return picker.ShowDialog(this) == DialogResult.OK
            ? picker.FileNames.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];
    }

    private async void TranslatePoFiles()
    {
        var files = SelectPoFiles("AutoTL · scegli i PO da aggiornare");
        if (files.Length != 0) await TranslatePoFilesAsync(files);
    }

    internal async Task TranslatePoFilesAsync(string[] files)
    {
        var opened = _document;
        var openFolder = Path.GetDirectoryName(opened.FilePath);
        var mirror = _mirrorTxtItem.Checked;
        var currentCatalog = _catalog;
        var explicitCatalog = _catalogIsExplicit;
        var isV3 = _game.SelectedIndex == 0;
        var assetRoot = _assetRoot;
        var comparer = StringComparer.OrdinalIgnoreCase;
        var inputsByFolder = new Dictionary<string, (TranslationMemory Memory, IReadOnlyList<string> Tokens)>(comparer);
        int updated = 0, conflicts = 0, saved = 0, readWarnings = 0;
        var pendingInEditor = false;

        await RunPoBatchAsync("AutoTL su più PO", files, async (path, token) =>
        {
            var folder = Path.GetDirectoryName(path)!;
            if (!inputsByFolder.TryGetValue(folder, out var inputs))
            {
                inputs = await Task.Run(() =>
                {
                    var memory = TranslationMemory.Scan(folder, cancellationToken: token);
                    if (explicitCatalog || comparer.Equals(folder, openFolder))
                        return (memory, currentCatalog.ValidationTokens);

                    string[] search = [folder, assetRoot, AppContext.BaseDirectory, Environment.CurrentDirectory];
                    var catalogPath = isV3 ? VariableCatalog.FindDefaultFile(search) : VariableCatalog.FindFile("vars_ai.txt", search);
                    var catalog = catalogPath is null ? VariableCatalog.Empty : VariableCatalog.Load(catalogPath);
                    return (memory, catalog.ValidationTokens);
                }, token);
                inputsByFolder.Add(folder, inputs);
                readWarnings += inputs.Memory.Warnings.Count;
            }

            var notes = new List<string>(2);
            (int Applied, int Conflicts) changes;
            if (comparer.Equals(path, opened.FilePath))
            {
                changes = TranslationReuse.ApplyUnambiguous(opened, inputs.Memory, inputs.Tokens, token);
                pendingInEditor = opened.IsDirty;
                if (changes.Applied > 0)
                {
                    _vertical?.SetDocument(opened, Current);
                    SelectIndex(_index);
                }
            }
            else
            {
                var result = await Task.Run(() => TranslatePoFile(path, inputs.Memory, inputs.Tokens, mirror, token), token);
                changes = result.Changes;
                if (changes.Applied > 0) saved++;
                if (result.ExportWarning is { } warning) notes.Add(warning);
            }

            updated += changes.Applied;
            conflicts += changes.Conflicts;
            if (changes.Conflicts > 0) notes.Add($"Conflitti da rivedere {changes.Conflicts}.");
            return string.Join(" ", notes);
        }, () =>
        {
            var details = $"Battute completate {updated}. PO salvati {saved}. Conflitti da rivedere {conflicts}.";
            if (readWarnings > 0) details += $" Avvisi di lettura {readWarnings}.";
            if (pendingInEditor) details += "\nIl PO aperto è aggiornato nell'editor. Rileggilo e salva.";
            return details;
        });

        if (saved > 0) _memory = null;
    }

    private static ((int Applied, int Conflicts) Changes, string? ExportWarning) TranslatePoFile(string path,
        TranslationMemory memory, IReadOnlyList<string> tokens, bool mirror, CancellationToken cancellationToken)
    {
        var document = TranslationDocument.Load(path);
        var changes = TranslationReuse.ApplyUnambiguous(document, memory, tokens, cancellationToken);
        if (changes.Applied == 0) return (changes, null);

        cancellationToken.ThrowIfCancellationRequested();
        document.Save(path);
        if (mirror)
        {
            try { ExportSavedPo(path, PoTxtPaths.MirroredDestination(path)); }
            catch (Exception error) when (IsBatchFileError(error))
            { return (changes, $"PO salvato. Esportazione TXT da riprovare. {error.Message}"); }
        }
        return (changes, null);
    }

    private async void ConvertPoFiles()
    {
        var files = SelectPoFiles("Scegli i PO da convertire in TXT");
        if (files.Length == 0) return;

        string? destinationFolder = null;
        if (!_mirrorTxtItem.Checked)
        {
            using var picker = new FolderBrowserDialog
            {
                Description = "Cartella di destinazione per i TXT",
                UseDescriptionForTitle = true
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            destinationFolder = picker.SelectedPath;
        }
        await ConvertPoFilesAsync(files, destinationFolder);
    }

    internal Task ConvertPoFilesAsync(string[] files, string? destinationFolder)
    {
        if (destinationFolder is not null && files.Select(Path.GetFileNameWithoutExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length)
        {
            MessageBox.Show(this, "Più PO selezionati produrrebbero lo stesso nome TXT. Converti i gruppi in cartelle distinte.",
                "Converti PO in TXT", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return Task.CompletedTask;
        }

        return RunPoBatchAsync("Converti PO in TXT", files, async (path, token) =>
        {
            await Task.Run(() =>
            {
                var destination = destinationFolder is null ? PoTxtPaths.MirroredDestination(path)
                    : Path.Combine(destinationFolder, Path.ChangeExtension(Path.GetFileName(path), ".txt"));
                ExportSavedPo(path, destination, token);
            }, token);
            return null;
        });
    }

    private static void ExportSavedPo(string path, string destination, CancellationToken cancellationToken = default)
    {
        var document = TranslationDocument.Load(path);
        cancellationToken.ThrowIfCancellationRequested();
        document.ExportTxt(destination);
    }

    private async Task RunPoBatchAsync(string title, string[] paths, Func<string, CancellationToken, Task<string?>> process,
        Func<string>? details = null)
    {
        if (_busy || paths.Length == 0) return;
        using var cancellation = StartFileOperation();
        var notes = new List<string>();
        int processed = 0, failed = 0;
        try
        {
            foreach (var path in paths)
            {
                if (cancellation.IsCancellationRequested) break;
                var name = Path.GetFileName(path);
                _status.Text = $"{title} · {processed + failed + 1}/{paths.Length} · {name}";
                try
                {
                    if (!Path.GetExtension(path).Equals(".po", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("Sono supportati i file PO.");
                    var note = await process(path, cancellation.Token);
                    if (!string.IsNullOrEmpty(note)) notes.Add($"{name} · {note}");
                    processed++;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception error) when (IsBatchFileError(error))
                {
                    failed++;
                    notes.Add($"{name} · {error.Message}");
                }
            }

            if (IsDisposed || _closeAfterOperation) return;
            var summary = $"File elaborati {processed} su {paths.Length}.";
            if (failed > 0) summary += $" Errori in {failed} file.";
            if (cancellation.IsCancellationRequested) summary = $"Operazione interrotta. {summary}";
            _status.Text = $"{title} · {summary}";
            if (details is not null) summary += "\n" + details();
            if (notes.Count > 0) summary += "\n\n" + string.Join("\n", notes.Take(10));
            if (notes.Count > 10) summary += $"\nAltri file con avvisi {notes.Count - 10}.";
            MessageBox.Show(this, summary, title, MessageBoxButtons.OK,
                failed == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        finally { FinishFileOperation(); }
    }

    private static bool IsBatchFileError(Exception error) =>
        error is not OutOfMemoryException and not StackOverflowException and not OperationCanceledException;
}
