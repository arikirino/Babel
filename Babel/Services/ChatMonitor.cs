using System.Text;
using Babel.Models;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed class ChatMonitor : IDisposable
{
    private static readonly HashSet<XivChatType> AllowedPlayerChannels =
        ModelPresets.PlayerChannels.Select(c => c.Type).ToHashSet();

    private readonly Configuration config;
    private readonly IChatGui chatGui;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly TranslationService translator;
    private readonly Action<TranslationEntry> onTranslated;
    private readonly Action<ChatFeedEntry> onChatFeed;
    private long nextFeedId;

    public ChatMonitor(
        Configuration config,
        IChatGui chatGui,
        IFramework framework,
        IPluginLog log,
        TranslationService translator,
        Action<TranslationEntry> onTranslated,
        Action<ChatFeedEntry> onChatFeed)
    {
        this.config = config;
        this.chatGui = chatGui;
        this.framework = framework;
        this.log = log;
        this.translator = translator;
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

        var feedEntry = new ChatFeedEntry
        {
            Id = Interlocked.Increment(ref nextFeedId),
            Timestamp = DateTime.Now,
            ChannelType = type,
            ChannelTag = channelTag,
            SenderName = senderName,
            SenderWorld = senderWorld,
            OriginalText = rawText,
        };

        // Always record player messages into Live Chat so user can manually translate any line
        onChatFeed(feedEntry);

        if (!config.Enabled || !config.EnabledChannels.Contains(type))
            return;

        if (!ShouldTranslate(rawText))
            return;

        TranslateFeedEntry(feedEntry, config.OutputToEcho, isAuto: true);
    }

    public void TranslateFeedEntry(ChatFeedEntry feedEntry, bool printToEcho, bool isAuto = false)
    {
        if (feedEntry.IsTranslating)
            return;

        feedEntry.IsTranslating = true;
        feedEntry.Error = null;

        var snippet = feedEntry.OriginalText.Length <= 28
            ? feedEntry.OriginalText
            : feedEntry.OriginalText[..28] + "...";
        var label = $"{feedEntry.SenderName}: {snippet}";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(feedEntry.OriginalText, label);

                // In AllMessages auto-mode, skip echoing/storing if the text was already in the target language
                if (isAuto
                    && config.LanguageFilter == LanguageFilterMode.AllMessages
                    && string.IsNullOrEmpty(result.Error)
                    && IsEffectivelySame(feedEntry.OriginalText, result.Text))
                {
                    feedEntry.IsTranslating = false;
                    return;
                }

                feedEntry.TranslatedText = result.Text;
                feedEntry.LatencyMs = result.LatencyMs;
                feedEntry.FromCache = result.FromCache;
                feedEntry.Error = result.Error;
                feedEntry.IsTranslating = false;

                var entry = feedEntry.ToTranslationEntry();
                onTranslated(entry);

                if (printToEcho && string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(result.Text))
                {
                    await framework.RunOnFrameworkThread(() => PrintEcho(entry));
                }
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

    private bool ShouldTranslate(string text)
    {
        return config.LanguageFilter switch
        {
            LanguageFilterMode.JapaneseOnly => ContainsJapanese(text),
            LanguageFilterMode.NonAscii => ContainsNonAscii(text),
            LanguageFilterMode.AllMessages => text.Length >= 2,
            _ => ContainsNonAscii(text),
        };
    }

    private static bool IsEffectivelySame(string a, string b)
    {
        static string Norm(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
            {
                if (char.IsLetterOrDigit(c))
                    sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        return string.Equals(Norm(a), Norm(b), StringComparison.Ordinal);
    }

    private static bool ContainsJapanese(string text)
    {
        foreach (var ch in text)
        {
            // Hiragana, Katakana, Halfwidth Katakana, CJK Unified Ideographs
            if ((ch >= '\u3040' && ch <= '\u309F')
                || (ch >= '\u30A0' && ch <= '\u30FF')
                || (ch >= '\uFF66' && ch <= '\uFF9F')
                || (ch >= '\u4E00' && ch <= '\u9FFF'))
                return true;
        }
        return false;
    }

    private static bool ContainsNonAscii(string text)
    {
        foreach (var ch in text)
        {
            // Ignore private-use area FFXIV special icons (U+E000 - U+F8FF)
            if (ch > 0x7F && !(ch >= '\uE000' && ch <= '\uF8FF'))
                return true;
        }
        return false;
    }

    private static string CleanChatText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            // Strip FFXIV Private Use Area glyphs (auto-translate arrows, HQ/HQ icons, party numbers)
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

    public void Dispose()
    {
        chatGui.ChatMessage -= OnChatMessage;
    }
}
