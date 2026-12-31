namespace Babel.Models;

public enum PartySlotRole
{
    Any = 0,
    Tank = 1,
    Healer = 2,
    Dps = 3,
}

public enum PartyTagKind
{
    Objective = 0,
    Condition = 1,
    Rule = 2,
    Loot = 3,
    Meta = 4,
}

public sealed record PartySlotInfo(bool IsFilled, string Label, PartySlotRole Role, string Tooltip);

public sealed record PartyFinderTag(string Text, PartyTagKind Kind);

public sealed class PartyFinderEntry
{
    public ulong Id { get; init; }
    public string LeaderName { get; set; } = string.Empty;
    public string WorldName { get; set; } = string.Empty;
    public string DutyName { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public byte SlotsFilled { get; set; }
    public byte SlotsAvailable { get; set; }
    public List<PartySlotInfo> Slots { get; set; } = [];
    public List<PartyFinderTag> Tags { get; set; } = [];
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
