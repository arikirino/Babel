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
            object payload = isHyMt
                ? new
                {
                    model,
                    messages,
                    temperature = config.Tone switch
                    {
                        TranslationTone.Casual or TranslationTone.Friendly => 0.45,
                        TranslationTone.Literal => 0.25,
                        _ => 0.35,
                    },
                    top_p = 0.6,
                    top_k = 20,
                    repeat_penalty = 1.05,
                    max_tokens = 256,
                    stream = false,
                }
                : new
                {
                    model,
                    messages,
                    temperature = config.Tone switch
                    {
                        TranslationTone.Casual or TranslationTone.Friendly => 0.2,
                        TranslationTone.Literal => 0.1,
                        _ => 0.15,
                    },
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

            var targetCode = TranslationOptions.NormalizeTargetCode(target);
            if (!string.Equals(translated, "[SAME]", StringComparison.OrdinalIgnoreCase))
            {
                if (targetCode == "zh-hant")
                    translated = ChineseScriptConverter.ToTraditional(translated);
                else if (targetCode == "zh-hans")
                    translated = ChineseScriptConverter.ToSimplified(translated);
            }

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

        var glossaryPairs = config.IncludeFfxivGlossary ? glossary.FindMatches(text, target) : [];
        var targetCode = TranslationOptions.NormalizeTargetCode(target);
        var styleHint = BuildStyleHint(config.Tone, targetCode);

        if (isHyMt)
            return BuildHyMtMessages(text, target, targetCode, glossaryPairs);

        var sameRule = allowSameToken
            ? $"If the message is already in {target}, reply with ONLY the exact token [SAME]. Otherwise, translate"
            : "Translate";

        var sys = $"You translate Final Fantasy XIV player chat into {target}. " +
                  $"{sameRule} it and output ONLY the translation, with no quotes, notes, or explanations. " +
                  styleHint;

        if (glossaryPairs.Count > 0)
            sys += " Glossary: " + string.Join("; ", glossaryPairs.Select(p => $"{p.Source}={p.Target}")) + ".";

        return
        [
            new { role = "system", content = sys },
            new { role = "user", content = text },
        ];
    }

    private object[] BuildHyMtMessages(
        string text,
        string target,
        string targetCode,
        IReadOnlyList<(string Source, string Target)> glossaryPairs)
    {
        var sb = new StringBuilder();
        var isChineseTarget = targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        if (isChineseTarget)
        {
            var isTrad = targetCode == "zh-hant";

            if (glossaryPairs.Count > 0)
            {
                sb.AppendLine(isTrad ? "參考下面的翻譯：" : "参考下面的翻译：");
                foreach (var (src, dst) in glossaryPairs)
                    sb.AppendLine(isTrad ? $"{src} 翻譯成 {dst}" : $"{src} 翻译成 {dst}");
            }

            var zhCue = isTrad
                ? config.Tone switch
                {
                    TranslationTone.Casual => "使用自然口語化的遊戲聊天風格。",
                    TranslationTone.Friendly => "使用友好輕鬆的語氣。",
                    TranslationTone.Polite => "使用禮貌得體的語氣。",
                    TranslationTone.Raid => "使用簡短的副本報點用語。",
                    _ => string.Empty,
                }
                : config.Tone switch
                {
                    TranslationTone.Casual => "使用自然口语化的游戏聊天风格。",
                    TranslationTone.Friendly => "使用友好轻松的语气。",
                    TranslationTone.Polite => "使用礼貌得体的语气。",
                    TranslationTone.Raid => "使用简短的副本报点用语。",
                    _ => string.Empty,
                };

            sb.Append(isTrad
                ? "將以下文本翻譯為繁體中文，注意只需要輸出翻譯後的結果，不要額外解釋。"
                : "将以下文本翻译为简体中文，注意只需要输出翻译后的结果，不要额外解释。");
            if (!string.IsNullOrEmpty(zhCue))
                sb.Append(zhCue);
            sb.Append("\n\n");
            sb.Append(text);
        }
        else
        {
            if (glossaryPairs.Count > 0)
            {
                sb.AppendLine("Refer to the following glossary:");
                foreach (var (src, dst) in glossaryPairs)
                    sb.AppendLine($"{src} -> {dst}");
                sb.AppendLine();
            }

            sb.Append($"Translate the following segment into {target}, without additional explanation.");
            var cue = BuildHyMtStyleCue(config.Tone, targetCode);
            if (!string.IsNullOrEmpty(cue))
                sb.Append('\n').Append(cue);
            sb.Append("\n\n");
            sb.Append(text);
        }

        return [new { role = "user", content = sb.ToString() }];
    }

    private static string BuildHyMtStyleCue(TranslationTone tone, string targetCode)
    {
        if (targetCode == "ja")
        {
            return tone switch
            {
                TranslationTone.Casual => "Stay strictly faithful to the original meaning; use natural casual Japanese (plain form, avoid stiff textbook phrasing).",
                TranslationTone.Friendly => "Stay strictly faithful to the original meaning; sound warm and natural rather than clinical or robotic, without adding extra words.",
                TranslationTone.Polite => "Stay strictly faithful to the original meaning; use natural polite です/ます Japanese.",
                TranslationTone.Raid => "Stay strictly faithful to the original meaning; use concise FFXIV Japanese raid phrasing.",
                _ => string.Empty,
            };
        }

        return tone switch
        {
            TranslationTone.Casual => "Stay strictly faithful to the original meaning; use relaxed everyday chat phrasing without adding or changing details.",
            TranslationTone.Friendly => "Stay strictly faithful to the original meaning; sound natural and warm rather than clinical or robotic, without adding extra words.",
            TranslationTone.Polite => "Stay strictly faithful to the original meaning; use polite, natural phrasing.",
            TranslationTone.Raid => "Stay strictly faithful to the original meaning; use concise MMO raid callout terms.",
            _ => string.Empty,
        };
    }

    private static string BuildStyleHint(TranslationTone tone, string targetCode)
    {
        const string fidelity = "Stay very close to the original meaning (~95% faithful): do not invent details, add extra greetings, or rewrite proper nouns. ";

        if (targetCode == "ja")
        {
            return fidelity + tone switch
            {
                TranslationTone.Casual => "Style: casual spoken Japanese chat (plain form, avoid stiff 私は/人々は or textbook wording).",
                TranslationTone.Friendly => "Style: natural, warm Japanese that does not sound clinical or robotic (keep it close to the original).",
                TranslationTone.Polite => "Style: clean polite Japanese (です/ます).",
                TranslationTone.Raid => "Style: concise JP FFXIV raid callout phrasing.",
                TranslationTone.Literal => "Style: direct, literal translation.",
                _ => "Style: casual spoken Japanese chat.",
            };
        }

        if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            var isTrad = targetCode == "zh-hant";
            var script = isTrad ? "Traditional Chinese" : "Simplified Chinese";
            var scriptRule = isTrad
                ? "Always output Traditional Chinese characters (繁體中文), never Simplified Chinese. "
                : "Always output Simplified Chinese characters (简体中文). ";
            return fidelity + scriptRule + tone switch
            {
                TranslationTone.Casual => $"Style: natural casual {script} chat.",
                TranslationTone.Friendly => $"Style: natural, warm {script} that does not sound clinical or robotic.",
                TranslationTone.Polite => $"Style: polite, natural {script}.",
                TranslationTone.Raid => $"Style: concise FFXIV raid callout {script}.",
                TranslationTone.Literal => $"Style: direct, literal {script} translation.",
                _ => $"Style: natural casual {script} chat.",
            };
        }

        return fidelity + tone switch
        {
            TranslationTone.Casual => "Style: relaxed everyday chat phrasing (natural contractions, not stiff or textbook).",
            TranslationTone.Friendly => "Style: natural and warm rather than clinical or robotic, while staying very close to the original wording.",
            TranslationTone.Polite => "Style: polite and natural phrasing.",
            TranslationTone.Raid => "Style: concise MMO raid callout shorthand (e.g. tb, mit, kb, spread, stack).",
            TranslationTone.Literal => "Style: direct, literal translation.",
            _ => "Style: relaxed everyday chat phrasing.",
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
