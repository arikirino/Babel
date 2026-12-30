using System.Text;
using System.Text.RegularExpressions;
using Babel.Models;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed partial class ChatMonitor : IDisposable
{
    private static readonly HashSet<XivChatType> AllowedPlayerChannels =
        ModelPresets.PlayerChannels.Select(c => c.Type).ToHashSet();

    private static readonly HashSet<string> WaymarkTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "MT", "ST", "OT", "H1", "H2", "D1", "D2", "D3", "D4",
        "M1", "M2", "R1", "R2", "T1", "T2", "DPS", "BOSS", "TH", "DD",
        "A", "B", "C", "D", "1", "2", "3", "4", "N", "S", "E", "W", "NE", "NW", "SE", "SW",
    };

    private const int BurstDebounceMs = 280;
    private const int MaxBurstLines = 20;
    private const int MaxBurstChars = 1200;
    private const int MaxContextHistoryPerChannel = 6;
    private static readonly TimeSpan ContextMaxAge = TimeSpan.FromMinutes(5);

    private sealed class BurstBuffer
    {
        public List<ChatFeedEntry> Entries { get; } = [];
        public int TotalChars { get; set; }
        public CancellationTokenSource? TimerCts { get; set; }
    }

    private readonly Configuration config;
    private readonly IChatGui chatGui;
    private readonly IFramework framework;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly TranslationService translator;
    private readonly LanguageDetector detector;
    private readonly Action<TranslationEntry> onTranslated;
    private readonly Action<ChatFeedEntry> onChatFeed;
    private long nextFeedId;

    private readonly object historyLock = new();
    private readonly Dictionary<XivChatType, List<(DateTime Utc, string Sender, string Text)>> channelHistory = [];

    private readonly object burstLock = new();
    private readonly Dictionary<(XivChatType Channel, string Sender), BurstBuffer> activeBursts = [];
    private bool disposed;

    public ChatMonitor(
        Configuration config,
        IChatGui chatGui,
        IFramework framework,
        IPlayerState playerState,
        IPluginLog log,
        TranslationService translator,
        LanguageDetector detector,
        Action<TranslationEntry> onTranslated,
        Action<ChatFeedEntry> onChatFeed)
    {
        this.config = config;
        this.chatGui = chatGui;
        this.framework = framework;
        this.playerState = playerState;
        this.log = log;
        this.translator = translator;
        this.detector = detector;
        this.onTranslated = onTranslated;
        this.onChatFeed = onChatFeed;

        chatGui.ChatMessage += OnChatMessage;
    }

    private void OnChatMessage(IHandleableChatMessage chatMessage)
    {
        var type = chatMessage.LogKind;

        // Hard guard: never capture Echo or system/battle/NPC channels
        if (!AllowedPlayerChannels.Contains(type))
            return;

        var rawText = CleanChatText(chatMessage.Message.TextValue);
        if (string.IsNullOrWhiteSpace(rawText))
            return;

        var (senderName, senderWorld) = ExtractSender(chatMessage.Sender);
        var channelTag = ModelPresets.GetShortTag(type);

        // Snapshot prior messages in this channel BEFORE recording the new line
        var contextSnapshot = GetRecentContext(type, config.ContextWindowMessages);
        RecordChannelHistory(type, senderName, rawText);

        var feedEntry = new ChatFeedEntry
        {
            Id = Interlocked.Increment(ref nextFeedId),
            Timestamp = DateTime.Now,
            ChannelType = type,
            ChannelTag = channelTag,
            SenderName = senderName,
            SenderWorld = senderWorld,
            OriginalText = rawText,
            ContextSnapshot = contextSnapshot,
        };

        // Always record player messages into Live Chat so user can manually translate any line
        onChatFeed(feedEntry);

        if (!config.Enabled || !config.EnabledChannels.Contains(type))
            return;

        if (config.IgnoreOwnMessages && IsOwnMessage(type, senderName))
            return;

        var isBurstFollowUp = HasActiveBurst(type, senderName);
        if (!isBurstFollowUp)
        {
            var detection = detector.Evaluate(rawText);
            if (!detection.ShouldTranslate)
                return;
        }

        if (config.BatchRaidMacros)
        {
            EnqueueForBurst(feedEntry);
        }
        else
        {
            TranslateFeedEntry(feedEntry, config.OutputToEcho, isAuto: true);
        }
    }

    private bool HasActiveBurst(XivChatType channel, string sender)
    {
        lock (burstLock)
            return activeBursts.ContainsKey((channel, sender));
    }

    private void EnqueueForBurst(ChatFeedEntry entry)
    {
        var key = (entry.ChannelType, entry.SenderName);
        List<ChatFeedEntry>? immediateFlush = null;

        lock (burstLock)
        {
            if (disposed)
                return;

            if (!activeBursts.TryGetValue(key, out var buffer))
            {
                buffer = new BurstBuffer();
                activeBursts[key] = buffer;
            }

            buffer.Entries.Add(entry);
            buffer.TotalChars += entry.OriginalText.Length + 1;

            buffer.TimerCts?.Cancel();
            buffer.TimerCts?.Dispose();
            buffer.TimerCts = null;

            if (buffer.Entries.Count >= MaxBurstLines || buffer.TotalChars >= MaxBurstChars)
            {
                immediateFlush = [.. buffer.Entries];
                activeBursts.Remove(key);
            }
            else
            {
                var cts = new CancellationTokenSource();
                buffer.TimerCts = cts;
                var ct = cts.Token;

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(BurstDebounceMs, ct);
                        FlushBurst(key, cts);
                    }
                    catch (OperationCanceledException)
                    {
                        // Reset by a newer line in the same burst or disposed
                    }
                });
            }
        }

        if (immediateFlush != null)
            ProcessBurst(immediateFlush);
    }

    private void FlushBurst((XivChatType Channel, string Sender) key, CancellationTokenSource expectedCts)
    {
        List<ChatFeedEntry>? batch = null;
        lock (burstLock)
        {
            if (disposed)
                return;
            if (activeBursts.TryGetValue(key, out var buffer) && ReferenceEquals(buffer.TimerCts, expectedCts))
            {
                batch = [.. buffer.Entries];
                buffer.TimerCts = null;
                activeBursts.Remove(key);
            }
        }

        expectedCts.Dispose();

        if (batch is { Count: > 0 })
            ProcessBurst(batch);
    }

    private void ProcessBurst(List<ChatFeedEntry> batch)
    {
        if (batch.Count == 1)
        {
            TranslateFeedEntry(batch[0], config.OutputToEcho, isAuto: true);
            return;
        }

        // Multi-line burst (e.g. a JP raid macro): filter out pure dividers / marker-only lines
        var meaningfulLines = new List<string>(batch.Count);
        foreach (var item in batch)
        {
            if (!IsPureDividerOrMarkerLine(item.OriginalText))
                meaningfulLines.Add(item.OriginalText);
        }

        if (meaningfulLines.Count == 0)
            return;

        if (meaningfulLines.Count == 1)
        {
            // Only one meaningful line inside a divider-heavy burst
            var targetEntry = batch.First(b => !IsPureDividerOrMarkerLine(b.OriginalText));
            TranslateFeedEntry(targetEntry, config.OutputToEcho, isAuto: true);
            return;
        }

        var lead = batch[0];
        if (lead.IsTranslating)
            return;

        lead.IsTranslating = true;
        lead.IsMacroBatch = true;
        lead.MacroLineCount = batch.Count;
        lead.Error = null;

        var combinedText = string.Join("\n", meaningfulLines);
        var useGlossary = config.IncludeFfxivGlossary;
        var label = $"{lead.SenderName} (macro, {meaningfulLines.Count} lines)";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(
                    combinedText,
                    label,
                    overrideUseGlossary: useGlossary,
                    allowSameToken: true,
                    contextMessages: null,
                    preserveNewlines: true);

                var isSameToken = string.Equals(result.Text.Trim(), "[SAME]", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrEmpty(result.Error)
                    && (isSameToken || LanguageDetector.IsEffectivelySame(combinedText, result.Text)))
                {
                    lead.IsTranslating = false;
                    return;
                }

                var finalText = isSameToken ? combinedText : result.Text;
                lead.TranslatedText = finalText;
                if (string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                {
                    if (useGlossary)
                        lead.GlossaryTranslatedText = finalText;
                    else
                        lead.PlainTranslatedText = finalText;
                    lead.LastTranslatedWithGlossary = useGlossary;
                }
                lead.LatencyMs = result.LatencyMs;
                lead.FromCache = result.FromCache;
                lead.Error = result.Error;
                lead.IsTranslating = false;

                var entry = new TranslationEntry
                {
                    Timestamp = lead.Timestamp,
                    ChannelType = lead.ChannelType,
                    ChannelTag = lead.ChannelTag,
                    SenderName = lead.SenderName,
                    SenderWorld = lead.SenderWorld,
                    OriginalText = combinedText,
                    TranslatedText = finalText,
                    LatencyMs = result.LatencyMs,
                    FromCache = result.FromCache,
                    Error = result.Error,
                };
                onTranslated(entry);

                if (config.OutputToEcho && string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                    await framework.RunOnFrameworkThread(() => PrintMacroEcho(entry));
            }
            catch (Exception ex)
            {
                lead.Error = ex.Message;
                lead.IsTranslating = false;
                log.Warning(ex, "Unexpected error while translating macro burst.");
            }
        });
    }

    public void TranslateFeedEntry(ChatFeedEntry feedEntry, bool printToEcho, bool isAuto = false)
    {
        if (feedEntry.IsTranslating)
            return;

        feedEntry.IsTranslating = true;
        feedEntry.Error = null;

        var useGlossary = config.IncludeFfxivGlossary;
        var context = config.EnableContextWindow ? feedEntry.ContextSnapshot : null;

        var snippet = feedEntry.OriginalText.Length <= 28
            ? feedEntry.OriginalText
            : feedEntry.OriginalText[..28] + "...";
        var label = $"{feedEntry.SenderName}: {snippet}";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(
                    feedEntry.OriginalText,
                    label,
                    overrideUseGlossary: useGlossary,
                    contextMessages: context);

                var isSameToken = string.Equals(result.Text.Trim(), "[SAME]", StringComparison.OrdinalIgnoreCase);

                // In auto mode, skip echoing/storing if the text was already in the target language
                if (isAuto
                    && string.IsNullOrEmpty(result.Error)
                    && (isSameToken
                        || LanguageDetector.IsEffectivelySame(feedEntry.OriginalText, result.Text)
                        || (!LanguageDetector.ContainsNonAscii(feedEntry.OriginalText)
                            && LanguageDetector.HasHighWordOverlap(feedEntry.OriginalText, result.Text))))
                {
                    feedEntry.IsTranslating = false;
                    return;
                }

                // If user manually clicked translate on a message the LLM marked [SAME], show original cleanly
                var finalText = isSameToken ? feedEntry.OriginalText : result.Text;

                feedEntry.TranslatedText = finalText;
                if (string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                {
                    if (useGlossary)
                        feedEntry.GlossaryTranslatedText = finalText;
                    else
                        feedEntry.PlainTranslatedText = finalText;
                    feedEntry.LastTranslatedWithGlossary = useGlossary;
                }
                feedEntry.LatencyMs = result.LatencyMs;
                feedEntry.FromCache = result.FromCache;
                feedEntry.Error = result.Error;
                feedEntry.IsTranslating = false;

                var entry = feedEntry.ToTranslationEntry();
                onTranslated(entry);

                if (printToEcho && string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                    await framework.RunOnFrameworkThread(() => PrintEcho(entry));
            }
            catch (Exception ex)
            {
                feedEntry.Error = ex.Message;
                feedEntry.IsTranslating = false;
                log.Warning(ex, "Unexpected error while translating chat entry.");
            }
        });
    }

    public void PrintEcho(TranslationEntry entry)
    {
        try
        {
            var sb = new SeStringBuilder();
            if (config.EchoColorId > 0)
                sb.AddUiForeground(config.EchoColorId);

            if (!string.IsNullOrWhiteSpace(config.EchoPrefix))
                sb.AddText(config.EchoPrefix.Trim() + " ");

            if (config.EchoShowChannelTag && !string.IsNullOrWhiteSpace(entry.ChannelTag))
                sb.AddText($"[{entry.ChannelTag}] ");

            sb.AddText($"{entry.FormatSender(config.EchoShowWorld)}: {entry.TranslatedText}");

            if (config.EchoShowOriginal && !string.IsNullOrWhiteSpace(entry.OriginalText))
                sb.AddText($" ({entry.OriginalText})");

            if (config.EchoColorId > 0)
                sb.AddUiForegroundOff();

            chatGui.Print(new XivChatEntry
            {
                Type = XivChatType.Echo,
                Message = sb.Build(),
            });
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to print /echo translation.");
        }
    }

    private void PrintMacroEcho(TranslationEntry entry)
    {
        var lines = entry.TranslatedText
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length <= 1)
        {
            PrintEcho(entry);
            return;
        }

        try
        {
            var header = new SeStringBuilder();
            if (config.EchoColorId > 0)
                header.AddUiForeground(config.EchoColorId);
            if (!string.IsNullOrWhiteSpace(config.EchoPrefix))
                header.AddText(config.EchoPrefix.Trim() + " ");
            if (config.EchoShowChannelTag && !string.IsNullOrWhiteSpace(entry.ChannelTag))
                header.AddText($"[{entry.ChannelTag}] ");
            header.AddText($"{entry.FormatSender(config.EchoShowWorld)} (macro):");
            if (config.EchoColorId > 0)
                header.AddUiForegroundOff();

            chatGui.Print(new XivChatEntry { Type = XivChatType.Echo, Message = header.Build() });

            var maxPrint = Math.Min(lines.Length, 12);
            for (var i = 0; i < maxPrint; i++)
            {
                var lineSb = new SeStringBuilder();
                if (config.EchoColorId > 0)
                    lineSb.AddUiForeground(config.EchoColorId);
                lineSb.AddText("  " + lines[i]);
                if (config.EchoColorId > 0)
                    lineSb.AddUiForegroundOff();
                chatGui.Print(new XivChatEntry { Type = XivChatType.Echo, Message = lineSb.Build() });
            }
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to print macro /echo translation.");
        }
    }

    private void RecordChannelHistory(XivChatType channel, string sender, string text)
    {
        if (IsPureDividerOrMarkerLine(text))
            return;

        var now = DateTime.UtcNow;
        var cleanText = text.Length > 120 ? text[..120] : text;
        lock (historyLock)
        {
            if (!channelHistory.TryGetValue(channel, out var list))
            {
                list = [];
                channelHistory[channel] = list;
            }

            list.RemoveAll(item => now - item.Utc > ContextMaxAge);
            list.Add((now, sender, cleanText));
            if (list.Count > MaxContextHistoryPerChannel)
                list.RemoveRange(0, list.Count - MaxContextHistoryPerChannel);
        }
    }

    private IReadOnlyList<ContextMessage>? GetRecentContext(XivChatType channel, int maxMessages)
    {
        var limit = Math.Clamp(maxMessages, 1, 5);
        var now = DateTime.UtcNow;
        lock (historyLock)
        {
            if (!channelHistory.TryGetValue(channel, out var list) || list.Count == 0)
                return null;

            list.RemoveAll(item => now - item.Utc > ContextMaxAge);
            if (list.Count == 0)
                return null;

            var start = Math.Max(0, list.Count - limit);
            var snapshot = new List<ContextMessage>(list.Count - start);
            for (var i = start; i < list.Count; i++)
                snapshot.Add(new ContextMessage(list[i].Sender, list[i].Text));

            return snapshot;
        }
    }

    internal static bool IsPureDividerOrMarkerLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var trimmed = text.Trim();

        // Any CJK / Hangul / Cyrillic / non-ASCII letter means it has real text to translate
        foreach (var ch in trimmed)
        {
            if (char.IsLetter(ch) && ch > 0x7F)
                return false;
        }

        // Pure divider / symbol / box-drawing / whitespace line (no letters or digits)
        var hasAlphaNum = false;
        foreach (var ch in trimmed)
        {
            if (char.IsLetterOrDigit(ch))
            {
                hasAlphaNum = true;
                break;
            }
        }
        if (!hasAlphaNum)
            return true;

        // Check if every alphanumeric token is purely a raid role / waymark / compass token (e.g. "D3 MT D4", "H1 BOSS H2", "A / 1 / B")
        var matches = AlphaNumTokenRegex().Matches(trimmed);
        if (matches.Count == 0)
            return true;

        foreach (Match m in matches)
        {
            if (!WaymarkTokens.Contains(m.Value))
                return false;
        }

        return true;
    }

    private bool IsOwnMessage(XivChatType type, string senderName)
    {
        if (type == XivChatType.TellOutgoing)
            return true;

        var localName = playerState.CharacterName;
        if (string.IsNullOrWhiteSpace(localName) || string.IsNullOrWhiteSpace(senderName))
            return false;

        return string.Equals(senderName.Trim(), localName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string CleanChatText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            // Strip FFXIV Private Use Area glyphs (auto-translate arrows, HQ icons, party numbers)
            if (ch >= '\uE000' && ch <= '\uF8FF')
                continue;
            sb.Append(ch);
        }
        return sb.ToString().Trim();
    }

    private static (string Name, string World) ExtractSender(SeString sender)
    {
        foreach (var payload in sender.Payloads)
        {
            if (payload is PlayerPayload player)
            {
                var worldName = player.World.ValueNullable?.Name.ToString() ?? string.Empty;
                return (player.PlayerName, worldName);
            }
        }

        var fallback = CleanChatText(sender.TextValue);
        return (fallback, string.Empty);
    }

    [GeneratedRegex(@"[A-Za-z0-9]+")]
    private static partial Regex AlphaNumTokenRegex();

    public void Dispose()
    {
        chatGui.ChatMessage -= OnChatMessage;
        lock (burstLock)
        {
            disposed = true;
            foreach (var buf in activeBursts.Values)
            {
                buf.TimerCts?.Cancel();
                buf.TimerCts?.Dispose();
            }
            activeBursts.Clear();
        }
    }
}
