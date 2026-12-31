using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Babel.Models;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed partial class GlossaryManager
{
    public const string DefaultCustomGlossaryId = "my-custom";
    private const int MaxHintsPerMessage = 12;

    private static readonly JsonSerializerOptions WriteJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly string builtInDir;
    private readonly string userDir;
    private readonly object syncLock = new();

    private List<LoadedGlossary> glossaries = [];
    private Dictionary<string, string> builtInFilesById = new(StringComparer.OrdinalIgnoreCase);
    private List<(string GlossaryId, string Language, bool IsUser, GlossaryEntry Entry, string MatchMode, bool RaidOnly)> forwardIndex = [];
    private List<(string GlossaryId, string Language, bool IsUser, string Alias, string Term, bool RaidOnly)> reverseIndex = [];

    public int Revision { get; private set; } = 1;
    public string UserGlossariesDirectory => userDir;
    public string LastStatus { get; private set; } = string.Empty;

    public IReadOnlyList<LoadedGlossary> Glossaries
    {
        get { lock (syncLock) return [.. glossaries]; }
    }

    public GlossaryManager(Configuration config, IPluginLog log, string pluginConfigDirectory, string? pluginInstallDirectory = null)
    {
        this.config = config;
        this.log = log;

        builtInDir = ResolveBuiltInDirectory(pluginInstallDirectory);
        userDir = Path.Combine(pluginConfigDirectory, "glossaries");

        Directory.CreateDirectory(userDir);
        Reload();
    }

    private static string ResolveBuiltInDirectory(string? pluginInstallDirectory)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(pluginInstallDirectory))
            candidates.Add(Path.Combine(pluginInstallDirectory, "glossaries"));

        var asmLoc = typeof(GlossaryManager).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(asmLoc))
        {
            var asmDir = Path.GetDirectoryName(asmLoc);
            if (!string.IsNullOrWhiteSpace(asmDir))
                candidates.Add(Path.Combine(asmDir, "glossaries"));
        }

        if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory))
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "glossaries"));

        foreach (var dir in candidates)
        {
            if (Directory.Exists(dir))
                return dir;
        }

        return candidates.FirstOrDefault() ?? Path.Combine(AppContext.BaseDirectory, "glossaries");
    }

    public void Reload()
    {
        var loaded = new List<LoadedGlossary>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var builtInMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        LoadFromDirectory(builtInDir, isBuiltIn: true, loaded, seenIds, builtInMap);
        LoadFromDirectory(userDir, isBuiltIn: false, loaded, seenIds, builtInMap);

        // Put user/custom glossaries first so they are easy to find and take priority over built-in terms
        loaded.Sort((a, b) =>
        {
            var userCmp = a.IsBuiltIn.CompareTo(b.IsBuiltIn);
            if (userCmp != 0) return userCmp;
            if (a.Id.Equals(DefaultCustomGlossaryId, StringComparison.OrdinalIgnoreCase)) return -1;
            if (b.Id.Equals(DefaultCustomGlossaryId, StringComparison.OrdinalIgnoreCase)) return 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        var fwd = new List<(string, string, bool, GlossaryEntry, string, bool)>();
        var rev = new List<(string, string, bool, string, string, bool)>();

        foreach (var g in loaded)
        {
            var isUser = !g.IsBuiltIn;
            foreach (var entry in g.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Term) || string.IsNullOrWhiteSpace(entry.Meaning))
                    continue;

                var term = entry.Term.Trim();
                var meaning = entry.Meaning.Trim();
                var matchMode = ResolveMatchMode(entry.Match, term);
                var raidOnly = !isUser && string.Equals(entry.Context, "raid", StringComparison.OrdinalIgnoreCase);

                fwd.Add((g.Id, g.Language, isUser, entry, matchMode, raidOnly));

                var addedAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (entry.EnAliases is { Length: > 0 })
                {
                    foreach (var rawAlias in entry.EnAliases)
                    {
                        var alias = rawAlias.Trim();
                        if (!string.IsNullOrEmpty(alias) && addedAliases.Add(alias))
                            rev.Add((g.Id, g.Language, isUser, alias, term, raidOnly));
                    }
                }

                // For user/custom glossaries, also allow reverse matching directly on the meaning (and "/" alternatives)
                if (isUser || g.Language is "custom" or "any")
                {
                    foreach (var part in meaning.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (part.Length >= 2 && addedAliases.Add(part))
                            rev.Add((g.Id, g.Language, isUser, part, term, false));
                    }
                }
            }
        }

        // User entries first, then longest term/alias first so specific phrases beat substrings.
        // Put color-homonym single-kanji jobs (白/黒/赤/青) after unambiguous single-char jobs so
        // e.g. "白と占" sees 占 first and activates raid context for 白 too.
        fwd.Sort((a, b) =>
        {
            var userCmp = b.Item3.CompareTo(a.Item3);
            if (userCmp != 0) return userCmp;
            var lenCmp = b.Item4.Term.Length.CompareTo(a.Item4.Term.Length);
            if (lenCmp != 0) return lenCmp;
            var aColor = a.Item4.Term.Length == 1 && JpColorKanjiJobs.Contains(a.Item4.Term[0]);
            var bColor = b.Item4.Term.Length == 1 && JpColorKanjiJobs.Contains(b.Item4.Term[0]);
            return aColor.CompareTo(bColor);
        });
        rev.Sort((a, b) =>
        {
            var userCmp = b.Item3.CompareTo(a.Item3);
            if (userCmp != 0) return userCmp;
            return b.Item4.Length.CompareTo(a.Item4.Length);
        });

        lock (syncLock)
        {
            glossaries = loaded;
            builtInFilesById = builtInMap;
            forwardIndex = fwd;
            reverseIndex = rev;
            Revision++;
        }

        var totalTerms = loaded.Sum(g => g.Entries.Count);
        LastStatus = $"Loaded {loaded.Count} glossaries ({totalTerms} terms)";
        log.Debug($"Babel glossaries reloaded from '{builtInDir}' & '{userDir}': {loaded.Count} files, {totalTerms} terms.");
    }

    public void BumpRevision()
    {
        lock (syncLock)
            Revision++;
    }

    public bool IsGlossaryEnabled(string glossaryId)
        => !config.DisabledGlossaryIds.Contains(glossaryId);

    private static readonly HashSet<char> JpSingleKanjiJobs =
    [
        '暗', '戦', '白', '学', '占', '賢', '竜', '侍', '忍', '黒', '召', '赤', '詩', '機', '踊', '青',
    ];

    private static readonly HashSet<char> JpSingleKatakanaJobs =
    [
        'ナ', 'ガ', 'リ', 'ヴ', 'モ', 'ピ',
    ];

    private static readonly HashSet<char> JpColorKanjiJobs =
    [
        '白', '黒', '赤', '青',
    ];

    private static readonly HashSet<char> JpLeftParticles =
    [
        'は', 'が', 'を', 'に', 'で', 'と', 'も', 'の', 'や', 'へ', 'か',
    ];

    private static readonly HashSet<char> JpRightParticles =
    [
        'は', 'が', 'を', 'に', 'で', 'と', 'も', 'の', 'や', 'へ', 'か', 'ね', 'よ',
    ];

    private static readonly string[] JpJobRightSuffixes =
    [
        "さん", "ちゃん", "くん", "様", "氏", "側", "組", "枠", "待ち", "募", "求",
        "お願い", "頼む", "よろ", "ありがとう", "あり", "です", "だ",
    ];

    private static readonly string[] JpRolePrefixes =
    [
        "MT", "ST", "H1", "H2", "D1", "D2", "D3", "D4", "T1", "T2", "PH", "BH",
    ];

    public IReadOnlyList<(string Source, string Target)> FindMatches(
        string sourceText,
        string targetLanguage,
        bool? useGlossaryOverride = null,
        bool forceRaidContext = false,
        int maxHints = MaxHintsPerMessage)
    {
        var useGlossary = useGlossaryOverride ?? config.IncludeFfxivGlossary;
        if (!useGlossary || string.IsNullOrWhiteSpace(sourceText))
            return [];

        var targetCode = TranslationOptions.NormalizeTargetCode(targetLanguage);
        var hintLimit = Math.Clamp(maxHints, 1, 24);

        List<(string GlossaryId, string Language, bool IsUser, GlossaryEntry Entry, string MatchMode, bool RaidOnly)> fwdSnap;
        List<(string GlossaryId, string Language, bool IsUser, string Alias, string Term, bool RaidOnly)> revSnap;
        lock (syncLock)
        {
            fwdSnap = forwardIndex;
            revSnap = reverseIndex;
        }

        var rawMatches = new List<(int StartIndex, string Source, string Target)>();
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var consumed = new bool[sourceText.Length];
        var lower = sourceText.ToLowerInvariant();
        var hasRaidContext = forceRaidContext || HasRaidContextSignal(sourceText);

        // Two-pass forward matching: pass 0 matches always-on terms (and unlocks raid context if an FFXIV term hits);
        // pass 1 matches raid-context-gated terms only when raid context is present or the message is standalone.
        for (var pass = 0; pass < 2; pass++)
        {
            var matchRaidOnly = pass == 1;
            foreach (var (glossaryId, language, isUser, entry, matchMode, raidOnly) in fwdSnap)
            {
                if (raidOnly != matchRaidOnly)
                    continue;
                if (rawMatches.Count >= hintLimit)
                    break;
                if (config.DisabledGlossaryIds.Contains(glossaryId))
                    continue;

                var isCustomLang = language is "custom" or "any";
                if (!isCustomLang)
                {
                    if (targetCode == "ja" && language.Equals("ja", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                var term = entry.Term.Trim();
                if (seenSources.Contains(term))
                    continue;

                var isJpShort = language.Equals("ja", StringComparison.OrdinalIgnoreCase)
                    && matchMode == "standalone"
                    && term.Length == 1
                    && entry.Category is "job" or "mechanic" or "pf";

                var span = IsLatinOnly(term)
                    ? FindUnconsumedWordBoundary(lower, term.ToLowerInvariant(), consumed)
                    : isJpShort
                        ? FindUnconsumedJpShortTerm(sourceText, term[0], entry.Category == "job", hasRaidContext, consumed)
                        : FindUnconsumedTerm(sourceText, term, matchMode, consumed);

                if (!span.HasValue)
                    continue;

                if (raidOnly && !hasRaidContext && !IsStandaloneCallout(sourceText, span.Value.Start, span.Value.Length))
                    continue;

                MarkConsumed(consumed, span.Value.Start, span.Value.Length);
                var cleanedTarget = CleanGlossaryTarget(entry.Meaning);
                var matchedSource = IsLatinOnly(term)
                    ? sourceText.Substring(span.Value.Start, span.Value.Length)
                    : term;
                seenSources.Add(term);
                if (!string.IsNullOrEmpty(cleanedTarget) && seenTargets.Add(cleanedTarget))
                {
                    rawMatches.Add((span.Value.Start, matchedSource, cleanedTarget));
                    if (!raidOnly && entry.Category is "mechanic" or "pf" or "strat" or "role" or "job")
                        hasRaidContext = true;
                }
            }
        }

        // Two-pass reverse matching: always-on aliases first, then raid-gated aliases when raid context applies
        for (var pass = 0; pass < 2; pass++)
        {
            var matchRaidOnly = pass == 1;
            foreach (var (glossaryId, language, isUser, alias, term, raidOnly) in revSnap)
            {
                if (raidOnly != matchRaidOnly)
                    continue;
                if (rawMatches.Count >= hintLimit)
                    break;
                if (config.DisabledGlossaryIds.Contains(glossaryId))
                    continue;
                if (seenSources.Contains(alias))
                    continue;

                var isCustomLang = language is "custom" or "any";
                if (!isCustomLang)
                {
                    if (targetCode == "ja" && !language.Equals("ja", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (targetCode is not ("ja" or "zh-hans" or "zh-hant"))
                        continue;
                }

                var span = IsLatinOnly(alias)
                    ? FindUnconsumedWordBoundary(lower, alias.ToLowerInvariant(), consumed)
                    : FindUnconsumedTerm(sourceText, alias, "substring", consumed);

                if (!span.HasValue)
                    continue;

                if (raidOnly && !hasRaidContext && !IsStandaloneCallout(sourceText, span.Value.Start, span.Value.Length))
                    continue;

                MarkConsumed(consumed, span.Value.Start, span.Value.Length);
                var mappedTerm = CleanGlossaryTarget(term);
                if (!isCustomLang)
                {
                    if (targetCode == "zh-hant")
                        mappedTerm = ChineseScriptConverter.ToTraditional(mappedTerm);
                    else if (targetCode == "zh-hans")
                        mappedTerm = ChineseScriptConverter.ToSimplified(mappedTerm);
                }

                var matchedAlias = IsLatinOnly(alias)
                    ? sourceText.Substring(span.Value.Start, span.Value.Length)
                    : alias;
                seenSources.Add(alias);
                if (!string.IsNullOrEmpty(mappedTerm) && seenTargets.Add(mappedTerm))
                {
                    rawMatches.Add((span.Value.Start, matchedAlias, mappedTerm));
                    if (!raidOnly)
                        hasRaidContext = true;
                }
            }
        }

        // Order matched hints left-to-right to match source sentence order for small local models
        rawMatches.Sort((a, b) => a.StartIndex.CompareTo(b.StartIndex));
        return rawMatches.Select(m => (m.Source, m.Target)).ToList();
    }

    public string BuildHint(string sourceText, string targetLanguage)
    {
        var matches = FindMatches(sourceText, targetLanguage);
        return matches.Count > 0
            ? "Glossary: " + string.Join("; ", matches.Select(m => $"{m.Source}={m.Target}")) + "."
            : string.Empty;
    }

    public bool ContainsKnownTermForLanguage(string text, string langPrefix)
    {
        List<(string GlossaryId, string Language, bool IsUser, GlossaryEntry Entry, string MatchMode, bool RaidOnly)> snap;
        lock (syncLock)
            snap = forwardIndex;

        foreach (var (glossaryId, language, _, entry, matchMode, _) in snap)
        {
            if (!language.StartsWith(langPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (config.DisabledGlossaryIds.Contains(glossaryId))
                continue;
            if (MatchesTerm(text, entry.Term.Trim(), matchMode))
                return true;
        }

        return false;
    }

    public string EnsureDefaultUserGlossary()
    {
        var existing = Glossaries.FirstOrDefault(g => !g.IsBuiltIn && g.Id.Equals(DefaultCustomGlossaryId, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return existing.Id;

        Directory.CreateDirectory(userDir);
        var path = Path.Combine(userDir, $"{DefaultCustomGlossaryId}.json");
        if (!File.Exists(path))
        {
            var file = new GlossaryFile
            {
                Id = DefaultCustomGlossaryId,
                Name = "My Custom Words",
                Language = "custom",
                Description = "Your own custom words, names, nicknames, and FFXIV terms (works in both directions).",
                Entries = [],
            };
            File.WriteAllText(path, JsonSerializer.Serialize(file, WriteJsonOptions));
        }

        Reload();
        return DefaultCustomGlossaryId;
    }

    public bool CreateCustomGlossary(string name, string language, string description, out string createdId, out string message)
    {
        createdId = string.Empty;
        var cleanName = name.Trim();
        if (string.IsNullOrEmpty(cleanName))
        {
            message = "Enter a name for the glossary.";
            return false;
        }

        var slug = SlugRegex().Replace(cleanName.ToLowerInvariant(), "-").Trim('-');
        if (string.IsNullOrEmpty(slug))
            slug = "custom-list";

        var candidateId = slug;
        var suffix = 2;
        while (Glossaries.Any(g => g.Id.Equals(candidateId, StringComparison.OrdinalIgnoreCase)))
            candidateId = $"{slug}-{suffix++}";

        try
        {
            Directory.CreateDirectory(userDir);
            var path = Path.Combine(userDir, $"{candidateId}.json");
            var file = new GlossaryFile
            {
                Id = candidateId,
                Name = cleanName,
                Language = string.IsNullOrWhiteSpace(language) ? "custom" : language.Trim().ToLowerInvariant(),
                Description = description.Trim(),
                Entries = [],
            };

            File.WriteAllText(path, JsonSerializer.Serialize(file, WriteJsonOptions));
            Reload();
            createdId = candidateId;
            message = $"Created '{cleanName}'.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to create custom glossary '{cleanName}'.");
            message = $"Couldn't create glossary: {ex.Message}";
            return false;
        }
    }

    public bool AddOrUpdateEntry(string glossaryId, int? editIndex, GlossaryEntry entry, out string message)
    {
        var term = entry.Term?.Trim() ?? string.Empty;
        var meaning = entry.Meaning?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(term) || string.IsNullOrEmpty(meaning))
        {
            message = "Both Word and Translation are required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(glossaryId))
            glossaryId = EnsureDefaultUserGlossary();

        var target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        if (target == null)
        {
            glossaryId = EnsureDefaultUserGlossary();
            target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        }

        if (target == null || target.IsBuiltIn)
        {
            message = "Pick a custom glossary, or customize a built-in one first.";
            return false;
        }

        try
        {
            var file = ReadGlossaryFile(target.FilePath, target);
            var cleaned = new GlossaryEntry
            {
                Term = term,
                Meaning = meaning,
                Category = string.IsNullOrWhiteSpace(entry.Category) ? null : entry.Category.Trim(),
                Match = string.IsNullOrWhiteSpace(entry.Match) ? null : entry.Match.Trim().ToLowerInvariant(),
                Context = string.IsNullOrWhiteSpace(entry.Context) ? null : entry.Context.Trim().ToLowerInvariant(),
                EnAliases = entry.EnAliases is { Length: > 0 }
                    ? entry.EnAliases.Select(a => a.Trim()).Where(a => !string.IsNullOrEmpty(a)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    : null,
            };

            if (cleaned.EnAliases is { Length: 0 })
                cleaned.EnAliases = null;

            if (editIndex.HasValue && editIndex.Value >= 0 && editIndex.Value < file.Entries.Count)
            {
                file.Entries[editIndex.Value] = cleaned;
                message = $"Updated '{term}'.";
            }
            else
            {
                var existingIdx = file.Entries.FindIndex(e => string.Equals(e.Term.Trim(), term, StringComparison.OrdinalIgnoreCase));
                if (existingIdx >= 0)
                {
                    file.Entries[existingIdx] = cleaned;
                    message = $"Updated '{term}' in {target.Name}.";
                }
                else
                {
                    file.Entries.Insert(0, cleaned);
                    message = $"Added '{term}' → '{meaning}' to {target.Name}.";
                }
            }

            File.WriteAllText(target.FilePath, JsonSerializer.Serialize(file, WriteJsonOptions));
            Reload();
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to save glossary entry to {glossaryId}.");
            message = $"Save failed: {ex.Message}";
            return false;
        }
    }

    public bool DeleteEntry(string glossaryId, int entryIndex, out string message)
    {
        var target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        if (target == null || target.IsBuiltIn)
        {
            message = "Can't delete words from a built-in glossary.";
            return false;
        }

        try
        {
            var file = ReadGlossaryFile(target.FilePath, target);
            if (entryIndex < 0 || entryIndex >= file.Entries.Count)
            {
                message = "Entry not found.";
                return false;
            }

            var removed = file.Entries[entryIndex].Term;
            file.Entries.RemoveAt(entryIndex);
            File.WriteAllText(target.FilePath, JsonSerializer.Serialize(file, WriteJsonOptions));
            Reload();
            message = $"Removed '{removed}'.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to delete entry from {glossaryId}.");
            message = $"Delete failed: {ex.Message}";
            return false;
        }
    }

    public bool DuplicateBuiltInToUser(string glossaryId, out string message)
    {
        var target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        if (target == null || !target.IsBuiltIn)
        {
            message = "Glossary is already editable.";
            return false;
        }

        try
        {
            Directory.CreateDirectory(userDir);
            var dest = Path.Combine(userDir, Path.GetFileName(target.FilePath));
            File.Copy(target.FilePath, dest, overwrite: true);
            Reload();
            message = $"'{target.Name}' is now editable.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to duplicate built-in glossary {glossaryId}.");
            message = $"Couldn't copy glossary: {ex.Message}";
            return false;
        }
    }

    public bool ResetBuiltInOverride(string glossaryId, out string message)
    {
        var target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        if (target == null || target.IsBuiltIn || !target.OverridesBuiltIn)
        {
            message = "This glossary doesn't override a built-in list.";
            return false;
        }

        try
        {
            if (File.Exists(target.FilePath))
                File.Delete(target.FilePath);
            Reload();
            message = $"Reset '{target.Name}' back to built-in defaults.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to reset glossary override {glossaryId}.");
            message = $"Reset failed: {ex.Message}";
            return false;
        }
    }

    public bool DeleteCustomGlossary(string glossaryId, out string message)
    {
        var target = Glossaries.FirstOrDefault(g => g.Id.Equals(glossaryId, StringComparison.OrdinalIgnoreCase));
        if (target == null || target.IsBuiltIn)
        {
            message = "Can't delete a built-in glossary.";
            return false;
        }

        try
        {
            if (File.Exists(target.FilePath))
                File.Delete(target.FilePath);
            config.DisabledGlossaryIds.Remove(target.Id);
            config.Save();
            Reload();
            message = $"Deleted '{target.Name}'.";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to delete custom glossary {glossaryId}.");
            message = $"Delete failed: {ex.Message}";
            return false;
        }
    }

    public bool TryImportFile(string sourcePath, out string message)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                message = "File not found.";
                return false;
            }

            var json = File.ReadAllText(sourcePath);
            var parsed = JsonSerializer.Deserialize<GlossaryFile>(json);
            if (parsed == null || parsed.Entries.Count == 0)
            {
                message = "Invalid glossary JSON (needs at least one entry).";
                return false;
            }

            Directory.CreateDirectory(userDir);
            var fileName = Path.GetFileName(sourcePath);
            var dest = Path.Combine(userDir, fileName);
            File.Copy(sourcePath, dest, overwrite: true);
            Reload();
            message = $"Imported {fileName} ({parsed.Entries.Count} terms).";
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, $"Failed to import glossary {sourcePath}");
            message = $"Import failed: {ex.Message}";
            return false;
        }
    }

    public void OpenUserFolder()
    {
        try
        {
            Directory.CreateDirectory(userDir);
            Process.Start(new ProcessStartInfo
            {
                FileName = userDir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to open glossaries folder.");
        }
    }

    private static GlossaryFile ReadGlossaryFile(string filePath, LoadedGlossary fallback)
    {
        if (File.Exists(filePath))
        {
            var parsed = JsonSerializer.Deserialize<GlossaryFile>(File.ReadAllText(filePath));
            if (parsed != null)
                return parsed;
        }

        return new GlossaryFile
        {
            Id = fallback.Id,
            Name = fallback.Name,
            Language = fallback.Language,
            Description = fallback.Description,
            Entries = [.. fallback.Entries],
        };
    }

    private void LoadFromDirectory(
        string dir,
        bool isBuiltIn,
        List<LoadedGlossary> loaded,
        HashSet<string> seenIds,
        Dictionary<string, string> builtInMap)
    {
        if (!Directory.Exists(dir))
            return;

        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = File.ReadAllText(file);
                var parsed = JsonSerializer.Deserialize<GlossaryFile>(json);
                if (parsed == null)
                    continue;

                // Allow empty user glossaries so newly created lists show up immediately in the editor
                if (isBuiltIn && parsed.Entries.Count == 0)
                    continue;

                var id = string.IsNullOrWhiteSpace(parsed.Id)
                    ? Path.GetFileNameWithoutExtension(file).ToLowerInvariant()
                    : parsed.Id.Trim();

                if (isBuiltIn)
                    builtInMap[id] = file;

                var overridesBuiltIn = !isBuiltIn && builtInMap.ContainsKey(id);

                // Allow user files with the same ID to override built-in ones cleanly
                if (!seenIds.Add(id))
                {
                    if (!isBuiltIn)
                        loaded.RemoveAll(g => g.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                    else
                        continue;
                }

                loaded.Add(new LoadedGlossary(
                    id,
                    string.IsNullOrWhiteSpace(parsed.Name) ? id : parsed.Name.Trim(),
                    string.IsNullOrWhiteSpace(parsed.Language) ? "custom" : parsed.Language.Trim().ToLowerInvariant(),
                    parsed.Description?.Trim() ?? string.Empty,
                    isBuiltIn,
                    overridesBuiltIn,
                    file,
                    parsed.Entries));
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Skipping invalid glossary file: {file}");
            }
        }
    }

    private static bool IsLatinOnly(string text)
    {
        var hasLetter = false;
        foreach (var ch in text)
        {
            if (ch > 0x024F)
                return false;
            if (char.IsLetter(ch))
                hasLetter = true;
        }
        return hasLetter;
    }

    private static string CleanGlossaryTarget(string raw)
    {
        var s = raw.Trim();
        var slashIdx = s.IndexOf(" / ", StringComparison.Ordinal);
        if (slashIdx > 0)
            s = s[..slashIdx].Trim();
        return s;
    }

    private static void MarkConsumed(bool[] consumed, int start, int length)
    {
        var end = Math.Min(consumed.Length, start + length);
        for (var i = start; i < end; i++)
            consumed[i] = true;
    }

    private static bool AnyConsumed(bool[] consumed, int start, int length)
    {
        var end = Math.Min(consumed.Length, start + length);
        for (var i = start; i < end; i++)
        {
            if (consumed[i])
                return true;
        }
        return false;
    }

    private static string ResolveMatchMode(string? explicitMatch, string term)
    {
        if (!string.IsNullOrWhiteSpace(explicitMatch))
            return explicitMatch.Trim().ToLowerInvariant();
        if (term.Length <= 1)
            return "standalone";
        if (term.Length <= 2 && IsPureKatakana(term))
            return "katakana";
        return "substring";
    }

    private static bool IsPureKatakana(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        foreach (var ch in text)
        {
            if (!IsKatakanaLetter(ch))
                return false;
        }
        return true;
    }

    private static bool IsKatakanaLetter(char ch)
        => (ch >= '\u30A1' && ch <= '\u30FA') || ch == '\u30FC';

    private static bool HasRaidContextSignal(string text)
    {
        if (RaidSignalRegex().IsMatch(text))
            return true;

        return text.Contains("ボス", StringComparison.Ordinal)
            || text.Contains("フェーズ", StringComparison.Ordinal)
            || text.Contains("クリア", StringComparison.Ordinal)
            || text.Contains("パーティ", StringComparison.Ordinal)
            || text.Contains("零式", StringComparison.Ordinal)
            || text.Contains("副本", StringComparison.Ordinal)
            || text.Contains("团本", StringComparison.Ordinal)
            || text.Contains("團本", StringComparison.Ordinal)
            || text.Contains("开荒", StringComparison.Ordinal)
            || text.Contains("開荒", StringComparison.Ordinal)
            || text.Contains("灭团", StringComparison.Ordinal)
            || text.Contains("滅團", StringComparison.Ordinal)
            || text.Contains("分摊", StringComparison.Ordinal)
            || text.Contains("分攤", StringComparison.Ordinal)
            || text.Contains("防击退", StringComparison.Ordinal)
            || text.Contains("防擊退", StringComparison.Ordinal)
            || text.Contains("减伤", StringComparison.Ordinal)
            || text.Contains("減傷", StringComparison.Ordinal);
    }

    private static bool IsStandaloneCallout(string text, int start, int length)
    {
        var extraChars = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (i >= start && i < start + length)
                continue;
            var ch = text[i];
            if (IsBoundaryChar(ch))
                continue;
            extraChars++;
            if (extraChars > 2)
                return false;
        }
        return true;
    }

    private static (int Start, int Length)? FindUnconsumedJpShortTerm(
        string text,
        char ch,
        bool isJob,
        bool hasRaidContext,
        bool[] consumed)
    {
        var start = 0;
        while (start < text.Length)
        {
            var idx = text.IndexOf(ch, start);
            if (idx < 0)
                return null;

            if (!AnyConsumed(consumed, idx, 1) && MatchesJpShortBoundary(text, idx, ch, isJob, hasRaidContext))
                return (idx, 1);

            start = idx + 1;
        }

        return null;
    }

    private static bool MatchesJpShortBoundary(string text, int idx, char ch, bool isJob, bool hasRaidContext)
    {
        var isKatakanaJob = isJob && JpSingleKatakanaJobs.Contains(ch);
        var isColorJob = isJob && JpColorKanjiJobs.Contains(ch);
        var isDifficultyPrefix = ch is '絶' or '極' or '幻';

        var leftBoundary = idx == 0 || IsBoundaryChar(text[idx - 1]);
        var rightIdx = idx + 1;
        var rightBoundary = rightIdx >= text.Length || IsBoundaryChar(text[rightIdx]);

        // Pure standalone (whitespace/punctuation/start/end on both sides) always matches
        if (leftBoundary && rightBoundary)
            return true;

        var leftChar = idx > 0 ? text[idx - 1] : '\0';
        var rightChar = rightIdx < text.Length ? text[rightIdx] : '\0';

        // Single-katakana jobs must never match inside a longer katakana word (e.g. ナイス, ガチ, リビング, モグコレ, ピクニック)
        if (isKatakanaJob)
        {
            if ((!leftBoundary && IsKatakanaLetter(leftChar)) || (!rightBoundary && IsKatakanaLetter(rightChar)))
                return false;
        }

        var leftRolePrefix = isJob && HasJpRolePrefix(text, idx);
        var leftParticle = !leftBoundary && JpLeftParticles.Contains(leftChar);
        var leftJobAdj = isJob && !leftBoundary && IsAdjacentJobChar(leftChar, ch, hasRaidContext);

        var rightParticle = !rightBoundary && JpRightParticles.Contains(rightChar);
        var rightSuffix = !rightBoundary && HasJpRightSuffix(text, rightIdx);
        var rightJobAdj = isJob && !rightBoundary && IsAdjacentJobChar(ch, rightChar, hasRaidContext);
        var rightDifficultyName = isDifficultyPrefix && !rightBoundary && IsKatakanaLetter(rightChar);

        var leftOk = leftBoundary || leftParticle || leftRolePrefix || leftJobAdj;
        var rightOk = rightBoundary || rightParticle || rightSuffix || rightJobAdj || rightDifficultyName;

        if (!leftOk || !rightOk)
            return false;

        // Guard color-homonym jobs (白/黒/赤/青) in casual non-raid chat (e.g. "白が好き", "赤と黒"):
        // require raid context, an explicit role/job pairing, or a person/slot suffix (e.g. "白さん", "黒枠").
        if (isColorJob && !hasRaidContext && !leftRolePrefix && !leftJobAdj && !rightJobAdj && !rightSuffix)
            return false;

        return true;
    }

    private static bool IsAdjacentJobChar(char left, char right, bool hasRaidContext)
    {
        var leftIsJob = JpSingleKanjiJobs.Contains(left) || JpSingleKatakanaJobs.Contains(left);
        var rightIsJob = JpSingleKanjiJobs.Contains(right) || JpSingleKatakanaJobs.Contains(right);
        if (!leftIsJob || !rightIsJob)
            return false;

        // Avoid matching ordinary color pairs like 白黒 / 赤青 / 青白 / 赤黒 outside raid context
        if (!hasRaidContext && JpColorKanjiJobs.Contains(left) && JpColorKanjiJobs.Contains(right))
            return false;

        return true;
    }

    private static bool HasJpRolePrefix(string text, int idx)
    {
        foreach (var prefix in JpRolePrefixes)
        {
            if (idx < prefix.Length)
                continue;

            var start = idx - prefix.Length;
            if (!text.AsSpan(start, prefix.Length).Equals(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            if (start == 0 || !char.IsLetterOrDigit(text[start - 1]))
                return true;
        }
        return false;
    }

    private static bool HasJpRightSuffix(string text, int rightIdx)
    {
        var slice = text.AsSpan(rightIdx);
        foreach (var suffix in JpJobRightSuffixes)
        {
            if (slice.StartsWith(suffix, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static (int Start, int Length)? FindUnconsumedTerm(string text, string term, string matchMode, bool[] consumed)
    {
        if (string.IsNullOrEmpty(term))
            return null;

        var start = 0;
        while (start <= text.Length - term.Length)
        {
            var idx = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return null;

            if (!AnyConsumed(consumed, idx, term.Length) && MatchesBoundary(text, idx, term.Length, matchMode))
                return (idx, term.Length);

            start = idx + 1;
        }

        return null;
    }

    private static (int Start, int Length)? FindUnconsumedWordBoundary(string lowerText, string lowerAlias, bool[] consumed)
    {
        if (string.IsNullOrEmpty(lowerAlias))
            return null;

        var start = 0;
        while (start <= lowerText.Length - lowerAlias.Length)
        {
            var idx = lowerText.IndexOf(lowerAlias, start, StringComparison.Ordinal);
            if (idx < 0)
                return null;

            if (!AnyConsumed(consumed, idx, lowerAlias.Length))
            {
                var leftOk = idx == 0 || !char.IsLetterOrDigit(lowerText[idx - 1]);
                var rightIdx = idx + lowerAlias.Length;
                var rightOk = rightIdx >= lowerText.Length || !char.IsLetterOrDigit(lowerText[rightIdx]);
                if (leftOk && rightOk)
                    return (idx, lowerAlias.Length);
            }

            start = idx + 1;
        }

        return null;
    }

    private static bool MatchesTerm(string text, string term, string matchMode)
    {
        if (string.IsNullOrEmpty(term))
            return false;

        var start = 0;
        while (start <= text.Length - term.Length)
        {
            var idx = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            if (MatchesBoundary(text, idx, term.Length, matchMode))
                return true;

            start = idx + 1;
        }

        return false;
    }

    private static bool MatchesBoundary(string text, int idx, int length, string matchMode)
    {
        if (matchMode == "standalone")
        {
            var leftOk = idx == 0 || IsBoundaryChar(text[idx - 1]);
            var rightIdx = idx + length;
            var rightOk = rightIdx >= text.Length || IsBoundaryChar(text[rightIdx]);
            return leftOk && rightOk;
        }

        if (matchMode == "katakana")
        {
            var leftOk = idx == 0 || !IsKatakanaLetter(text[idx - 1]);
            var rightIdx = idx + length;
            var rightOk = rightIdx >= text.Length || !IsKatakanaLetter(text[rightIdx]);
            return leftOk && rightOk;
        }

        return true;
    }

    private static bool IsBoundaryChar(char ch)
    {
        if (char.IsWhiteSpace(ch) || char.IsDigit(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch))
            return true;

        return ch is '、' or '。' or '！' or '？' or '「' or '」' or '『' or '』'
            or '（' or '）' or '【' or '】' or '・' or '／' or '：' or '；' or '〜' or '～' or '　';
    }

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(MT|ST|H[12]|D[1-4]|T[12]|PT|PF|DPS|AOE|AoE|aoe|LB[123]?|CD|IL|ilvl|P[1-6]|M\d{1,2}S|P\d{1,2}S|E\d{1,2}S|EX|TB|KB|W2W|w2w|FF14|FFXIV|ff14|ffxiv|[1-8]=[1-7])(?![A-Za-z0-9])|[1-4][層层]")]
    private static partial Regex RaidSignalRegex();
}
