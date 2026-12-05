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
        var choices = new AutoTlChoices(this);
        var plans = new Dictionary<string, AutoTlPlan>(comparer);
        var inputsByFolder = new Dictionary<string, (TranslationMemory Memory, IReadOnlyList<string> Tokens)>(comparer);
        PoMemoryReplacements? sourceReplacements = null;
        int updated = 0, saved = 0, rewritten = 0, readWarnings = 0;
        var pendingInEditor = false;

        await RunPoBatchAsync("AutoTL su più PO", files, async (path, token) =>
        {
            plans.Remove(path, out var plan);
            if (comparer.Equals(path, opened.FilePath))
            {
                var applied = plan is null ? 0 : choices.Apply(plan, cancellationToken: token).Applied;
                var (replaced, newVersions) = sourceReplacements?.Apply(opened, token) ?? (0, 0);
                updated += applied;
                pendingInEditor = opened.IsDirty;
                if (applied + replaced > 0)
                {
                    _vertical?.SetDocument(opened, Current);
                    SelectIndex(_index);
                }
                return NewPoVersionWarning(newVersions);
            }

            var result = await Task.Run(() =>
            {
                var document = plan?.Document ?? LoadMemoryPo(path);
                var applied = plan is null ? 0 : choices.Apply(plan, cancellationToken: token).Applied;
                var (replaced, warning) = SavePoUpdates(document, applied, sourceReplacements, mirror, token);
                return (Applied: applied, Replaced: replaced, Warning: warning);
            }, token);
            updated += result.Applied;
            if (result.Applied + result.Replaced > 0) saved++;
            if (result.Replaced > 0) rewritten++;
            return result.Warning;
        }, () =>
        {
            var details = $"Battute completate {updated}. PO salvati {saved}.";
            if (rewritten > 0) details += $" PO della memoria uniformati {rewritten}.";
            if (readWarnings > 0) details += $" Avvisi di lettura {readWarnings}.";
            if (pendingInEditor) details += "\nIl PO aperto è aggiornato nell'editor. Rileggilo e salva.";
            return details;
        }, prepare: async (path, token) =>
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

            var isOpen = comparer.Equals(path, opened.FilePath);
            var document = isOpen ? opened : await Task.Run(() => TranslationDocument.Load(path), token);
            var plan = new AutoTlPlan(document, inputs.Tokens);
            var candidates = isOpen ? FindPoCandidates(plan, inputs.Memory, token)
                : await Task.Run(() => FindPoCandidates(plan, inputs.Memory, token), token);
            foreach (var (entry, suggestions) in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (TranslationReuse.IsUntranslated(entry) && !choices.Choose(plan, entry, suggestions)) _fileOperation?.Cancel();
            }
            token.ThrowIfCancellationRequested();
            plans.Add(path, plan);
        }, additionalFiles: () =>
        {
            sourceReplacements = choices.PlanPoReplacements(inputsByFolder.Values.Select(input => input.Memory));
            var selected = files.ToHashSet(comparer);
            return sourceReplacements.Files.Where(path => !selected.Contains(path)).ToArray();
        });

        if (saved > 0) _memory = null;
    }

    private static List<(TranslationEntry Entry, IReadOnlyList<TranslationSuggestion> Suggestions)> FindPoCandidates(
        AutoTlPlan plan, TranslationMemory memory, CancellationToken cancellationToken)
    {
        var candidates = new List<(TranslationEntry, IReadOnlyList<TranslationSuggestion>)>();
        foreach (var entry in plan.Document.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TranslationReuse.IsUntranslated(entry)) continue;
            var suggestions = TranslationReuse.FindSuggestions(memory, entry, plan.Language, plan.Tokens,
                excludedFile: plan.Document.FilePath);
            candidates.Add((entry, suggestions));
        }
        return candidates;
    }

    private static TranslationDocument LoadMemoryPo(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Dopo la ricerca il PO è diventato un collegamento. Indicizza di nuovo la cartella.");
        return TranslationDocument.Load(path);
    }

    private static string? NewPoVersionWarning(int newVersions) => newVersions == 0 ? null
        : $"Versioni nuove o modificate dopo la ricerca conservate ({newVersions}).";

    private static (int Replaced, string? Warning) SavePoUpdates(TranslationDocument document, int applied,
        PoMemoryReplacements? sourceReplacements, bool mirror, CancellationToken cancellationToken)
    {
        var (replaced, newVersions) = sourceReplacements?.Apply(document, cancellationToken) ?? (0, 0);
        var warning = NewPoVersionWarning(newVersions);
        if (applied + replaced == 0) return (0, warning);

        cancellationToken.ThrowIfCancellationRequested();
        var path = document.FilePath!;
        document.Save(path);
        if (mirror)
        {
            try { ExportSavedPo(path, PoTxtPaths.MirroredDestination(path)); }
            catch (Exception error) when (IsBatchFileError(error))
            {
                var exportWarning = $"PO salvato. Esportazione TXT da riprovare. {error.Message}";
                return (replaced, warning is null ? exportWarning : $"{warning} {exportWarning}");
            }
        }
        return (replaced, warning);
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
        Func<string>? details = null, Func<string, CancellationToken, Task>? prepare = null,
        Func<IReadOnlyList<string>>? additionalFiles = null)
    {
        if (_busy || paths.Length == 0) return;
        using var cancellation = StartFileOperation();
        var notes = new List<string>();
        var failed = 0;
        try
        {
            IReadOnlyList<string> ready = paths;
            if (prepare is not null)
            {
                ready = await RunPhase(paths, "Ricerca traduzioni", async (path, token) =>
                {
                    await prepare(path, token);
                    return null;
                });
            }
            var otherFiles = cancellation.IsCancellationRequested ? null : additionalFiles?.Invoke();
            var processed = await RunPhase(ready, title, process);
            if (otherFiles is { Count: > 0 }) await RunPhase(otherFiles, "Aggiornamento dei PO della memoria", process);

            if (IsDisposed || _closeAfterOperation) return;
            var summary = $"File elaborati {processed.Count} su {paths.Length}.";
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

        async Task<List<string>> RunPhase(IReadOnlyList<string> files, string stage, Func<string, CancellationToken, Task<string?>> work)
        {
            var completed = new List<string>();
            for (var index = 0; index < files.Count && !cancellation.IsCancellationRequested; index++)
            {
                var path = files[index];
                var name = Path.GetFileName(path);
                _status.Text = $"{stage} · {index + 1}/{files.Count} · {name}";
                try
                {
                    if (!Path.GetExtension(path).Equals(".po", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("Sono supportati i file PO.");
                    var note = await work(path, cancellation.Token);
                    if (!string.IsNullOrEmpty(note)) notes.Add($"{name} · {note}");
                    completed.Add(path);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
                catch (Exception error) when (IsBatchFileError(error))
                {
                    failed++;
                    notes.Add($"{name} · {error.Message}");
                }
            }
            return completed;
        }
    }

    private static bool IsBatchFileError(Exception error) =>
        error is not OutOfMemoryException and not StackOverflowException and not OperationCanceledException;
}
