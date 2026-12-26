using System.Diagnostics;
using System.Text.Json;
using Babel.Models;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed class GlossaryManager
{
    private const int MaxHintsPerMessage = 12;

    private readonly Configuration config;
    private readonly IPluginLog log;
    private readonly string builtInDir;
    private readonly string userDir;
    private readonly object syncLock = new();

    private List<LoadedGlossary> glossaries = [];
    private List<(string GlossaryId, string Language, GlossaryEntry Entry, bool Standalone)> forwardIndex = [];
    private List<(string GlossaryId, string Language, string Alias, string Term)> reverseIndex = [];

    public int Revision { get; private set; } = 1;
    public string UserGlossariesDirectory => userDir;
    public string LastStatus { get; private set; } = string.Empty;

    public IReadOnlyList<LoadedGlossary> Glossaries
    {
        get { lock (syncLock) return [.. glossaries]; }
    }

    public GlossaryManager(Configuration config, IPluginLog log, string pluginConfigDirectory)
    {
        this.config = config;
        this.log = log;

        var assemblyDir = Path.GetDirectoryName(typeof(GlossaryManager).Assembly.Location) ?? AppContext.BaseDirectory;
        builtInDir = Path.Combine(assemblyDir, "glossaries");
        userDir = Path.Combine(pluginConfigDirectory, "glossaries");

        Directory.CreateDirectory(userDir);
        Reload();
    }

    public void Reload()
    {
        var loaded = new List<LoadedGlossary>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        LoadFromDirectory(builtInDir, isBuiltIn: true, loaded, seenIds);
        LoadFromDirectory(userDir, isBuiltIn: false, loaded, seenIds);

        var fwd = new List<(string, string, GlossaryEntry, bool)>();
        var rev = new List<(string, string, string, string)>();

        foreach (var g in loaded)
        {
            foreach (var entry in g.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Term) || string.IsNullOrWhiteSpace(entry.Meaning))
                    continue;

                var term = entry.Term.Trim();
                var standalone = entry.Match?.Equals("standalone", StringComparison.OrdinalIgnoreCase) == true
                    || (string.IsNullOrEmpty(entry.Match) && term.Length <= 1);

                fwd.Add((g.Id, g.Language, entry, standalone));

                if (entry.EnAliases is { Length: > 0 })
                {
                    foreach (var rawAlias in entry.EnAliases)
                    {
                        var alias = rawAlias.Trim();
                        if (!string.IsNullOrEmpty(alias))
                            rev.Add((g.Id, g.Language, alias, term));
                    }
                }
            }
        }

        // Longest term/alias first so specific phrases (e.g. 基本散開) beat shorter substrings (e.g. 散開)
        fwd.Sort((a, b) => b.Item3.Term.Length.CompareTo(a.Item3.Term.Length));
        rev.Sort((a, b) => b.Item3.Length.CompareTo(a.Item3.Length));

        lock (syncLock)
        {
            glossaries = loaded;
            forwardIndex = fwd;
            reverseIndex = rev;
            Revision++;
        }

        var totalTerms = loaded.Sum(g => g.Entries.Count);
        LastStatus = $"Loaded {loaded.Count} glossaries ({totalTerms} terms)";
        log.Debug($"Babel glossaries reloaded: {loaded.Count} files, {totalTerms} terms.");
    }

    public void BumpRevision()
    {
        lock (syncLock)
            Revision++;
    }

    public bool IsGlossaryEnabled(string glossaryId)
        => !config.DisabledGlossaryIds.Contains(glossaryId);

    public string BuildHint(string sourceText, string targetLanguage)
    {
        if (!config.IncludeFfxivGlossary || string.IsNullOrWhiteSpace(sourceText))
            return string.Empty;

        var targetCode = TranslationOptions.NormalizeTargetCode(targetLanguage);

        List<(string GlossaryId, string Language, GlossaryEntry Entry, bool Standalone)> fwdSnap;
        List<(string GlossaryId, string Language, string Alias, string Term)> revSnap;
        lock (syncLock)
        {
            fwdSnap = forwardIndex;
            revSnap = reverseIndex;
        }

        var hints = new List<string>();
        var seenTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Reverse mode: translating English/Latin text INTO JP or CN
        if (targetCode is "ja" or "zh-hans" or "zh-hant")
        {
            var langPrefix = targetCode == "ja" ? "ja" : "zh";
            var seenAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var lower = sourceText.ToLowerInvariant();

            foreach (var (glossaryId, language, alias, term) in revSnap)
            {
                if (hints.Count >= MaxHintsPerMessage)
                    break;
                if (config.DisabledGlossaryIds.Contains(glossaryId))
                    continue;
                if (!language.StartsWith(langPrefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (seenAliases.Contains(alias))
                    continue;

                // Match Simplified vs Traditional script when translating into Chinese
                if (targetCode == "zh-hant" && LanguageDetector.HasSimplifiedChars(term))
                    continue;
                if (targetCode == "zh-hans" && LanguageDetector.HasTraditionalChars(term))
                    continue;

                if (MatchesWordBoundary(lower, alias.ToLowerInvariant()))
                {
                    seenAliases.Add(alias);
                    hints.Add($"{alias}={term}");
                }
            }

            // Still run forward matching below only if the message itself also contains CJK glossary terms
            if (hints.Count >= MaxHintsPerMessage)
                return "Glossary: " + string.Join("; ", hints) + ".";
        }

        // Forward mode: source message contains glossary terms (JP / CN / Custom)
        foreach (var (glossaryId, language, entry, standalone) in fwdSnap)
        {
            if (hints.Count >= MaxHintsPerMessage)
                break;
            if (config.DisabledGlossaryIds.Contains(glossaryId))
                continue;

            // Avoid injecting redundant same-language hints when source glossary already matches target language
            if (targetCode == "ja" && language.Equals("ja", StringComparison.OrdinalIgnoreCase))
                continue;
            if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                continue;

            var term = entry.Term.Trim();
            if (seenTerms.Contains(term))
                continue;

            if (MatchesTerm(sourceText, term, standalone))
            {
                seenTerms.Add(term);
                hints.Add($"{term}={entry.Meaning}");
            }
        }

        return hints.Count > 0
            ? "Glossary: " + string.Join("; ", hints) + "."
            : string.Empty;
    }

    public bool ContainsKnownTermForLanguage(string text, string langPrefix)
    {
        List<(string GlossaryId, string Language, GlossaryEntry Entry, bool Standalone)> snap;
        lock (syncLock)
            snap = forwardIndex;

        foreach (var (glossaryId, language, entry, standalone) in snap)
        {
            if (!language.StartsWith(langPrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (config.DisabledGlossaryIds.Contains(glossaryId))
                continue;
            if (MatchesTerm(text, entry.Term.Trim(), standalone))
                return true;
        }

        return false;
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

    public void CreateSampleCustomGlossary()
    {
        var path = Path.Combine(userDir, "custom-example.json");
        if (!File.Exists(path))
        {
            var sample = new GlossaryFile
            {
                Id = "custom-example",
                Name = "Custom Terms",
                Language = "custom",
                Description = "Add your static, FC, or raid-tier terms here.",
                Entries =
                [
                    new GlossaryEntry
                    {
                        Term = "犬丸",
                        Meaning = "Inumaru strat",
                        Category = "strat",
                    },
                    new GlossaryEntry
                    {
                        Term = "早ファイガ",
                        Meaning = "early fire",
                        Category = "mechanic",
                    },
                ],
            };

            var json = JsonSerializer.Serialize(sample, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
            Reload();
        }

        OpenUserFolder();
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

    private void LoadFromDirectory(string dir, bool isBuiltIn, List<LoadedGlossary> loaded, HashSet<string> seenIds)
    {
        if (!Directory.Exists(dir))
            return;

        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var json = File.ReadAllText(file);
                var parsed = JsonSerializer.Deserialize<GlossaryFile>(json);
                if (parsed == null || parsed.Entries.Count == 0)
                    continue;

                var id = string.IsNullOrWhiteSpace(parsed.Id)
                    ? Path.GetFileNameWithoutExtension(file).ToLowerInvariant()
                    : parsed.Id.Trim();

                // Allow user files with the same ID to override built-in ones cleanly
                if (!seenIds.Add(id))
                {
                    if (!isBuiltIn)
                    {
                        loaded.RemoveAll(g => g.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                    }
                    else
                    {
                        continue;
                    }
                }

                loaded.Add(new LoadedGlossary(
                    id,
                    string.IsNullOrWhiteSpace(parsed.Name) ? id : parsed.Name.Trim(),
                    string.IsNullOrWhiteSpace(parsed.Language) ? "custom" : parsed.Language.Trim().ToLowerInvariant(),
                    parsed.Description?.Trim() ?? string.Empty,
                    isBuiltIn,
                    file,
                    parsed.Entries));
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Skipping invalid glossary file: {file}");
            }
        }
    }

    private static bool MatchesTerm(string text, string term, bool standalone)
    {
        if (string.IsNullOrEmpty(term))
            return false;

        var start = 0;
        while (start <= text.Length - term.Length)
        {
            var idx = text.IndexOf(term, start, StringComparison.Ordinal);
            if (idx < 0)
                return false;

            if (!standalone)
                return true;

            var leftOk = idx == 0 || IsBoundaryChar(text[idx - 1]);
            var rightIdx = idx + term.Length;
            var rightOk = rightIdx >= text.Length || IsBoundaryChar(text[rightIdx]);
            if (leftOk && rightOk)
                return true;

            start = idx + 1;
        }

        return false;
    }

    private static bool MatchesWordBoundary(string lowerText, string lowerAlias)
    {
        var start = 0;
        while (start <= lowerText.Length - lowerAlias.Length)
        {
            var idx = lowerText.IndexOf(lowerAlias, start, StringComparison.Ordinal);
            if (idx < 0)
                return false;

            var leftOk = idx == 0 || !char.IsLetterOrDigit(lowerText[idx - 1]);
            var rightIdx = idx + lowerAlias.Length;
            var rightOk = rightIdx >= lowerText.Length || !char.IsLetterOrDigit(lowerText[rightIdx]);
            if (leftOk && rightOk)
                return true;

            start = idx + 1;
        }

        return false;
    }

    private static bool IsBoundaryChar(char ch)
    {
        if (char.IsWhiteSpace(ch) || char.IsDigit(ch) || char.IsPunctuation(ch) || char.IsSymbol(ch))
            return true;

        return ch is '、' or '。' or '！' or '？' or '「' or '」' or '『' or '』'
            or '（' or '）' or '【' or '】' or '・' or '／' or '：' or '；' or '〜' or '～' or '　';
    }
}
