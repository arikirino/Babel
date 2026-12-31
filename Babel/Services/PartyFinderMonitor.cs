using Babel.Models;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace Babel.Services;

public sealed class PartyFinderMonitor : IDisposable
{
    private const int MaxStoredListings = 150;

    private readonly Configuration config;
    private readonly IPartyFinderGui partyFinderGui;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly TranslationService translator;
    private readonly LanguageDetector detector;
    private readonly Func<bool> isWindowOpen;

    private readonly object syncLock = new();
    private readonly List<PartyFinderEntry> listings = [];
    private readonly Dictionary<ulong, PartyFinderEntry> byId = [];
    private int lastBatchNumber = -1;
    private DateTime lastListingUtc = DateTime.MinValue;
    private long currentRefreshId;

    public PartyFinderMonitor(
        Configuration config,
        IPartyFinderGui partyFinderGui,
        IFramework framework,
        IPluginLog log,
        TranslationService translator,
        LanguageDetector detector,
        Func<bool> isWindowOpen)
    {
        this.config = config;
        this.partyFinderGui = partyFinderGui;
        this.framework = framework;
        this.log = log;
        this.translator = translator;
        this.detector = detector;
        this.isWindowOpen = isWindowOpen;

        partyFinderGui.ReceiveListing += OnReceiveListing;
    }

    public void OpenListing(ulong listingId)
    {
        if (listingId == 0)
            return;

        framework.RunOnFrameworkThread(() =>
        {
            try
            {
                unsafe
                {
                    var agent = AgentLookingForGroup.Instance();
                    if (agent != null)
                        agent->OpenListing(listingId);
                }
            }
            catch (Exception ex)
            {
                log.Warning(ex, $"Failed to open Party Finder listing {listingId}.");
            }
        });
    }

    public List<PartyFinderEntry> GetSnapshot()
    {
        lock (syncLock)
            return [.. listings];
    }

    public void Clear()
    {
        lock (syncLock)
        {
            listings.Clear();
            byId.Clear();
        }
    }

    private void OnReceiveListing(IPartyFinderListing listing, IPartyFinderListingEventArgs args)
    {
        try
        {
            var rawDesc = ChatMonitor.CleanChatText(listing.Description.TextValue);
            if (string.IsNullOrWhiteSpace(rawDesc))
                return;

            var leader = ChatMonitor.CleanChatText(listing.Name.TextValue);
            var world = listing.HomeWorld.ValueNullable?.Name.ToString() ?? string.Empty;
            var duty = listing.Duty.ValueNullable?.Name.ToString() ?? string.Empty;
            var category = listing.Category.ToString();
            if (string.IsNullOrWhiteSpace(duty))
                duty = category;

            var detection = detector.Evaluate(rawDesc);
            var isForeign = detection.ShouldTranslate;
            var slots = ExtractSlots(listing);
            var tags = ExtractTags(listing);

            PartyFinderEntry entry;
            var shouldAutoTranslate = false;

            lock (syncLock)
            {
                var nowUtc = DateTime.UtcNow;
                if (args.BatchNumber == 0 && (lastBatchNumber > 0 || (nowUtc - lastListingUtc).TotalSeconds > 1.5))
                {
                    currentRefreshId++;
                    // Drop listings older than the previous refresh so closed PFs clear out naturally
                    var minKeep = currentRefreshId - 1;
                    listings.RemoveAll(e => e.RefreshId < minKeep);
                    byId.Clear();
                    foreach (var existing in listings)
                        byId[existing.Id] = existing;
                }

                lastBatchNumber = args.BatchNumber;
                lastListingUtc = nowUtc;

                if (byId.TryGetValue(listing.Id, out var existingEntry))
                {
                    var descChanged = !string.Equals(existingEntry.Description, rawDesc, StringComparison.Ordinal);
                    existingEntry.LeaderName = leader;
                    existingEntry.WorldName = world;
                    existingEntry.DutyName = duty;
                    existingEntry.CategoryName = category;
                    existingEntry.SlotsFilled = listing.SlotsFilled;
                    existingEntry.SlotsAvailable = listing.SlotsAvailable;
                    existingEntry.Slots = slots;
                    existingEntry.Tags = tags;
                    existingEntry.Description = rawDesc;
                    existingEntry.IsForeign = isForeign;
                    existingEntry.RefreshId = currentRefreshId;
                    existingEntry.UpdatedAt = DateTime.Now;

                    if (descChanged)
                    {
                        existingEntry.TranslatedText = string.Empty;
                        existingEntry.GlossaryTranslatedText = string.Empty;
                        existingEntry.PlainTranslatedText = string.Empty;
                        existingEntry.Error = null;
                    }

                    entry = existingEntry;
                }
                else
                {
                    entry = new PartyFinderEntry
                    {
                        Id = listing.Id,
                        LeaderName = leader,
                        WorldName = world,
                        DutyName = duty,
                        CategoryName = category,
                        SlotsFilled = listing.SlotsFilled,
                        SlotsAvailable = listing.SlotsAvailable,
                        Slots = slots,
                        Tags = tags,
                        Description = rawDesc,
                        IsForeign = isForeign,
                        RefreshId = currentRefreshId,
                        UpdatedAt = DateTime.Now,
                    };

                    listings.Add(entry);
                    byId[listing.Id] = entry;

                    if (listings.Count > MaxStoredListings)
                    {
                        var removed = listings[0];
                        listings.RemoveAt(0);
                        byId.Remove(removed.Id);
                    }
                }

                if (isWindowOpen()
                    && config.PartyFinderAutoTranslate
                    && isForeign
                    && !entry.IsTranslating
                    && string.IsNullOrWhiteSpace(entry.GetDisplayTranslation(config.IncludeFfxivGlossary)))
                {
                    shouldAutoTranslate = true;
                }
            }

            if (shouldAutoTranslate)
                TranslateEntry(entry, isAuto: true);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Error capturing Party Finder listing.");
        }
    }

    public void TranslateEntry(PartyFinderEntry entry, bool isAuto = false)
    {
        if (entry.IsTranslating || string.IsNullOrWhiteSpace(entry.Description))
            return;

        entry.IsTranslating = true;
        entry.Error = null;

        var useGlossary = config.IncludeFfxivGlossary;
        var dutyContext = !string.IsNullOrWhiteSpace(entry.DutyName)
            && !string.Equals(entry.DutyName, entry.CategoryName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(entry.DutyName, "None", StringComparison.OrdinalIgnoreCase)
                ? entry.DutyName
                : null;
        var label = string.IsNullOrWhiteSpace(entry.DutyName)
            ? $"PF: {entry.LeaderName}"
            : $"PF: {entry.DutyName}";

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await translator.TranslateAsync(
                    entry.Description,
                    label,
                    overrideUseGlossary: useGlossary,
                    allowSameToken: isAuto,
                    dutyName: dutyContext);

                var isSame = string.Equals(result.Text.Trim(), "[SAME]", StringComparison.OrdinalIgnoreCase);
                if (isAuto && string.IsNullOrEmpty(result.Error)
                    && (isSame || LanguageDetector.IsEffectivelySame(entry.Description, result.Text)))
                {
                    entry.IsTranslating = false;
                    return;
                }

                var finalText = isSame ? entry.Description : result.Text;
                entry.TranslatedText = finalText;
                if (string.IsNullOrEmpty(result.Error) && !string.IsNullOrWhiteSpace(finalText))
                {
                    if (useGlossary)
                        entry.GlossaryTranslatedText = finalText;
                    else
                        entry.PlainTranslatedText = finalText;
                }

                entry.LatencyMs = result.LatencyMs;
                entry.Error = result.Error;
                entry.IsTranslating = false;
            }
            catch (Exception ex)
            {
                entry.Error = ex.Message;
                entry.IsTranslating = false;
                log.Warning(ex, "Failed to translate Party Finder listing.");
            }
        });
    }

    public void TranslateAll(IEnumerable<PartyFinderEntry> entriesToTranslate)
    {
        foreach (var entry in entriesToTranslate)
        {
            if (entry.IsTranslating)
                continue;
            if (!string.IsNullOrWhiteSpace(entry.GetDisplayTranslation(config.IncludeFfxivGlossary)))
                continue;
            TranslateEntry(entry, isAuto: false);
        }
    }

    public void Dispose()
    {
        partyFinderGui.ReceiveListing -= OnReceiveListing;
    }

    private static List<PartySlotInfo> ExtractSlots(IPartyFinderListing listing)
    {
        var count = (int)listing.SlotsAvailable;
        if (count <= 0)
            return [];

        var jobsPresent = listing.JobsPresent.ToList();
        var rawSlots = listing.Slots.ToList();
        var result = new List<PartySlotInfo>(count);

        for (var i = 0; i < count; i++)
        {
            if (i < jobsPresent.Count && jobsPresent[i].RowId != 0 && jobsPresent[i].ValueNullable is { } job)
            {
                var abbr = job.Abbreviation.ToString();
                var name = job.Name.ToString();
                var role = job.Role switch
                {
                    1 => PartySlotRole.Tank,
                    4 => PartySlotRole.Healer,
                    2 or 3 => PartySlotRole.Dps,
                    _ => PartySlotRole.Any,
                };
                result.Add(new PartySlotInfo(true, string.IsNullOrWhiteSpace(abbr) ? "?" : abbr, role, $"Filled: {name}"));
            }
            else if (i < rawSlots.Count)
            {
                result.Add(DescribeOpenSlot(rawSlots[i]));
            }
            else
            {
                result.Add(new PartySlotInfo(false, "Any", PartySlotRole.Any, "Open: Any"));
            }
        }

        return result;
    }

    private static PartySlotInfo DescribeOpenSlot(PartyFinderSlot slot)
    {
        var accepting = slot.Accepting;
        if (accepting.Count == 0)
            return new PartySlotInfo(false, "Any", PartySlotRole.Any, "Open: Any");

        var hasTank = false;
        var hasHealer = false;
        var hasMelee = false;
        var hasPhysRanged = false;
        var hasCaster = false;
        var abbrs = new List<string>(accepting.Count);

        foreach (var flag in accepting)
        {
            switch (flag)
            {
                case JobFlags.Gladiator or JobFlags.Marauder or JobFlags.Paladin or JobFlags.Warrior or JobFlags.DarkKnight or JobFlags.Gunbreaker:
                    hasTank = true;
                    break;
                case JobFlags.Conjurer or JobFlags.WhiteMage or JobFlags.Scholar or JobFlags.Astrologian or JobFlags.Sage:
                    hasHealer = true;
                    break;
                case JobFlags.Pugilist or JobFlags.Lancer or JobFlags.Rogue or JobFlags.Monk or JobFlags.Dragoon or JobFlags.Ninja or JobFlags.Samurai or JobFlags.Reaper or JobFlags.Viper:
                    hasMelee = true;
                    break;
                case JobFlags.Archer or JobFlags.Bard or JobFlags.Machinist or JobFlags.Dancer:
                    hasPhysRanged = true;
                    break;
                case JobFlags.Thaumaturge or JobFlags.Arcanist or JobFlags.BlackMage or JobFlags.Summoner or JobFlags.RedMage or JobFlags.Pictomancer or JobFlags.BlueMage or JobFlags.Beastmaster:
                    hasCaster = true;
                    break;
            }

            if (TryGetJobAbbreviation(flag, out var abbr) && !abbrs.Contains(abbr, StringComparer.Ordinal))
                abbrs.Add(abbr);
        }

        var hasDps = hasMelee || hasPhysRanged || hasCaster;
        var roleCount = (hasTank ? 1 : 0) + (hasHealer ? 1 : 0) + (hasDps ? 1 : 0);
        var role = roleCount == 1
            ? (hasTank ? PartySlotRole.Tank : hasHealer ? PartySlotRole.Healer : PartySlotRole.Dps)
            : PartySlotRole.Any;

        if (abbrs.Count is >= 1 and <= 2)
        {
            var joined = string.Join("/", abbrs);
            return new PartySlotInfo(false, joined, role, $"Open: {string.Join(", ", abbrs)}");
        }

        if (roleCount >= 3)
            return new PartySlotInfo(false, "Any", PartySlotRole.Any, "Open: Any");

        if (hasTank && !hasHealer && !hasDps)
            return new PartySlotInfo(false, "Tank", PartySlotRole.Tank, $"Open: Tank ({string.Join(", ", abbrs)})");
        if (hasHealer && !hasTank && !hasDps)
            return new PartySlotInfo(false, "Heal", PartySlotRole.Healer, $"Open: Healer ({string.Join(", ", abbrs)})");
        if (hasDps && !hasTank && !hasHealer)
        {
            var dpsSubCount = (hasMelee ? 1 : 0) + (hasPhysRanged ? 1 : 0) + (hasCaster ? 1 : 0);
            if (dpsSubCount == 1)
            {
                if (hasMelee) return new PartySlotInfo(false, "Melee", PartySlotRole.Dps, $"Open: Melee ({string.Join(", ", abbrs)})");
                if (hasPhysRanged) return new PartySlotInfo(false, "PRng", PartySlotRole.Dps, $"Open: Phys Ranged ({string.Join(", ", abbrs)})");
                return new PartySlotInfo(false, "Cast", PartySlotRole.Dps, $"Open: Caster ({string.Join(", ", abbrs)})");
            }
            return new PartySlotInfo(false, "DPS", PartySlotRole.Dps, $"Open: DPS ({string.Join(", ", abbrs)})");
        }

        return new PartySlotInfo(false, "Flex", PartySlotRole.Any, $"Open: {string.Join(", ", abbrs)}");
    }

    private static bool TryGetJobAbbreviation(JobFlags flag, out string abbr)
    {
        abbr = flag switch
        {
            JobFlags.Paladin => "PLD",
            JobFlags.Warrior => "WAR",
            JobFlags.DarkKnight => "DRK",
            JobFlags.Gunbreaker => "GNB",
            JobFlags.WhiteMage => "WHM",
            JobFlags.Scholar => "SCH",
            JobFlags.Astrologian => "AST",
            JobFlags.Sage => "SGE",
            JobFlags.Monk => "MNK",
            JobFlags.Dragoon => "DRG",
            JobFlags.Ninja => "NIN",
            JobFlags.Samurai => "SAM",
            JobFlags.Reaper => "RPR",
            JobFlags.Viper => "VPR",
            JobFlags.Bard => "BRD",
            JobFlags.Machinist => "MCH",
            JobFlags.Dancer => "DNC",
            JobFlags.BlackMage => "BLM",
            JobFlags.Summoner => "SMN",
            JobFlags.RedMage => "RDM",
            JobFlags.Pictomancer => "PCT",
            JobFlags.BlueMage => "BLU",
            JobFlags.Beastmaster => "BST",
            _ => string.Empty,
        };
        return abbr.Length > 0;
    }

    private static List<PartyFinderTag> ExtractTags(IPartyFinderListing listing)
    {
        var tags = new List<PartyFinderTag>(8);

        if (listing.Objective.HasFlag(ObjectiveFlags.Practice))
            tags.Add(new PartyFinderTag("Practice", PartyTagKind.Objective));
        if (listing.Objective.HasFlag(ObjectiveFlags.DutyCompletion))
            tags.Add(new PartyFinderTag("Duty Completion", PartyTagKind.Objective));
        if (listing.Objective.HasFlag(ObjectiveFlags.Loot))
            tags.Add(new PartyFinderTag("Loot", PartyTagKind.Objective));

        if (listing.Conditions.HasFlag(ConditionFlags.DutyComplete))
            tags.Add(new PartyFinderTag("Duty Complete", PartyTagKind.Condition));
        if (listing.Conditions.HasFlag(ConditionFlags.DutyIncomplete))
            tags.Add(new PartyFinderTag("Duty Incomplete", PartyTagKind.Condition));
        if (listing.Conditions.HasFlag(ConditionFlags.DutyCompleteWeeklyUnclaimed))
            tags.Add(new PartyFinderTag("Weekly Unclaimed", PartyTagKind.Condition));

        if (listing.SearchArea.HasFlag(SearchAreaFlags.OnePlayerPerJob))
            tags.Add(new PartyFinderTag("One Player per Job", PartyTagKind.Rule));
        if (listing.SearchArea.HasFlag(SearchAreaFlags.Private))
            tags.Add(new PartyFinderTag("Private", PartyTagKind.Rule));
        if (listing.SearchArea.HasFlag(SearchAreaFlags.World))
            tags.Add(new PartyFinderTag("World", PartyTagKind.Rule));

        if (listing.DutyFinderSettings.HasFlag(DutyFinderSettingsFlags.UnrestrictedParty))
            tags.Add(new PartyFinderTag("Unsynced", PartyTagKind.Rule));
        if (listing.DutyFinderSettings.HasFlag(DutyFinderSettingsFlags.MinimumIL))
            tags.Add(new PartyFinderTag("Min IL", PartyTagKind.Rule));
        if (listing.DutyFinderSettings.HasFlag(DutyFinderSettingsFlags.SilenceEcho))
            tags.Add(new PartyFinderTag("No Echo", PartyTagKind.Rule));

        if (listing.LootRules.HasFlag(LootRuleFlags.GreedOnly))
            tags.Add(new PartyFinderTag("Greed Only", PartyTagKind.Loot));
        if (listing.LootRules.HasFlag(LootRuleFlags.Lootmaster))
            tags.Add(new PartyFinderTag("Lootmaster", PartyTagKind.Loot));

        if (listing.BeginnersWelcome)
            tags.Add(new PartyFinderTag("Beginners Welcome", PartyTagKind.Meta));
        if (listing.MinimumItemLevel > 0)
            tags.Add(new PartyFinderTag($"iLvl {listing.MinimumItemLevel}", PartyTagKind.Meta));

        return tags;
    }
}
