using Dalamud.Game.Text;

namespace Babel.Models;

public sealed class TranslationEntry
{
    public DateTime Timestamp { get; init; } = DateTime.Now;
    public XivChatType ChannelType { get; init; }
    public string ChannelTag { get; init; } = string.Empty;
    public string SenderName { get; init; } = string.Empty;
    public string SenderWorld { get; init; } = string.Empty;
    public string OriginalText { get; init; } = string.Empty;
    public string TranslatedText { get; init; } = string.Empty;
    public long LatencyMs { get; init; }
    public bool FromCache { get; init; }
    public string? Error { get; init; }

    public string FormatSender(bool includeWorld)
    {
        if (string.IsNullOrWhiteSpace(SenderName))
            return "Unknown";
        return includeWorld && !string.IsNullOrWhiteSpace(SenderWorld)
            ? $"{SenderName}@{SenderWorld}"
            : SenderName;
    }
}
