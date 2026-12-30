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
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;
    private readonly TranslationService translator;
    private readonly LanguageDetector detector;
    private readonly Action<TranslationEntry> onTranslated;
    private readonly Action<ChatFeedEntry> onChatFeed;
    private long nextFeedId;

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

        if (config.IgnoreOwnMessages && IsOwnMessage(type, senderName))
            return;

        var detection = detector.Evaluate(rawText);
        if (!detection.ShouldTranslate)
            return;

        TranslateFeedEntry(feedEntry, config.OutputToEcho, isAuto: true);
    }

    public void TranslateFeedEntry(ChatFeedEntry feedEntry, bool printToEcho, bool isAuto = false)
    {
        if (feedEntry.IsTranslating)
            return;

        feedEntry.IsTranslating = true;
        feedEntry.Error = null;

        var useGlossary = config.IncludeFfxivGlossary;

        var snippet = feedEntry.OriginalText.Length <= 28
            ? feedEntry.OriginalText
            : feedEntry.OriginalText[..28] + "...";
        var label = $"{feedEntry.SenderName}: {snippet}";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(feedEntry.OriginalText, label, overrideUseGlossary: useGlossary);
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

    private bool IsOwnMessage(XivChatType type, string senderName)
    {
        if (type == XivChatType.TellOutgoing)
            return true;

        var localName = playerState.CharacterName;
        if (string.IsNullOrWhiteSpace(localName) || string.IsNullOrWhiteSpace(senderName))
            return false;

        return string.Equals(senderName.Trim(), localName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static string CleanChatText(string text)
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

    public void Dispose()
    {
        chatGui.ChatMessage -= OnChatMessage;
    }
}
