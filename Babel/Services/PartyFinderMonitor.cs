using Babel.Models;
using Dalamud.Game.Gui.PartyFinder.Types;
using Dalamud.Plugin.Services;

namespace Babel.Services;

public sealed class PartyFinderMonitor : IDisposable
{
    private const int MaxStoredListings = 150;

    private readonly Configuration config;
    private readonly IPartyFinderGui partyFinderGui;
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
        IPluginLog log,
        TranslationService translator,
        LanguageDetector detector,
        Func<bool> isWindowOpen)
    {
        this.config = config;
        this.partyFinderGui = partyFinderGui;
        this.log = log;
        this.translator = translator;
        this.detector = detector;
        this.isWindowOpen = isWindowOpen;

        partyFinderGui.ReceiveListing += OnReceiveListing;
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
}
