namespace Babel.Models;

public sealed class PartyFinderEntry
{
    public ulong Id { get; init; }
    public string LeaderName { get; set; } = string.Empty;
    public string WorldName { get; set; } = string.Empty;
    public string DutyName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public byte SlotsFilled { get; set; }
    public byte SlotsAvailable { get; set; }
    public string Description { get; set; } = string.Empty;
    public bool IsForeign { get; set; }
    public long RefreshId { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public string TranslatedText { get; set; } = string.Empty;
    public string GlossaryTranslatedText { get; set; } = string.Empty;
    public string PlainTranslatedText { get; set; } = string.Empty;
    public bool IsTranslating { get; set; }
    public long LatencyMs { get; set; }
    public string? Error { get; set; }

    public bool HasGlossaryTranslation => !string.IsNullOrWhiteSpace(GlossaryTranslatedText);
    public bool HasPlainTranslation => !string.IsNullOrWhiteSpace(PlainTranslatedText);

    public string GetDisplayTranslation(bool glossaryEnabled)
    {
        if (!string.IsNullOrEmpty(Error))
            return string.Empty;

        if (glossaryEnabled)
            return HasGlossaryTranslation ? GlossaryTranslatedText : PlainTranslatedText;

        return PlainTranslatedText;
    }

    public string FormatLeader(bool includeWorld)
    {
        if (string.IsNullOrWhiteSpace(LeaderName))
            return "Unknown";
        return includeWorld && !string.IsNullOrWhiteSpace(WorldName)
            ? $"{LeaderName}@{WorldName}"
            : LeaderName;
    }
}
