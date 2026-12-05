using System.Text;
using DGRV3TS.Core;

namespace DGRV3TS;

internal sealed partial class Operations
{
    private async void ScanMemory()
    {
        await ScanMemoryAsync();
    }

    private async Task<bool> ScanMemoryAsync()
    {
        StopAutoplay();
        if (_busy) return false;
        using var d = new FolderBrowserDialog { Description = "Cartella di traduzioni esistenti (incluse le sottocartelle)", UseDescriptionForTitle = true };
        if (d.ShowDialog(this) != DialogResult.OK) return false;
        using var cancellation = StartFileOperation();
        var file = _document.FilePath;
        var directory = d.SelectedPath;
        try
        {
            _status.Text = "Indicizzazione della memoria di traduzione…";
            var memory = await Task.Run(() => TranslationMemory.Scan(directory, file, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _memory = memory;
            _status.Text = $"Memoria pronta · {memory.Warnings.Count} file con avvisi.";
            if (memory.Warnings.Count > 0) MessageBox.Show(this, string.Join("\n", memory.Warnings.Take(20)), "Avvisi memoria");
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { _status.Text = "Indicizzazione annullata. La memoria precedente è stata conservata."; return false; }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Memoria non disponibile"); return false; }
        finally { FinishFileOperation(); }
    }

    private CancellationTokenSource StartFileOperation()
    {
        var cancellation = new CancellationTokenSource();
        _fileOperation = cancellation;
        _busy = true;
        UseWaitCursor = true;
        RefreshCommandState();
        return cancellation;
    }

    private void FinishFileOperation()
    {
        _fileOperation = null;
        _automaticMemoryScan = false;
        _busy = false;
        if (IsDisposed) return;
        UseWaitCursor = false; RefreshCommandState();
        if (_closeAfterOperation)
        {
            _closeAfterOperation = false;
            if (IsHandleCreated) BeginInvoke(new Action(Close));
        }
    }

    /// <summary>The v25 automatic local-memory pass, after opening PO/VO/XLSX.</summary>
    private async Task ReuseOnOpenAsync(TranslationDocument openedDocument)
    {
        if (!_reuseOnOpen || _busy || !ReferenceEquals(openedDocument, _document)
            || !TranslationReuse.SupportsAutomaticReuse(openedDocument.FilePath)
            || !openedDocument.Entries.Any(TranslationReuse.IsUntranslated)) return;
        StopAutoplay();
        _automaticMemoryScan = true;
        using var cancellation = StartFileOperation();
        var language = openedDocument.SelectedLanguage;
        var path = openedDocument.FilePath!;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var isPo = Path.GetExtension(path).Equals(".po", StringComparison.OrdinalIgnoreCase);
        var mirror = _mirrorTxtItem.Checked;
        var choices = new AutoTlChoices(this);
        AutoTlPlan? plan = null;
        int changed = 0, rewritten = 0;
        try
        {
            var memory = _memory;
            if (memory is null)
            {
                _status.Text = "Ricerca automatica delle traduzioni nella cartella del documento…";
                memory = await Task.Run(() => TranslationMemory.Scan(directory, path, cancellation.Token), cancellation.Token);
            }
            cancellation.Token.ThrowIfCancellationRequested();
            if (IsDisposed || !ReferenceEquals(openedDocument, _document) || openedDocument.SelectedLanguage != language) return;
            _memory = memory;
            plan = new AutoTlPlan(openedDocument, _catalog.ValidationTokens);
            foreach (var entry in openedDocument.Entries)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!_reuseOnOpen || openedDocument.SelectedLanguage != language) break;
                if (!TranslationReuse.IsUntranslated(entry)) continue;
                var suggestions = TranslationReuse.FindSuggestions(memory, entry, language,
                    plan.Tokens, excludedFile: openedDocument.FilePath);
                if (!choices.Choose(plan, entry, suggestions)) break;
            }
            cancellation.Token.ThrowIfCancellationRequested();
            (changed, var prefilled) = choices.Apply(plan, prefillPo: isPo);
            var sourceReplacements = choices.PlanPoReplacements([memory]);
            var writeWarnings = new List<string>();
            if (sourceReplacements.Files.Count > 0)
            {
                _memory = null;
                foreach (var source in sourceReplacements.Files)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(source);
                    _status.Text = $"Aggiornamento dei PO della memoria · {name}";
                    try
                    {
                        var result = await Task.Run(() => SavePoUpdates(LoadMemoryPo(source), 0, sourceReplacements, mirror, cancellation.Token),
                            cancellation.Token);
                        if (result.Replaced > 0) rewritten++;
                        if (result.Warning is { } warning) writeWarnings.Add($"{name} · {warning}");
                    }
                    catch (Exception error) when (IsBatchFileError(error)) { writeWarnings.Add($"{name} · {error.Message}"); }
                }
                _memory = await Task.Run(() => TranslationMemory.Scan(directory, path, cancellation.Token), cancellation.Token);
            }
            var summary = $"Memoria automatica: {changed} battute riutilizzate; {memory.Warnings.Count} avvisi di lettura.";
            if (prefilled > 0) summary += $" Tag iniziali inseriti in {prefilled} battute da tradurre.";
            ReportAutoTlStatus(openedDocument, changed, summary);
            if (rewritten > 0) _status.Text += $" PO della memoria uniformati {rewritten}.";
            if (writeWarnings.Count > 0)
                MessageBox.Show(this, string.Join("\n", writeWarnings.Take(20)), "Avvisi aggiornamento memoria",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!IsDisposed && ReferenceEquals(openedDocument, _document))
            {
                if (plan is not null) changed += choices.Apply(plan, prefillPo: isPo).Applied;
                _status.Text = $"Ricerca automatica annullata. {changed} modifiche conservate nell'editor.";
                if (rewritten > 0) _status.Text += $" PO della memoria uniformati {rewritten}.";
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { if (!IsDisposed) MessageBox.Show(this, error.Message, "Memoria automatica non disponibile"); }
        finally
        {
            if (!IsDisposed && ReferenceEquals(openedDocument, _document))
            { _vertical?.SetDocument(openedDocument, Current); SelectIndex(_index); }
            FinishFileOperation();
        }
    }

    private async void Suggest()
    {
        StopAutoplay();
        if (Current is not { } entry) return;
        var document = _document;
        var language = document.SelectedLanguage;
        if (_memory is null && !await ScanMemoryAsync()) return;
        if (_memory is null || !ReferenceEquals(document, _document) || language != document.SelectedLanguage) return;
        var suggestions = TranslationReuse.FindSuggestions(_memory, entry, language,
            _catalog.ValidationTokens, requireCompatible: false, excludedFile: document.FilePath);
        if (suggestions.Count == 0)
        {
            var occurrences = _memory.CountOccurrences(entry.Original, language, excludedFile: document.FilePath);
            var message = occurrences switch
            {
                (1, 1) => "L'originale compare una volta nei file consultati. La traduzione è ancora vuota.",
                (var total, var untranslated) when total > 1 && total == untranslated =>
                    $"L'originale compare {total} volte nei file consultati. Tutte le occorrenze sono ancora da tradurre.",
                _ => "Nessun suggerimento disponibile per questa battuta."
            };
            MessageBox.Show(this, message, "Suggerimenti per questa battuta", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var d = new SuggestionDialog(suggestions)
        { Text = $"Suggerimenti · battuta {entry.Id} · {entry.Speaker}" };
        if (d.ShowDialog(this) == DialogResult.OK && d.SelectedText is not null && _document.Entries.Contains(entry))
        {
            var issues = TranslationTools.Validate(TranslationReuse.CandidateText(entry.Original), d.SelectedText, _catalog.ValidationTokens);
            if (issues.Count > 0 && MessageBox.Show(this,
                string.Join("\n", issues.Select(issue => issue.Message)) + "\n\nUsare comunque questo suggerimento?",
                "Segnaposto da controllare", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _document.UpdateTranslation(entry, TranslationReuse.PrepareTranslation(d.SelectedText));
            _vertical?.RefreshEntry(entry);
            SelectIndex(_document.Entries.IndexOf(entry));
        }
    }

    private async void FillFromMemory()
    {
        StopAutoplay();
        var document = _document;
        var language = document.SelectedLanguage;
        if (_memory is null && !await ScanMemoryAsync()) return;
        if (_memory is null || !ReferenceEquals(document, _document) || language != document.SelectedLanguage) return;
        if (MessageBox.Show(this, "Completare le traduzioni vuote con i soli suggerimenti univoci? Le traduzioni esistenti non saranno sostituite.", "Memoria di traduzione", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var (changed, conflicts) = TranslationReuse.ApplyUnambiguous(document, _memory, _catalog.ValidationTokens);
        _vertical?.SetDocument(_document, Current); SelectIndex(_index);
        ReportAutoTlStatus(document, changed, $"Completate {changed} battute · {conflicts} conflitti lasciati alla revisione manuale.");
    }

    private void ReportAutoTlStatus(TranslationDocument document, int changed, string summary)
    {
        var allAutomatic = changed > 0 && document.Entries.All(entry =>
            entry.Translation.Contains(TranslationReuse.Marker, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(TranslationReuse.CandidateText(entry.Translation)));
        _status.Text = allAutomatic ? "AutoTL ha completato tutte le battute. Rileggile prima di salvare." : summary;
    }

    private void Replace()
    {
        StopAutoplay();
        if (Current is null) return;
        using var d = new ReplaceDialog();
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (d.All && MessageBox.Show(this, "Sostituire in tutte le traduzioni della lingua selezionata?", "Sostituisci tutto", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        var entries = d.All ? _document.Entries.ToArray() : new[] { Current };
        int count = 0;
        foreach (var e in entries)
        {
            var text = e.Translation.Replace(d.Find, d.Replacement, d.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            if (text == e.Translation) continue;
            _document.UpdateTranslation(e, text); count++;
        }
        _vertical?.SetDocument(_document, Current); SelectIndex(_index);
        _status.Text = $"Sostituzione completata in {count} battute.";
    }
}
