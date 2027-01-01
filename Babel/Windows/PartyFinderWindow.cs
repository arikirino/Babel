using System.Numerics;
using System.Text;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class PartyFinderWindow : Window
{
    private readonly Configuration config;
    private readonly PartyFinderMonitor pfMonitor;
    private readonly TranslationService translator;
    private readonly LocalServerManager localServer;
    private readonly Action openConfig;
    private readonly Action<string, Action?> openGlossaryQuickAdd;

    private string filterText = string.Empty;
    private DateTime copiedUntilUtc = DateTime.MinValue;

    public PartyFinderWindow(
        Configuration config,
        PartyFinderMonitor pfMonitor,
        TranslationService translator,
        LocalServerManager localServer,
        Action openConfig,
        Action<string, Action?> openGlossaryQuickAdd)
        : base("Babel - Party Finder###BabelPfWindow")
    {
        this.config = config;
        this.pfMonitor = pfMonitor;
        this.translator = translator;
        this.localServer = localServer;
        this.openConfig = openConfig;
        this.openGlossaryQuickAdd = openGlossaryQuickAdd;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(420, 240),
            MaximumSize = new Vector2(1600, 1200),
        };
        Size = new Vector2(600, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse;
        BgAlpha = Math.Clamp(config.WindowBgAlpha, 0.15f, 1.0f);
    }

    public override void Draw()
    {
        var snapshot = pfMonitor.GetSnapshot();
        var visible = FilterEntries(snapshot);

        DrawToolbar(visible);
        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();

        using var child = ImRaii.Child("##BabelPfScroll", new Vector2(0, 0), false);
        if (!child.Success)
            return;

        if (snapshot.Count == 0)
        {
            ImGui.TextDisabled("Open Party Finder in-game to see listings here.");
            return;
        }

        if (visible.Count == 0)
        {
            ImGui.TextDisabled(config.PartyFinderForeignOnly
                ? "No foreign Party Finder descriptions matched right now."
                : "No listings match your filter.");
            return;
        }

        for (var i = 0; i < visible.Count; i++)
        {
            DrawRow(visible[i]);
            if (i + 1 < visible.Count)
                ImGui.Separator();
        }
    }

    private List<PartyFinderEntry> FilterEntries(List<PartyFinderEntry> snapshot)
    {
        var hasFilter = !string.IsNullOrWhiteSpace(filterText);
        var result = new List<PartyFinderEntry>(snapshot.Count);

        foreach (var entry in snapshot)
        {
            if (config.PartyFinderForeignOnly && !entry.IsForeign)
                continue;

            if (hasFilter
                && !entry.DutyName.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                && !entry.LeaderName.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                && !entry.Description.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                && !entry.TranslatedText.Contains(filterText, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(entry);
        }

        return result;
    }

    private void DrawToolbar(List<PartyFinderEntry> visible)
    {
        var foreignOnly = config.PartyFinderForeignOnly;
        if (ImGui.Checkbox("Foreign only", ref foreignOnly))
        {
            config.PartyFinderForeignOnly = foreignOnly;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide listings in your language");

        ImGui.SameLine(0, 8);
        var autoTr = config.PartyFinderAutoTranslate;
        if (ImGui.Checkbox("Auto", ref autoTr))
        {
            config.PartyFinderAutoTranslate = autoTr;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Auto-translate while window is open");

        ImGui.SameLine(0, 8);
        var glossaryOn = config.IncludeFfxivGlossary;
        if (ImGui.Checkbox("Glossary", ref glossaryOn))
        {
            config.IncludeFfxivGlossary = glossaryOn;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Use FFXIV and custom glossaries");

        ImGui.SameLine(0, 8);
        var showParty = config.PartyFinderShowPartyStatus;
        if (ImGui.Checkbox("Party", ref showParty))
        {
            config.PartyFinderShowPartyStatus = showParty;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show filled and open party slots");

        ImGui.SameLine(0, 8);
        var showTags = config.PartyFinderShowTags;
        if (ImGui.Checkbox("Tags", ref showTags))
        {
            config.PartyFinderShowTags = showTags;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show PF tags (Practice, Duty Complete, Min iLvl, etc.)");

        using (ImRaii.Disabled(visible.Count == 0))
        {
            if (ImGui.SmallButton("Translate all"))
                pfMonitor.TranslateAll(visible);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Translate all untranslated listings");

        if (config.DeveloperMode)
        {
            ImGui.SameLine(0, 6);
            var justCopied = DateTime.UtcNow < copiedUntilUtc;
            using (ImRaii.Disabled(visible.Count == 0))
            {
                if (ImGui.SmallButton(justCopied ? "Copied##PfCopyAll" : "Copy all##PfCopyAll"))
                {
                    ImGui.SetClipboardText(FormatEntriesForCopy(visible));
                    copiedUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Copy visible listings, raw and translated");
        }

        ImGui.SameLine(0, 8);
        ImGui.SetNextItemWidth(160);
        ImGui.InputTextWithHint("##PfFilter", "Filter...", ref filterText, 128);

        ImGui.SameLine(0, 6);
        if (ImGui.SmallButton("Clear"))
            pfMonitor.Clear();

        ImGui.SameLine(0, 4);
        if (ImGui.SmallButton("Settings"))
            openConfig();

        if (config.BackendMode == BackendMode.ManagedLocal
            && (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting))
        {
            ImGui.SameLine(0, 4);
            using var stopColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f));
            if (ImGui.SmallButton("Stop AI"))
                localServer.Stop();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Frees GPU memory");
        }
    }

    private void DrawRow(PartyFinderEntry entry)
    {
        using var _ = ImRaii.PushId((int)(entry.Id & 0x7FFFFFFF));

        var glossaryEnabled = config.IncludeFfxivGlossary;
        var displayTranslation = entry.GetDisplayTranslation(glossaryEnabled);
        var hasTranslation = !string.IsNullOrWhiteSpace(displayTranslation);

        using (ImRaii.Disabled(entry.IsTranslating))
        {
            var btnLabel = entry.IsTranslating ? ".." : (hasTranslation ? "Re" : "T");
            var btnColor = hasTranslation
                ? new Vector4(0.30f, 0.24f, 0.52f, 0.85f)
                : new Vector4(0.22f, 0.25f, 0.34f, 0.80f);
            using var color = ImRaii.PushColor(ImGuiCol.Button, btnColor);
            using var pad = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, 1));
            if (ImGui.Button($"{btnLabel}##pftr", new Vector2(24, 0)))
                pfMonitor.TranslateEntry(entry, isAuto: false);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(entry.IsTranslating ? "Translating..." : "Translate listing");

        ImGui.SameLine(0, 4);
        using (ImRaii.Disabled(entry.Id == 0))
        {
            using var openColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.20f, 0.32f, 0.44f, 0.85f));
            using var openPad = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(6, 1));
            if (ImGui.Button("Open PF##pfopen"))
                pfMonitor.OpenListing(entry.Id);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Open this listing directly in Party Finder");

        ImGui.SameLine(0, 6);
        ImGui.TextColored(new Vector4(0.65f, 0.78f, 0.98f, 1f), $"[{entry.DutyName}]");
        ImGui.SameLine(0, 6);
        ImGui.TextColored(new Vector4(0.92f, 0.92f, 0.95f, 1f), entry.FormatLeader(config.WindowShowWorld));
        if (entry.SlotsAvailable > 0)
        {
            ImGui.SameLine(0, 6);
            ImGui.TextDisabled($"({entry.SlotsFilled}/{entry.SlotsAvailable})");
        }

        ImGui.Indent(30f);

        if (config.PartyFinderShowPartyStatus && entry.Slots.Count > 0)
            DrawPartySlots(entry.Slots);

        if (config.PartyFinderShowTags && entry.Tags.Count > 0)
            DrawTags(entry.Tags);

        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(entry.Description);
        ImGui.PopTextWrapPos();

        if (ImGui.BeginPopupContextItem($"pf_ctx_{entry.Id}"))
        {
            if (entry.Id != 0 && ImGui.MenuItem("Open PF"))
                pfMonitor.OpenListing(entry.Id);
            if (ImGui.MenuItem("Translate"))
                pfMonitor.TranslateEntry(entry, isAuto: false);
            if (ImGui.MenuItem("Copy original"))
                ImGui.SetClipboardText(entry.Description);
            if (hasTranslation && ImGui.MenuItem("Copy translation"))
                ImGui.SetClipboardText(displayTranslation);
            if (config.DeveloperMode && ImGui.MenuItem("Copy entry"))
                ImGui.SetClipboardText(FormatSingleEntry(entry));
            ImGui.Separator();
            if (ImGui.MenuItem("Add term to Glossary..."))
                openGlossaryQuickAdd(entry.Description, () => pfMonitor.TranslateEntry(entry, isAuto: false));
            ImGui.EndPopup();
        }

        if (entry.IsTranslating)
        {
            ImGui.TextDisabled("Translating...");
        }
        else if (!string.IsNullOrEmpty(entry.Error))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), $"Error: {entry.Error}");
            ImGui.PopTextWrapPos();
        }
        else if (hasTranslation)
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.74f, 1f), displayTranslation);
            ImGui.PopTextWrapPos();
        }

        ImGui.Unindent(30f);
    }

    private static void DrawPartySlots(List<PartySlotInfo> slots)
    {
        var drawList = ImGui.GetWindowDrawList();
        var maxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        const float padX = 5f;
        const float padY = 1f;
        const float gapX = 4f;
        var lineHeight = ImGui.GetTextLineHeight() + padY * 2f;

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            var textSize = ImGui.CalcTextSize(slot.Label);
            var chipWidth = MathF.Max(30f, textSize.X + padX * 2f);

            if (i > 0)
            {
                ImGui.SameLine(0, gapX);
                if (ImGui.GetCursorScreenPos().X + chipWidth > maxX)
                    ImGui.NewLine();
            }

            var pos = ImGui.GetCursorScreenPos();
            var end = new Vector2(pos.X + chipWidth, pos.Y + lineHeight);

            var (bgCol, borderCol, textCol) = GetSlotColors(slot.Role, slot.IsFilled);
            drawList.AddRectFilled(pos, end, bgCol, 3f);
            drawList.AddRect(pos, end, borderCol, 3f);

            var textPos = new Vector2(pos.X + (chipWidth - textSize.X) * 0.5f, pos.Y + padY);
            drawList.AddText(textPos, textCol, slot.Label);

            ImGui.Dummy(new Vector2(chipWidth, lineHeight));
            if (ImGui.IsItemHovered() && !string.IsNullOrEmpty(slot.Tooltip))
                ImGui.SetTooltip(slot.Tooltip);
        }
    }

    private static void DrawTags(List<PartyFinderTag> tags)
    {
        var maxX = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;

        for (var i = 0; i < tags.Count; i++)
        {
            var tag = tags[i];
            var label = $"[{tag.Text}]";
            var width = ImGui.CalcTextSize(label).X;

            if (i > 0)
            {
                ImGui.SameLine(0, 6);
                if (ImGui.GetCursorScreenPos().X + width > maxX)
                    ImGui.NewLine();
            }

            ImGui.TextColored(GetTagColor(tag.Kind), label);
        }
    }

    private static (uint Bg, uint Border, uint Text) GetSlotColors(PartySlotRole role, bool isFilled)
    {
        var baseRgb = role switch
        {
            PartySlotRole.Tank => new Vector3(0.24f, 0.44f, 0.78f),
            PartySlotRole.Healer => new Vector3(0.24f, 0.62f, 0.36f),
            PartySlotRole.Dps => new Vector3(0.72f, 0.28f, 0.30f),
            _ => new Vector3(0.45f, 0.46f, 0.52f),
        };

        if (isFilled)
        {
            var bg = ImGui.ColorConvertFloat4ToU32(new Vector4(baseRgb.X * 0.75f, baseRgb.Y * 0.75f, baseRgb.Z * 0.75f, 0.85f));
            var border = ImGui.ColorConvertFloat4ToU32(new Vector4(baseRgb.X, baseRgb.Y, baseRgb.Z, 0.95f));
            var text = ImGui.ColorConvertFloat4ToU32(new Vector4(0.96f, 0.97f, 0.99f, 1f));
            return (bg, border, text);
        }
        else
        {
            var bg = ImGui.ColorConvertFloat4ToU32(new Vector4(baseRgb.X * 0.30f, baseRgb.Y * 0.30f, baseRgb.Z * 0.30f, 0.35f));
            var border = ImGui.ColorConvertFloat4ToU32(new Vector4(baseRgb.X * 0.80f, baseRgb.Y * 0.80f, baseRgb.Z * 0.80f, 0.60f));
            var text = ImGui.ColorConvertFloat4ToU32(new Vector4(0.76f, 0.78f, 0.82f, 0.90f));
            return (bg, border, text);
        }
    }

    private static Vector4 GetTagColor(PartyTagKind kind) => kind switch
    {
        PartyTagKind.Objective => new Vector4(0.56f, 0.86f, 0.74f, 1f),
        PartyTagKind.Condition => new Vector4(0.95f, 0.82f, 0.48f, 1f),
        PartyTagKind.Loot => new Vector4(0.80f, 0.70f, 0.96f, 1f),
        PartyTagKind.Meta => new Vector4(0.68f, 0.84f, 0.96f, 1f),
        _ => new Vector4(0.74f, 0.76f, 0.82f, 1f),
    };

    private string FormatEntriesForCopy(IReadOnlyList<PartyFinderEntry> list)
    {
        var sb = new StringBuilder();
        var glossaryOn = config.IncludeFfxivGlossary;
        sb.AppendLine($"Babel Party Finder ({list.Count} {(list.Count == 1 ? "listing" : "listings")}, Glossary: {(glossaryOn ? "On" : "Off")}, Target: {config.TargetLanguage})");
        sb.AppendLine("---");

        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0)
                sb.AppendLine();
            AppendEntry(sb, list[i], glossaryOn, i + 1);
        }

        return sb.ToString().TrimEnd();
    }

    private string FormatSingleEntry(PartyFinderEntry entry)
    {
        var sb = new StringBuilder();
        AppendEntry(sb, entry, config.IncludeFfxivGlossary, index: null);
        return sb.ToString().TrimEnd();
    }

    private static void AppendEntry(StringBuilder sb, PartyFinderEntry entry, bool glossaryEnabled, int? index)
    {
        if (index.HasValue)
            sb.Append($"[{index.Value}] ");

        sb.Append(string.IsNullOrWhiteSpace(entry.DutyName) ? "Party Finder" : entry.DutyName);
        if (!string.IsNullOrWhiteSpace(entry.CategoryName)
            && !string.Equals(entry.CategoryName, entry.DutyName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(entry.CategoryName, "None", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append($" ({entry.CategoryName})");
        }

        sb.Append($" | {entry.FormatLeader(includeWorld: true)}");
        if (entry.SlotsAvailable > 0)
            sb.Append($" ({entry.SlotsFilled}/{entry.SlotsAvailable})");
        sb.AppendLine();

        if (entry.Slots.Count > 0)
            sb.AppendLine($"Party: {string.Join(", ", entry.Slots.Select(s => s.IsFilled ? s.Label : $"[{s.Label}]"))}");

        if (entry.Tags.Count > 0)
            sb.AppendLine($"Tags: {string.Join(", ", entry.Tags.Select(t => t.Text))}");

        sb.AppendLine($"Raw: {entry.Description}");

        var displayTranslation = entry.GetDisplayTranslation(glossaryEnabled);
        if (!string.IsNullOrEmpty(entry.Error))
            sb.AppendLine($"Error: {entry.Error}");
        else if (!string.IsNullOrWhiteSpace(displayTranslation))
            sb.AppendLine($"Translated: {displayTranslation}");
        else
            sb.AppendLine("Translated: (not translated)");
    }
}
