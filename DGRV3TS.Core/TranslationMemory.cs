using System.Globalization;

namespace DGRV3TS.Core;

/// <summary>A previous human translation, retaining its source for review.</summary>
public sealed record TranslationSuggestion(string Text, string SourceFile, string Speaker);

/// <summary>
/// Indexes completed translations in local files. No network translation is performed and
/// source documents are never changed while scanning. Suggestions match the original text
/// with equivalent line break encodings.
/// </summary>
public sealed class TranslationMemory
{
    private static readonly HashSet<string> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".po", ".vo", ".xlsx", ".json"
    };

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".cloud-setup", "bin", "obj", "assets", "Graphics", "Sound"
    };

    private readonly Dictionary<(string Original, int Language), List<TranslationSuggestion>> suggestions;

    public IReadOnlyList<string> Warnings { get; }

    private TranslationMemory(
        Dictionary<(string Original, int Language), List<TranslationSuggestion>> suggestions,
        List<string> warnings)
    {
        this.suggestions = suggestions;
        Warnings = warnings.AsReadOnly();
    }

    /// <summary>
    /// Recursively scans a selected directory, including aligned TXT exports paired with a PO.
    /// The current document may supply original text for a pair, but never donor translations.
    /// Asset directories, build outputs and symbolic links are skipped.
    /// Cancellation propagates to the caller without returning a partially built index.
    /// </summary>
    public static TranslationMemory Scan(string directory, string? excludedFile = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        cancellationToken.ThrowIfCancellationRequested();
        directory = Path.GetFullPath(directory);
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException("La cartella della memoria di traduzione non esiste.");
        var excludedPath = string.IsNullOrWhiteSpace(excludedFile) ? null : Path.GetFullPath(excludedFile);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var warnings = new List<string>();
        var entries = new Dictionary<(string Original, int Language), List<TranslationSuggestion>>();
        var pending = new Stack<string>();
        pending.Push(directory);

        while (pending.TryPop(out var currentDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string[] paths;
            try
            {
                paths = Directory.GetFileSystemEntries(currentDirectory);
                Array.Sort(paths, StringComparer.Ordinal);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Cartella ignorata '{Path.GetRelativePath(directory, currentDirectory)}': {exception.Message}");
                continue;
            }

            var textExports = paths.Where(path => Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                .GroupBy(path => Path.GetFileNameWithoutExtension(path), comparer)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), comparer);

            foreach (var path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var attributes = File.GetAttributes(path);
                    // Following linked directories could visit the same files indefinitely.
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        if (!ExcludedDirectories.Contains(Path.GetFileName(path))) pending.Push(path);
                        continue;
                    }
                    var extension = Path.GetExtension(path);
                    if (!Formats.Contains(extension)) continue;
                    var isCurrent = comparer.Equals(path, excludedPath);
                    string? textExport = null;
                    if (extension.Equals(".po", StringComparison.OrdinalIgnoreCase))
                        textExports.TryGetValue(Path.GetFileNameWithoutExtension(path), out textExport);
                    if (comparer.Equals(textExport, excludedPath)) textExport = null;
                    if (isCurrent && textExport is null) continue;

                    cancellationToken.ThrowIfCancellationRequested();
                    var document = TranslationDocument.Load(path);
                    if (!isCurrent)
                    {
                        for (var language = 0; language < document.LanguageCount; language++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            document.SelectLanguage(language);
                            foreach (var entry in document.Entries)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                AddCandidate(entry, entry.Translation, path, language);
                            }
                        }
                    }
                    if (textExport is not null) IndexTextExport(document, textExport);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException and not OperationCanceledException)
                {
                    warnings.Add($"File ignorato '{Path.GetRelativePath(directory, path)}': {exception.Message}");
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new TranslationMemory(entries, warnings);

        void AddCandidate(TranslationEntry entry, string translation, string path, int language)
        {
            if (string.IsNullOrWhiteSpace(entry.Original) || string.IsNullOrWhiteSpace(translation)) return;
            var key = (TranslationTools.EscapeLineBreaks(entry.Original), language);
            if (!entries.TryGetValue(key, out var candidates)) entries[key] = candidates = new();
            // Keep donor identities until exclusions and speaker preference are applied.
            if (candidates.Any(candidate => candidate.Text == translation
                && candidate.Speaker == entry.Speaker && comparer.Equals(candidate.SourceFile, path))) return;
            candidates.Add(new TranslationSuggestion(translation, path, entry.Speaker));
        }

        void IndexTextExport(TranslationDocument po, string path)
        {
            try
            {
                if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return;
                var export = TranslationDocument.Load(path);
                if (po.Entries.Count != export.Entries.Count || !HasSequentialPoIds(po.Entries, cancellationToken))
                {
                    warnings.Add($"TXT ignorato '{Path.GetRelativePath(directory, path)}': conteggio o ID delle battute non allineati al PO.");
                    return;
                }

                for (var index = 0; index < po.Entries.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = po.Entries[index];
                    if (!TranslationReuse.IsUntranslated(entry)) continue;
                    var text = export.Entries[index].Original;
                    var body = TranslationTools.TrimTrailingLineBreaks(TranslationReuse.CandidateText(text));
                    var original = TranslationTools.TrimTrailingLineBreaks(entry.Original);
                    // Legacy exports did not protect a backslash immediately before a line break.
                    if (body == TranslationTools.EscapeLineBreaks(original)
                        || body == GameTextEscapes.NormalizeLineBreaks(original).Replace("\n", "\\n")) continue;
                    AddCandidate(entry, text, path, 0);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
            {
                warnings.Add($"TXT ignorato '{Path.GetRelativePath(directory, path)}': {exception.Message}");
            }
        }
    }

    private static bool HasSequentialPoIds(IReadOnlyList<TranslationEntry> entries, CancellationToken cancellationToken)
    {
        var firstId = 0;
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var context = entries[index].Context.AsSpan();
            var separator = context.IndexOf(" | ", StringComparison.Ordinal);
            var number = separator < 0 ? context : context[..separator];
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return false;
            if (index == 0 && id == 1) firstId = 1;
            if (id != firstId + index) return false;
        }
        return entries.Count > 0;
    }

    /// <summary>
    /// Returns all distinct translations for this exact original and language. When possible,
    /// the same speaker takes precedence. Multiple different texts remain explicit choices.
    /// </summary>
    public IReadOnlyList<TranslationSuggestion> Find(string original, string speaker = "", int language = 0) =>
        Find(original, speaker, language, static _ => true);

    internal IReadOnlyList<TranslationSuggestion> Find(string original, string speaker, int language,
        Func<TranslationSuggestion, bool> eligible)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(speaker);
        if (language < 0) throw new ArgumentOutOfRangeException(nameof(language));
        if (!suggestions.TryGetValue((TranslationTools.EscapeLineBreaks(original), language), out var candidates))
            return Array.Empty<TranslationSuggestion>();
        IEnumerable<TranslationSuggestion> matches = candidates.Where(eligible).ToArray();
        if (speaker.Length != 0)
        {
            var sameSpeaker = matches.Where(candidate => string.Equals(candidate.Speaker, speaker, StringComparison.Ordinal)).ToArray();
            if (sameSpeaker.Length != 0) matches = sameSpeaker;
        }
        return matches.OrderBy(candidate => candidate.SourceFile, StringComparer.Ordinal)
            .DistinctBy(candidate => candidate.Text, StringComparer.Ordinal).ToArray();
    }
}
