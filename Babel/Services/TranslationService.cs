using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Babel.Models;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed record TranslationResult(string Text, long LatencyMs, bool FromCache, string? Error = null);

public sealed record OutgoingHistoryItem(
    DateTime Timestamp,
    string SourceText,
    string TranslatedText,
    string TargetLanguage,
    TranslationTone Tone);

public sealed partial class TranslationService : IDisposable
{
    private const int MaxOutgoingHistory = 10;

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly GlossaryManager glossary;
    private readonly IPluginLog log;
    private readonly HttpClient http;
    private readonly SemaphoreSlim gate;
    private readonly ConcurrentDictionary<string, string> cache = new(StringComparer.Ordinal);
    private readonly object jobsLock = new();
    private readonly List<(long Id, string Label, DateTime StartedAt)> activeJobs = [];
    private readonly object historyLock = new();
    private readonly List<OutgoingHistoryItem> outgoingHistory = [];
    private long nextJobId;

    public int CacheCount => cache.Count;
    public int ActiveJobCount { get { lock (jobsLock) return activeJobs.Count; } }

    public IReadOnlyList<OutgoingHistoryItem> OutgoingHistory
    {
        get { lock (historyLock) return [.. outgoingHistory]; }
    }

    public (int Count, string CurrentLabel, double ElapsedSec) GetCurrentJobInfo()
    {
        lock (jobsLock)
        {
            if (activeJobs.Count == 0)
                return (0, string.Empty, 0);
            var first = activeJobs[0];
            return (activeJobs.Count, first.Label, (DateTime.UtcNow - first.StartedAt).TotalSeconds);
        }
    }

    public TranslationService(Configuration config, LocalServerManager localServer, GlossaryManager glossary, IPluginLog log)
    {
        this.config = config;
        this.localServer = localServer;
        this.glossary = glossary;
        this.log = log;
        http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        gate = new SemaphoreSlim(Math.Clamp(config.MaxConcurrentRequests, 1, 8));
    }

    public void ClearCache() => cache.Clear();

    public void RecordOutgoing(string sourceText, string translatedText, string targetLanguage)
    {
        if (string.IsNullOrWhiteSpace(sourceText) || string.IsNullOrWhiteSpace(translatedText))
            return;

        lock (historyLock)
        {
            outgoingHistory.RemoveAll(h =>
                string.Equals(h.SourceText, sourceText, StringComparison.Ordinal)
                && string.Equals(h.TargetLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase));

            outgoingHistory.Insert(0, new OutgoingHistoryItem(DateTime.Now, sourceText, translatedText, targetLanguage, config.Tone));
            if (outgoingHistory.Count > MaxOutgoingHistory)
                outgoingHistory.RemoveRange(MaxOutgoingHistory, outgoingHistory.Count - MaxOutgoingHistory);
        }
    }

    public void ClearOutgoingHistory()
    {
        lock (historyLock)
            outgoingHistory.Clear();
    }

    public async Task<TranslationResult> TranslateAsync(
        string sourceText,
        string? jobLabel = null,
        string? overrideTargetLanguage = null,
        bool allowSameToken = true,
        CancellationToken ct = default)
    {
        var trimmed = sourceText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new TranslationResult(string.Empty, 0, false);

        var target = string.IsNullOrWhiteSpace(overrideTargetLanguage)
            ? (string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage.Trim())
            : overrideTargetLanguage.Trim();

        var cacheKey = $"{target}|{(int)config.Tone}|{glossary.Revision}|{allowSameToken}|{trimmed}";
        if (config.EnablePhraseCache && cache.TryGetValue(cacheKey, out var cached))
            return new TranslationResult(cached, 0, true);

        var jobId = Interlocked.Increment(ref nextJobId);
        var displayLabel = string.IsNullOrWhiteSpace(jobLabel)
            ? Truncate(trimmed, 36)
            : jobLabel;

        lock (jobsLock)
            activeJobs.Add((jobId, displayLabel, DateTime.UtcNow));

        await gate.WaitAsync(ct);
        var sw = Stopwatch.StartNew();
        try
        {
            var (baseUrl, model, apiKey, isHyMt) = ResolveEndpoint();
            if (string.IsNullOrWhiteSpace(baseUrl))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Endpoint URL is not configured.");

            if (config.BackendMode == BackendMode.ManagedLocal && localServer.State != LocalServerState.Running)
            {
                if (config.AutoStartLocalServer && localServer.HasRuntime && localServer.HasActiveModel())
                {
                    var started = await localServer.StartAsync();
                    if (!started)
                        return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, localServer.StatusMessage);
                }
                else if (!localServer.HasRuntime || !localServer.HasActiveModel())
                {
                    return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Local AI needs setup first (open Settings > Model).");
                }
                else
                {
                    return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Local AI is stopped.");
                }
            }

            if (config.BackendMode == BackendMode.ApiKey && string.IsNullOrWhiteSpace(apiKey))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "API key is empty.");

            var endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
            var messages = BuildMessages(trimmed, target, isHyMt, allowSameToken);
            var temperature = config.Tone is TranslationTone.Casual or TranslationTone.Friendly ? 0.25 : 0.15;

            var payload = new
            {
                model,
                messages,
                temperature,
                max_tokens = 256,
                stream = false,
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };

            if (!string.IsNullOrWhiteSpace(apiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (!resp.IsSuccessStatusCode)
            {
                var err = $"HTTP {(int)resp.StatusCode}: {Truncate(body, 140)}";
                log.Warning($"Translation request failed: {err}");
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, err);
            }

            var translated = ExtractContent(body);
            if (string.IsNullOrWhiteSpace(translated))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Model returned empty text.");

            if (config.EnablePhraseCache)
            {
                if (cache.Count >= 500)
                    cache.Clear();
                cache[cacheKey] = translated;
            }

            return new TranslationResult(translated, sw.ElapsedMilliseconds, false);
        }
        catch (OperationCanceledException)
        {
            return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Cancelled");
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Translation failed.");
            return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, ex.Message);
        }
        finally
        {
            sw.Stop();
            gate.Release();
            lock (jobsLock)
                activeJobs.RemoveAll(j => j.Id == jobId);
        }
    }

    private (string BaseUrl, string Model, string ApiKey, bool IsHyMt) ResolveEndpoint()
    {
        return config.BackendMode switch
        {
            BackendMode.ManagedLocal => (
                localServer.GetBaseUrl(),
                "local-model",
                string.Empty,
                string.IsNullOrWhiteSpace(config.CustomGgufPath) && ModelPresets.GetLocalPreset(config.SelectedLocalPresetId).IsHyMt),
            BackendMode.ExternalLocal => (
                config.ExternalBaseUrl,
                config.ExternalModel,
                string.Empty,
                config.ExternalModel.Contains("hy-mt", StringComparison.OrdinalIgnoreCase)),
            BackendMode.ApiKey => (
                config.ApiBaseUrl,
                config.ApiModel,
                config.ApiKey,
                false),
            _ => (string.Empty, string.Empty, string.Empty, false),
        };
    }

    private object[] BuildMessages(string text, string target, bool isHyMt, bool allowSameToken)
    {
        var toneLabel = TranslationOptions.GetTone(config.Tone).Label;

        if (!string.IsNullOrWhiteSpace(config.CustomPrompt))
        {
            var custom = config.CustomPrompt
                .Replace("{target}", target)
                .Replace("{tone}", toneLabel);
            return
            [
                new { role = "system", content = custom },
                new { role = "user", content = text },
            ];
        }

        var glossaryHint = config.IncludeFfxivGlossary ? glossary.BuildHint(text, target) : string.Empty;
        var targetCode = TranslationOptions.NormalizeTargetCode(target);
        var styleHint = BuildStyleHint(config.Tone, targetCode);

        if (isHyMt)
        {
            // Keep HY-MT1.5 prompt tight and close to its trained template, with matching glossary + tone line
            var parts = new List<string>(3);
            if (!string.IsNullOrEmpty(glossaryHint))
                parts.Add(glossaryHint);
            parts.Add($"Translate the following segment into {target}, without additional explanation. {styleHint}");
            parts.Add(text);

            return [new { role = "user", content = string.Join("\n\n", parts) }];
        }

        var sameRule = allowSameToken
            ? $"If the message is already in {target}, reply with ONLY the exact token [SAME]. Otherwise, translate"
            : "Translate";

        var sys = $"You translate Final Fantasy XIV player chat into {target}. " +
                  $"{sameRule} it and output ONLY the translation, with no quotes, notes, or explanations. " +
                  styleHint;

        if (!string.IsNullOrEmpty(glossaryHint))
            sys += " " + glossaryHint;

        return
        [
            new { role = "system", content = sys },
            new { role = "user", content = text },
        ];
    }

    private static string BuildStyleHint(TranslationTone tone, string targetCode)
    {
        if (targetCode == "ja")
        {
            return tone switch
            {
                TranslationTone.Casual => "Style: natural, relaxed FFXIV in-game Japanese chat (friendly casual tone, not stiff or textbook; use common game phrasing).",
                TranslationTone.Friendly => "Style: warm, friendly FFXIV chat Japanese (soft よろしくです/〜ね vibe, approachable, never stiff).",
                TranslationTone.Polite => "Style: polite, respectful Japanese (clean です/ます form appropriate for JP party finder and tells).",
                TranslationTone.Raid => "Style: concise JP raid callout shorthand (short, direct, natural macro/chat wording).",
                TranslationTone.Literal => "Style: direct, faithful translation without adding extra slang.",
                _ => "Style: natural, relaxed FFXIV in-game Japanese chat.",
            };
        }

        if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            var script = targetCode == "zh-hant" ? "Traditional Chinese" : "Simplified Chinese";
            return tone switch
            {
                TranslationTone.Casual => $"Style: natural, casual FFXIV gamer {script} chat (everyday wording, relaxed, never stiff or textbook).",
                TranslationTone.Friendly => $"Style: warm, friendly FFXIV {script} chat.",
                TranslationTone.Polite => $"Style: polite, courteous {script}.",
                TranslationTone.Raid => $"Style: concise FFXIV raid callout {script} shorthand.",
                TranslationTone.Literal => $"Style: direct, faithful {script} translation without adding extra slang.",
                _ => $"Style: natural, casual FFXIV gamer {script} chat.",
            };
        }

        return tone switch
        {
            TranslationTone.Casual => "Style: natural, casual in-game MMO chat. Use contractions, relaxed phrasing, and everyday gamer tone (keep jokes/laughter natural like 'lol'). Never sound formal, stiff, or textbook.",
            TranslationTone.Friendly => "Style: warm, friendly, approachable in-game chat (polite without sounding stiff or corporate).",
            TranslationTone.Polite => "Style: courteous, polite phrasing while staying natural.",
            TranslationTone.Raid => "Style: ultra-concise raid callout shorthand (e.g. tb, mit, kb, spread, stack, invuln, swap, pf), no fluff.",
            TranslationTone.Literal => "Style: direct, faithful translation keeping original wording and structure closely without adding slang.",
            _ => "Style: natural, casual in-game MMO chat.",
        };
    }

    private static string ExtractContent(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            return string.Empty;

        var content = choices[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        // Strip <think>...</think> if a reasoning model emits it
        content = ThinkTagRegex().Replace(content, string.Empty).Trim();
        // Flatten multiline chat outputs cleanly
        content = content.Replace("\r\n", " ").Replace("\n", " ").Trim();
        return content;
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "...";

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkTagRegex();

    public void Dispose()
    {
        http.Dispose();
        gate.Dispose();
    }
}
