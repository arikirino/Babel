using System.Numerics;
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
            ImGui.SetTooltip("Only show listings in languages you translate from.");

        ImGui.SameLine(0, 8);
        var autoTr = config.PartyFinderAutoTranslate;
        if (ImGui.Checkbox("Auto", ref autoTr))
        {
            config.PartyFinderAutoTranslate = autoTr;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Automatically translate foreign listings while this window is open.");

        ImGui.SameLine(0, 8);
        var glossaryOn = config.IncludeFfxivGlossary;
        if (ImGui.Checkbox("Glossary", ref glossaryOn))
        {
            config.IncludeFfxivGlossary = glossaryOn;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Use FFXIV raid & PF glossaries when translating.");

        ImGui.SameLine(0, 8);
        using (ImRaii.Disabled(visible.Count == 0))
        {
            if (ImGui.SmallButton("Translate all"))
                pfMonitor.TranslateAll(visible);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Translate all visible listings that haven't been translated yet.");

        ImGui.SameLine(0, 8);
        ImGui.SetNextItemWidth(100);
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
                ImGui.SetTooltip("Stop the local AI and free GPU memory.");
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
            ImGui.SetTooltip(entry.IsTranslating ? "Translating..." : "Translate this Party Finder description.");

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
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(entry.Description);
        ImGui.PopTextWrapPos();

        if (ImGui.BeginPopupContextItem($"pf_ctx_{entry.Id}"))
        {
            if (ImGui.MenuItem("Translate"))
                pfMonitor.TranslateEntry(entry, isAuto: false);
            if (ImGui.MenuItem("Copy original"))
                ImGui.SetClipboardText(entry.Description);
            if (hasTranslation && ImGui.MenuItem("Copy translation"))
                ImGui.SetClipboardText(displayTranslation);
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
}
