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

public sealed partial class TranslationService : IDisposable
{
    private static readonly (string Term, string Meaning)[] FfxivGlossaryTerms =
    [
        ("よろしくお願いします", "Nice to meet you / Let's have a good run"),
        ("よろしく", "Nice to meet you / Let's have a good run"),
        ("お疲れ様", "Good work / Thanks for the run"),
        ("おつ", "Good work / Thanks for the run"),
        ("散開", "spread"),
        ("頭割り", "stack"),
        ("視線", "gaze / look away"),
        ("誘導", "bait"),
        ("軽減", "mitigation"),
        ("蘇生", "raise"),
        ("ワイプ", "wipe"),
        ("リトライ", "retry"),
        ("募集", "PF"),
        ("周回", "farm"),
        ("初見", "first-timer"),
        ("ムービー", "cutscene"),
    ];

    private static string BuildMatchingGlossaryHint(string text)
    {
        List<string>? matched = null;
        foreach (var (term, meaning) in FfxivGlossaryTerms)
        {
            if (text.Contains(term, StringComparison.Ordinal))
            {
                matched ??= [];
                matched.Add($"{term}={meaning}");
            }
        }
        return matched is { Count: > 0 }
            ? "Glossary: " + string.Join("; ", matched) + "."
            : string.Empty;
    }

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly IPluginLog log;
    private readonly HttpClient http;
    private readonly SemaphoreSlim gate;
    private readonly ConcurrentDictionary<string, string> cache = new(StringComparer.Ordinal);
    private readonly object jobsLock = new();
    private readonly List<(long Id, string Label, DateTime StartedAt)> activeJobs = [];
    private long nextJobId;

    public int CacheCount => cache.Count;
    public int ActiveJobCount { get { lock (jobsLock) return activeJobs.Count; } }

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

    public TranslationService(Configuration config, LocalServerManager localServer, IPluginLog log)
    {
        this.config = config;
        this.localServer = localServer;
        this.log = log;
        http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        gate = new SemaphoreSlim(Math.Clamp(config.MaxConcurrentRequests, 1, 8));
    }

    public void ClearCache() => cache.Clear();

    public async Task<TranslationResult> TranslateAsync(string sourceText, string? jobLabel = null, CancellationToken ct = default)
    {
        var trimmed = sourceText.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return new TranslationResult(string.Empty, 0, false);

        var cacheKey = $"{config.TargetLanguage}|{trimmed}";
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
                else
                {
                    return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Local server is not running.");
                }
            }

            if (config.BackendMode == BackendMode.ApiKey && string.IsNullOrWhiteSpace(apiKey))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "API key is empty.");

            var endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
            var messages = BuildMessages(trimmed, isHyMt);

            var payload = new
            {
                model,
                messages,
                temperature = 0.2,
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

    private object[] BuildMessages(string text, bool isHyMt)
    {
        var target = string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage.Trim();

        if (!string.IsNullOrWhiteSpace(config.CustomPrompt))
        {
            var custom = config.CustomPrompt.Replace("{target}", target);
            return
            [
                new { role = "system", content = custom },
                new { role = "user", content = text },
            ];
        }

        var glossaryHint = config.IncludeFfxivGlossary ? BuildMatchingGlossaryHint(text) : string.Empty;

        if (isHyMt)
        {
            // HY-MT1.5 performs best with its direct translation prompt format.
            // Only include glossary hints when matching JP terms actually appear in the text.
            var userPrompt = !string.IsNullOrEmpty(glossaryHint)
                ? $"{glossaryHint}\n\nTranslate the following segment into {target}, without additional explanation.\n\n{text}"
                : $"Translate the following segment into {target}, without additional explanation.\n\n{text}";

            return [new { role = "user", content = userPrompt }];
        }

        var sys = $"You are a concise Final Fantasy XIV chat translator. Auto-detect the language of the message. " +
                  $"If the message is already in {target}, reply with ONLY the exact token [SAME]. " +
                  $"Otherwise, translate it into natural {target} and output ONLY the translation—no notes, quotes, or explanations.";
        if (!string.IsNullOrEmpty(glossaryHint))
            sys += " " + glossaryHint;

        return
        [
            new { role = "system", content = sys },
            new { role = "user", content = text },
        ];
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
