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

public sealed record ContextMessage(string Sender, string Text);

public sealed record OutgoingHistoryItem(
    DateTime Timestamp,
    string SourceText,
    string TranslatedText,
    string TargetLanguage,
    TranslationTone Tone);

public sealed partial class TranslationService : IDisposable
{
    private const int MaxOutgoingHistory = 10;

    private sealed record ChatMessage(string role, string content);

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

    public bool IsActiveModelHyMt()
    {
        var (_, _, _, isHyMt) = ResolveEndpoint();
        return isHyMt;
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(CancellationToken ct = default)
    {
        var res = await TranslateAsync("こんにちは！", "Connection test", overrideTargetLanguage: "English", allowSameToken: false, ct: ct);
        if (!string.IsNullOrEmpty(res.Error))
            return (false, res.Error);
        return (true, $"Connected! ({res.LatencyMs} ms)  \"こんにちは！\" → \"{res.Text}\"");
    }

    public async Task<TranslationResult> TranslateAsync(
        string sourceText,
        string? jobLabel = null,
        string? overrideTargetLanguage = null,
        bool allowSameToken = true,
        bool? overrideUseGlossary = null,
        IReadOnlyList<ContextMessage>? contextMessages = null,
        bool preserveNewlines = false,
        string? dutyName = null,
        CancellationToken ct = default)
    {
        var trimmed = NormalizeInput(sourceText.Trim());
        if (string.IsNullOrEmpty(trimmed))
            return new TranslationResult(string.Empty, 0, false);

        var target = string.IsNullOrWhiteSpace(overrideTargetLanguage)
            ? (string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage.Trim())
            : overrideTargetLanguage.Trim();

        var cleanDuty = string.IsNullOrWhiteSpace(dutyName) ? string.Empty : dutyName.Trim();
        var (baseUrl, model, apiKey, isHyMt) = ResolveEndpoint();

        var useGlossary = overrideUseGlossary ?? config.IncludeFfxivGlossary;
        var effectiveContext = !isHyMt
            && config.EnableContextWindow
            && string.IsNullOrWhiteSpace(config.CustomPrompt)
            && contextMessages is { Count: > 0 }
                ? SanitizeContext(contextMessages, config.ContextWindowMessages)
                : [];

        var contextKey = effectiveContext.Count > 0 ? ComputeContextKey(effectiveContext) : string.Empty;
        var cacheKey = $"{target}|{(int)config.Tone}|{useGlossary}|{glossary.Revision}|{allowSameToken}|{preserveNewlines}|{cleanDuty}|{contextKey}|{trimmed}";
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
            if (string.IsNullOrWhiteSpace(baseUrl))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Endpoint URL isn't set. Check Settings > Model.");

            if (config.BackendMode == BackendMode.ManagedLocal)
            {
                localServer.TouchActivity();
                if (localServer.State != LocalServerState.Running)
                {
                    if ((config.AutoStartLocalServer || localServer.WasIdleStopped) && localServer.HasRuntime && localServer.HasActiveModel())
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
            }

            if (config.BackendMode == BackendMode.ApiKey && string.IsNullOrWhiteSpace(apiKey))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Add an API key in Settings > Model.");

            var endpoint = baseUrl.TrimEnd('/') + "/chat/completions";
            var targetCode = TranslationOptions.NormalizeTargetCode(target);
            var isPf = !string.IsNullOrEmpty(cleanDuty)
                || (!string.IsNullOrWhiteSpace(jobLabel) && jobLabel.StartsWith("PF:", StringComparison.Ordinal));
            var glossaryPairs = string.IsNullOrWhiteSpace(config.CustomPrompt) && useGlossary
                ? glossary.FindMatches(trimmed, target, useGlossary, forceRaidContext: !string.IsNullOrEmpty(cleanDuty), maxHints: isPf ? 18 : 12)
                : [];
            var messages = BuildMessages(trimmed, target, targetCode, glossaryPairs, isHyMt, allowSameToken, effectiveContext, preserveNewlines, cleanDuty);
            var maxTokens = preserveNewlines ? 512 : 256;

            var (translated, httpErr) = await SendCompletionAsync(endpoint, model, apiKey, isHyMt, messages, maxTokens, preserveNewlines, isPf, ct);
            if (!string.IsNullOrEmpty(httpErr))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, httpErr);

            if (string.IsNullOrWhiteSpace(translated))
                return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Model returned an empty reply. Try again.");

            translated = PostProcess(trimmed, translated, targetCode, preserveNewlines);

            // Stability guard: if context caused the model to leak/translate earlier lines,
            // retry cleanly with zero context so translations never drift or bloat.
            if (effectiveContext.Count > 0
                && !string.Equals(translated, "[SAME]", StringComparison.OrdinalIgnoreCase)
                && LooksLikeContextLeak(trimmed, translated, effectiveContext))
            {
                log.Debug($"Context leak detected for '{Truncate(trimmed, 30)}', retrying without context.");
                var bareMessages = BuildMessages(trimmed, target, targetCode, glossaryPairs, isHyMt, allowSameToken, [], preserveNewlines, cleanDuty);
                var (bareOut, bareErr) = await SendCompletionAsync(endpoint, model, apiKey, isHyMt, bareMessages, maxTokens, preserveNewlines, isPf, ct);
                if (string.IsNullOrEmpty(bareErr) && !string.IsNullOrWhiteSpace(bareOut))
                {
                    translated = PostProcess(trimmed, bareOut, targetCode, preserveNewlines);
                    messages = bareMessages;
                    effectiveContext = [];
                }
            }

            // Self-healing retry if a small local model slipped into the wrong script or leaked prompt text
            // (e.g. HY-MT outputting Chinese on a JP->EN line, Qwen leaving source CJK, or echoing instructions)
            if (string.IsNullOrWhiteSpace(config.CustomPrompt)
                && !string.Equals(translated, "[SAME]", StringComparison.OrdinalIgnoreCase)
                && (HasWrongScript(translated, targetCode) || LooksLikePromptLeak(translated)))
            {
                var baseMessagesForRetry = effectiveContext.Count > 0
                    ? BuildMessages(trimmed, target, targetCode, glossaryPairs, isHyMt, allowSameToken, [], preserveNewlines, cleanDuty)
                    : messages;
                var retryMessages = isHyMt
                    ? BuildHyMtEnglishFallbackMessages(trimmed, target, glossaryPairs, cleanDuty)
                    : BuildRetryMessages(baseMessagesForRetry, target);

                var (retried, retryErr) = await SendCompletionAsync(endpoint, model, apiKey, isHyMt, retryMessages, maxTokens, preserveNewlines, isPf, ct);
                if (string.IsNullOrEmpty(retryErr) && !string.IsNullOrWhiteSpace(retried))
                {
                    var cleanedRetry = PostProcess(trimmed, retried, targetCode, preserveNewlines);
                    if (!HasWrongScript(cleanedRetry, targetCode) && !LooksLikePromptLeak(cleanedRetry))
                    {
                        translated = cleanedRetry;
                    }
                    else if (isHyMt && (glossaryPairs.Count > 0 || !string.IsNullOrEmpty(cleanDuty)))
                    {
                        // Final clean retry without glossary/duty hints if hints pulled the model off-script
                        var bareMessages = BuildHyMtEnglishFallbackMessages(trimmed, target, [], string.Empty);
                        var (bare, bareErr) = await SendCompletionAsync(endpoint, model, apiKey, isHyMt, bareMessages, maxTokens, preserveNewlines, isPf, ct);
                        if (string.IsNullOrEmpty(bareErr) && !string.IsNullOrWhiteSpace(bare))
                            translated = PostProcess(trimmed, bare, targetCode, preserveNewlines);
                    }
                }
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
            return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, "Translation timed out. The model may still be loading. Try again.");
        }
        catch (HttpRequestException ex)
        {
            log.Warning(ex, "Translation HTTP connection failed.");
            var friendly = config.BackendMode == BackendMode.ExternalLocal
                ? "Can't connect to Ollama or LM Studio. Make sure it's running and check the address in Settings > Model."
                : config.BackendMode == BackendMode.ApiKey
                    ? "Can't reach the API server. Check your connection and Base URL in Settings > Model."
                    : "Can't reach the local AI. Try starting it in Settings > Model.";
            return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, friendly);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Translation failed.");
            return new TranslationResult(string.Empty, sw.ElapsedMilliseconds, false, ex.Message);
        }
        finally
        {
            sw.Stop();
            if (config.BackendMode == BackendMode.ManagedLocal)
                localServer.TouchActivity();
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
                string.IsNullOrWhiteSpace(config.CustomGgufPath)
                    ? ModelPresets.GetLocalPreset(config.SelectedLocalPresetId).IsHyMt
                    : Path.GetFileName(config.CustomGgufPath).Contains("hy-mt", StringComparison.OrdinalIgnoreCase)),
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

    private async Task<(string Content, string? Error)> SendCompletionAsync(
        string endpoint,
        string model,
        string apiKey,
        bool isHyMt,
        ChatMessage[] messages,
        int maxTokens,
        bool preserveNewlines,
        bool isPf,
        CancellationToken ct)
    {
        object payload = isHyMt
            ? new
            {
                model,
                messages,
                temperature = (config.Tone == TranslationTone.Literal || isPf) ? 0.1 : 0.15,
                top_p = 0.6,
                top_k = 20,
                repeat_penalty = 1.05,
                max_tokens = maxTokens,
                stream = false,
            }
            : new
            {
                model,
                messages,
                temperature = (config.Tone == TranslationTone.Literal || isPf) ? 0.1 : 0.15,
                top_p = 0.8,
                repeat_penalty = 1.05,
                max_tokens = maxTokens,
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
            var statusCode = (int)resp.StatusCode;
            var rawErr = $"HTTP {statusCode}: {Truncate(body, 140)}";
            log.Warning($"Translation request failed: {rawErr}");
            var friendly = statusCode switch
            {
                401 or 403 => "API key rejected. Check your key in Settings > Model.",
                404 => config.BackendMode == BackendMode.ExternalLocal
                    ? $"Couldn't find model '{model}' or endpoint. Make sure it's installed in Ollama or LM Studio."
                    : $"Couldn't find model '{model}' or endpoint URL. Check Settings > Model.",
                429 => "API rate limit reached. Wait a moment and try again.",
                >= 500 and < 600 => "Translation server error. Try again in a moment.",
                _ => rawErr,
            };
            return (string.Empty, friendly);
        }

        return (ExtractContent(body, preserveNewlines), null);
    }

    private ChatMessage[] BuildMessages(
        string text,
        string target,
        string targetCode,
        IReadOnlyList<(string Source, string Target)> glossaryPairs,
        bool isHyMt,
        bool allowSameToken,
        IReadOnlyList<ContextMessage> contextMessages,
        bool preserveNewlines,
        string dutyName)
    {
        var toneLabel = TranslationOptions.GetTone(config.Tone).Label;

        if (!string.IsNullOrWhiteSpace(config.CustomPrompt))
        {
            var custom = config.CustomPrompt
                .Replace("{target}", target)
                .Replace("{tone}", toneLabel);
            return
            [
                new ChatMessage("system", custom),
                new ChatMessage("user", text),
            ];
        }

        if (isHyMt)
            return BuildHyMtMessages(text, target, targetCode, glossaryPairs, dutyName);

        var styleHint = BuildStyleHint(config.Tone, targetCode);

        var sameRule = allowSameToken
            ? $"If the message is already in {target}, reply with ONLY the exact token [SAME]. Otherwise, translate the entire message into {target}"
            : $"Translate the entire message into {target}";

        var sb = new StringBuilder();
        sb.Append($"You are an expert chat translator for Final Fantasy XIV players. {sameRule}.\n");
        sb.Append($"Output ONLY the {target} translation with no quotes or explanations. Translate every word into {target} and do not leave source-language words untranslated. Translate everyday conversation naturally and only use FFXIV terms when the message is about the game. Stay faithful to the original meaning without adding extra details.\n");
        if (preserveNewlines)
            sb.Append("Preserve the line breaks in your translation.\n");
        sb.Append(styleHint);

        if (!string.IsNullOrWhiteSpace(dutyName))
            sb.Append($"\nParty Finder duty (context only, do not repeat it): {dutyName}.");

        if (glossaryPairs.Count > 0)
        {
            sb.Append("\nFFXIV glossary (use naturally): ");
            sb.Append(string.Join("; ", glossaryPairs.Select(p => $"{p.Source} = {p.Target}")));
            sb.Append('.');
        }

        if (contextMessages.Count > 0)
        {
            sb.Append("\n\nRecent chat in this channel (background context ONLY — do NOT translate, repeat, or include speaker names from these lines; translate ONLY the user message below):");
            foreach (var ctx in contextMessages)
                sb.Append($"\n- {ctx.Sender}: {ctx.Text}");
        }

        return
        [
            new ChatMessage("system", sb.ToString()),
            new ChatMessage("user", text),
        ];
    }

    private static ChatMessage[] BuildRetryMessages(ChatMessage[] originalMessages, string target)
    {
        if (originalMessages.Length == 2)
        {
            return
            [
                new ChatMessage("system", originalMessages[0].content + $"\nIMPORTANT: Your output MUST be strictly in {target} with zero untranslated characters from the source language."),
                originalMessages[1],
            ];
        }

        return originalMessages;
    }

    private static string GetHyMtChineseTargetName(string targetCode, string fallbackTarget) => targetCode switch
    {
        "en" => "英语",
        "ja" => "日语",
        "zh-hant" => "繁体中文",
        "zh-hans" => "简体中文",
        "ko" => "韩语",
        "fr" => "法语",
        "de" => "德语",
        "es" => "西班牙语",
        "pt" => "葡萄牙语",
        "it" => "意大利语",
        "ru" => "俄语",
        "pl" => "波兰语",
        "nl" => "荷兰语",
        "th" => "泰语",
        "vi" => "越南语",
        "id" => "印尼语",
        "tl" => "他加禄语",
        _ => fallbackTarget,
    };

    private static ChatMessage[] BuildHyMtMessages(
        string text,
        string target,
        string targetCode,
        IReadOnlyList<(string Source, string Target)> glossaryPairs,
        string dutyName)
    {
        var sb = new StringBuilder();
        var isChineseTarget = targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

        // Stick strictly to HY-MT1.5's trained templates and use Chinese target language names
        // (英语/日语/简体中文/繁体中文) inside the Chinese terminology template so it never leaks Chinese.
        if (glossaryPairs.Count > 0)
        {
            sb.Append("参考下面的翻译：\n");
            foreach (var (src, dst) in glossaryPairs)
                sb.Append($"{src} 翻译成 {dst}\n");

            if (!string.IsNullOrWhiteSpace(dutyName))
                sb.Append($"背景副本：{dutyName}\n");

            var hyMtTarget = GetHyMtChineseTargetName(targetCode, target);
            sb.Append($"将以下文本翻译为{hyMtTarget}，注意只需要输出翻译后的结果，不要额外解释：\n");
            sb.Append(text);
        }
        else if (isChineseTarget)
        {
            if (!string.IsNullOrWhiteSpace(dutyName))
                sb.Append($"背景副本：{dutyName}\n");

            var hyMtTarget = GetHyMtChineseTargetName(targetCode, target);
            sb.Append($"将以下文本翻译为{hyMtTarget}，注意只需要输出翻译后的结果，不要额外解释：\n\n");
            sb.Append(text);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(dutyName))
                sb.Append($"Duty: {dutyName}\n");

            sb.Append($"Translate the following segment into {target}, without additional explanation.\n\n");
            sb.Append(text);
        }

        return [new ChatMessage("user", sb.ToString())];
    }

    private static ChatMessage[] BuildHyMtEnglishFallbackMessages(
        string text,
        string target,
        IReadOnlyList<(string Source, string Target)> glossaryPairs,
        string dutyName)
    {
        var sb = new StringBuilder();
        if (glossaryPairs.Count > 0)
        {
            sb.Append("Refer to the following translation:\n");
            foreach (var (src, dst) in glossaryPairs)
                sb.Append($"{src} -> {dst}\n");
        }

        if (!string.IsNullOrWhiteSpace(dutyName))
            sb.Append($"Duty: {dutyName}\n");

        sb.Append($"Translate the following segment into {target}, without additional explanation.\n\n");
        sb.Append(text);

        return [new ChatMessage("user", sb.ToString())];
    }

    private static string BuildStyleHint(TranslationTone tone, string targetCode)
    {
        if (targetCode == "ja")
        {
            return tone switch
            {
                TranslationTone.Casual => "Use natural casual Japanese gamer chat (plain form, avoid stiff 私は/あなたの).",
                TranslationTone.Friendly => "Use warm, friendly Japanese chat.",
                TranslationTone.Polite => "Use polite, natural Japanese (です/ます).",
                TranslationTone.Raid => "Use concise JP FFXIV raid callout phrasing.",
                TranslationTone.Literal => "Translate directly and faithfully.",
                _ => "Use natural casual Japanese gamer chat.",
            };
        }

        if (targetCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            var isTrad = targetCode == "zh-hant";
            var script = isTrad ? "Traditional Chinese (繁體中文)" : "Simplified Chinese (简体中文)";
            var scriptRule = $"Output ONLY {script} characters. ";
            return scriptRule + tone switch
            {
                TranslationTone.Casual => $"Use natural casual {script} gamer chat.",
                TranslationTone.Friendly => $"Use warm, friendly {script} chat.",
                TranslationTone.Polite => $"Use polite, natural {script}.",
                TranslationTone.Raid => $"Use concise FFXIV raid callout {script} phrasing.",
                TranslationTone.Literal => $"Translate directly into {script}.",
                _ => $"Use natural casual {script} gamer chat.",
            };
        }

        return tone switch
        {
            TranslationTone.Casual => "Use natural casual English MMO chat (contractions, relaxed phrasing, not stiff).",
            TranslationTone.Friendly => "Use warm, friendly, natural English chat.",
            TranslationTone.Polite => "Use polite, natural English.",
            TranslationTone.Raid => "Use concise FFXIV raid callout shorthand (tb, mit, kb, spread, stack).",
            TranslationTone.Literal => "Translate directly and faithfully.",
            _ => "Use natural casual English MMO chat.",
        };
    }

    internal static IReadOnlyList<ContextMessage> SanitizeContext(IReadOnlyList<ContextMessage> raw, int maxCount)
    {
        var limit = Math.Clamp(maxCount, 1, 5);
        var result = new List<ContextMessage>(Math.Min(raw.Count, limit));
        var start = Math.Max(0, raw.Count - limit);
        for (var i = start; i < raw.Count; i++)
        {
            var sender = (raw[i].Sender ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            var text = (raw[i].Text ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim();
            if (string.IsNullOrWhiteSpace(text))
                continue;
            if (string.IsNullOrWhiteSpace(sender))
                sender = "Player";
            if (sender.Length > 32)
                sender = sender[..32];
            if (text.Length > 120)
                text = text[..120] + "...";
            result.Add(new ContextMessage(sender, text));
        }
        return result;
    }

    internal static string ComputeContextKey(IReadOnlyList<ContextMessage> context)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (var c in context)
            {
                foreach (var ch in c.Sender)
                    hash = (hash ^ ch) * 16777619;
                hash = (hash ^ ':') * 16777619;
                foreach (var ch in c.Text)
                    hash = (hash ^ ch) * 16777619;
                hash = (hash ^ '|') * 16777619;
            }
            return hash.ToString("x8");
        }
    }

    internal static bool LooksLikeContextLeak(string source, string translated, IReadOnlyList<ContextMessage> context)
    {
        if (string.IsNullOrWhiteSpace(translated) || context.Count == 0)
            return false;

        var tr = translated.Trim();
        if (string.Equals(tr, "[SAME]", StringComparison.OrdinalIgnoreCase))
            return false;

        // 1. Model leaked a speaker label from context (e.g. "Alice: ..." or "- Alice: ...")
        foreach (var ctx in context)
        {
            if (ctx.Sender.Length >= 2
                && !source.Contains(ctx.Sender, StringComparison.OrdinalIgnoreCase))
            {
                if (tr.Contains(ctx.Sender + ":", StringComparison.OrdinalIgnoreCase)
                    || tr.Contains(ctx.Sender + "：", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            // 2. Model copied a substantial context line verbatim into the output
            if (ctx.Text.Length >= 8
                && !source.Contains(ctx.Text, StringComparison.OrdinalIgnoreCase)
                && tr.Contains(ctx.Text, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // 3. Model leaked prompt scaffolding or bullet formatting on a plain single-line source
        if (!source.Contains('\n'))
        {
            if (tr.StartsWith("- ", StringComparison.Ordinal) && !source.TrimStart().StartsWith("- ", StringComparison.Ordinal))
                return true;
            if (tr.Contains("background context", StringComparison.OrdinalIgnoreCase)
                || tr.Contains("Recent chat in this channel", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // 4. Severe multi-sentence bloat on a very short single-line message (indicates translating earlier lines too)
        if (!source.Contains('\n') && source.Length <= 15)
        {
            var maxReasonableLen = Math.Max(140, source.Length * 12);
            if (tr.Length > maxReasonableLen)
            {
                var sentenceBreaks = 0;
                for (var i = 0; i < tr.Length - 1; i++)
                {
                    if ((tr[i] is '.' or '!' or '?' or '。' or '！' or '？') && char.IsWhiteSpace(tr[i + 1]))
                        sentenceBreaks++;
                }
                if (sentenceBreaks >= 2)
                    return true;
            }
        }

        return false;
    }

    private static string PostProcess(string source, string translated, string targetCode, bool preserveNewlines = false)
    {
        var s = translated.Trim();
        if (string.Equals(s, "[SAME]", StringComparison.OrdinalIgnoreCase))
            return s;

        // Strip accidental matching outer quotes when the source text was not quoted
        if (!preserveNewlines && s.Length >= 2)
        {
            ReadOnlySpan<(char Open, char Close)> quotePairs =
            [
                ('"', '"'),
                ('\'', '\''),
                ('「', '」'),
                ('『', '』'),
                ('“', '”'),
            ];
            foreach (var (open, close) in quotePairs)
            {
                if (s[0] == open && s[^1] == close && !(source.Length >= 2 && source[0] == open && source[^1] == close))
                {
                    s = s[1..^1].Trim();
                    break;
                }
            }
        }

        if (targetCode == "en")
        {
            // Normalize stray Japanese fullwidth laugh 'ｗ' / 'ｗｗ' left at the end of English output
            s = TrailingJpLaughRegex().Replace(s, " lol").Trim();
            // Strip echoed duty context if stock HY-MT ever parrots 背景副本：
            s = TrailingDutyEchoRegex().Replace(s, string.Empty).Trim();
        }
        else if (targetCode == "zh-hant")
            s = ChineseScriptConverter.ToTraditional(s);
        else if (targetCode == "zh-hans")
            s = ChineseScriptConverter.ToSimplified(s);

        return s;
    }

    internal static string NormalizeInput(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            var mapped = ch;

            if (ch >= '\uFF10' && ch <= '\uFF19')
                mapped = (char)(ch - 0xFEE0); // ０-９ -> 0-9
            else if (ch >= '\uFF21' && ch <= '\uFF3A' && ch != '\uFF37')
                mapped = (char)(ch - 0xFEE0); // Ａ-Ｚ (keep Ｗ for JP laugh handling)
            else if (ch >= '\uFF41' && ch <= '\uFF5A' && ch != '\uFF57')
                mapped = (char)(ch - 0xFEE0); // ａ-ｚ (keep ｗ for JP laugh handling)
            else if (ch == '\uFF0F')
                mapped = '/'; // ／ -> /
            else if (ch == '\uFF1A' && IsDigitAt(text, i - 1) && IsDigitAt(text, i + 1))
                mapped = ':'; // 10：45 -> 10:45
            else if ((ch is '\uFF0D' or '\u2212' or '\u2010' or '\u2013' or '\u2014')
                && IsDigitAt(text, i - 1) && IsDigitAt(text, i + 1))
                mapped = '-'; // １７－７ -> 17-7

            if (mapped != ch)
            {
                sb ??= new StringBuilder(text.Length).Append(text, 0, i);
                sb.Append(mapped);
            }
            else if (sb != null)
            {
                sb.Append(ch);
            }
        }

        return sb?.ToString() ?? text;
    }

    private static bool IsDigitAt(string text, int index)
    {
        if (index < 0 || index >= text.Length)
            return false;
        var ch = text[index];
        return (ch >= '0' && ch <= '9') || (ch >= '\uFF10' && ch <= '\uFF19');
    }

    internal static bool LooksLikePromptLeak(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;

        return output.Contains("no source language", StringComparison.OrdinalIgnoreCase)
            || output.Contains("only FFXIV tags", StringComparison.OrdinalIgnoreCase)
            || output.Contains("MT/ST/H1/H2", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Translate the following segment", StringComparison.OrdinalIgnoreCase)
            || output.Contains("without additional explanation", StringComparison.OrdinalIgnoreCase)
            || output.Contains("Party Finder duty (context only", StringComparison.OrdinalIgnoreCase)
            || output.Contains("参考下面的翻译", StringComparison.Ordinal)
            || output.Contains("不要额外解释", StringComparison.Ordinal)
            || output.Contains("背景副本：", StringComparison.Ordinal);
    }

    private static bool HasWrongScript(string output, string targetCode)
    {
        if (string.IsNullOrWhiteSpace(output))
            return false;

        // Latin-script targets should never contain CJK characters or 〆
        if (targetCode is "en" or "fr" or "de" or "es" or "pt" or "it" or "pl" or "nl" or "vi" or "id" or "tl")
        {
            foreach (var ch in output)
            {
                if (ch == '\u3006'
                    || (ch >= '\u3040' && ch <= '\u30FF')
                    || (ch >= '\u4E00' && ch <= '\u9FFF')
                    || (ch >= '\u3400' && ch <= '\u4DBF')
                    || (ch >= '\uAC00' && ch <= '\uD7AF'))
                    return true;
            }
            return false;
        }

        // Japanese target should not contain Simplified-only Chinese characters or be pure long Han with zero Kana
        if (targetCode == "ja")
        {
            var han = 0;
            var kana = 0;
            foreach (var ch in output)
            {
                if (LanguageDetector.SimplifiedOnlyChars.Contains(ch))
                    return true;
                if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF'))
                    han++;
                else if ((ch >= '\u3040' && ch <= '\u30FF') || (ch >= '\uFF66' && ch <= '\uFF9F'))
                    kana++;
            }
            return han >= 4 && kana == 0;
        }

        // Chinese targets should never contain Japanese Kana or Korean Hangul
        if (targetCode is "zh-hans" or "zh-hant")
        {
            foreach (var ch in output)
            {
                if ((ch >= '\u3040' && ch <= '\u30FF')
                    || (ch >= '\uFF66' && ch <= '\uFF9F')
                    || (ch >= '\uAC00' && ch <= '\uD7AF'))
                    return true;
            }
            return false;
        }

        // Korean target should not contain Japanese Kana or be pure long Han with zero Hangul
        if (targetCode == "ko")
        {
            var han = 0;
            var hangul = 0;
            foreach (var ch in output)
            {
                if ((ch >= '\u3040' && ch <= '\u30FF') || (ch >= '\uFF66' && ch <= '\uFF9F'))
                    return true;
                if ((ch >= '\u4E00' && ch <= '\u9FFF') || (ch >= '\u3400' && ch <= '\u4DBF'))
                    han++;
                else if (ch >= '\uAC00' && ch <= '\uD7AF')
                    hangul++;
            }
            return han >= 4 && hangul == 0;
        }

        return false;
    }

    private static string ExtractContent(string json, bool preserveNewlines = false)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            return string.Empty;

        var content = choices[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        // Strip <think>...</think> if a reasoning model emits it
        content = ThinkTagRegex().Replace(content, string.Empty).Trim();
        if (preserveNewlines)
        {
            var lines = content.Replace("\r\n", "\n").Replace('\r', '\n')
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join("\n", lines);
        }

        // Flatten multiline chat outputs cleanly
        content = content.Replace("\r\n", " ").Replace("\n", " ").Trim();
        return content;
    }

    private static string Truncate(string s, int max)
        => s.Length <= max ? s : s[..max] + "...";

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkTagRegex();

    [GeneratedRegex(@"(?:(?:\s*,\s*|\s+)[ｗＷ]+|[ｗＷ]{1,5}|(?:\s*,\s*|\s+)w{2,5})\s*$")]
    private static partial Regex TrailingJpLaughRegex();

    [GeneratedRegex(@"(?:^|\s*[.。]?\s*)(?:The\s+)?Background\s+(?:dungeon|copy|instance|strat|raid)\s*(?::|is)\s*[^\r\n]+(?:\r?\n)?", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingDutyEchoRegex();

    public void Dispose()
    {
        http.Dispose();
        gate.Dispose();
    }
}
