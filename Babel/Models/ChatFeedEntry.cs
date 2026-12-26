using Dalamud.Game.Text;

namespace Babel.Models;

public sealed class ChatFeedEntry
{
    public long Id { get; init; }
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public XivChatType ChannelType { get; init; }
    public string ChannelTag { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public string SenderWorld { get; init; } = string.Empty;
    public string OriginalText { get; init; } = string.Empty;

    public string TranslatedText { get; set; } = string.Empty;
    public bool IsTranslating { get; set; }
    public long LatencyMs { get; set; }
    public bool FromCache { get; set; }
    public string? Error { get; set; }

    public string FormatSender(bool includeWorld)
    {
        if (string.IsNullOrWhiteSpace(SenderName))
            return "Unknown";
        return includeWorld && !string.IsNullOrWhiteSpace(SenderWorld)
            ? $"{SenderName}@{SenderWorld}"
            : SenderName;
    }

    public TranslationEntry ToTranslationEntry() => new()
    {
        Timestamp = Timestamp,
        ChannelType = ChannelType,
        ChannelTag = ChannelTag,
        SenderName = SenderName,
        SenderWorld = SenderWorld,
        OriginalText = OriginalText,
        TranslatedText = TranslatedText,
        LatencyMs = LatencyMs,
        FromCache = FromCache,
        Error = Error,
    };
}
