using System.Numerics;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class LiveChatWindow : Window
{
    private readonly Configuration config;
    private readonly TranslationService translator;
    private readonly LocalServerManager localServer;
    private readonly Action<ChatFeedEntry, bool> translateEntry;
    private readonly Action openConfig;
    private readonly object entriesLock = new();
    private readonly List<ChatFeedEntry> entries = [];

    private string filterText = string.Empty;
    private bool echoManual = true;
    private bool autoScroll = true;
    private bool scrollToBottom;

    public LiveChatWindow(
        Configuration config,
        TranslationService translator,
        LocalServerManager localServer,
        Action<ChatFeedEntry, bool> translateEntry,
        Action openConfig)
        : base("Babel — Live Chat###BabelLiveChatWindow")
    {
        this.config = config;
        this.translator = translator;
        this.localServer = localServer;
        this.translateEntry = translateEntry;
        this.openConfig = openConfig;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(360, 180),
            MaximumSize = new Vector2(1600, 1200),
        };
        Size = new Vector2(540, 320);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void AddEntry(ChatFeedEntry entry)
    {
        lock (entriesLock)
        {
            entries.Add(entry);
            var max = Math.Clamp(config.WindowMaxEntries, 50, 1000);
            if (entries.Count > max)
                entries.RemoveRange(0, entries.Count - max);
        }

        if (autoScroll)
            scrollToBottom = true;
    }

    public void Clear()
    {
        lock (entriesLock)
            entries.Clear();
    }

    public override void PreDraw()
    {
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoCollapse;
        BgAlpha = Math.Clamp(config.WindowBgAlpha, 0.15f, 1.0f);
    }

    public override void Draw()
    {
        // Minimal top toolbar
        var autoOn = config.Enabled;
        if (ImGui.Checkbox("Auto", ref autoOn))
        {
            config.Enabled = autoOn;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Auto-translate incoming messages on enabled channels.");

        ImGui.SameLine(0, 8);
        ImGui.SetNextItemWidth(120);
        ImGui.InputTextWithHint("##ChatFilter", "Filter...", ref filterText, 128);

        ImGui.SameLine(0, 8);
        ImGui.Checkbox("Echo", ref echoManual);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also print manual translations to /echo chat.");

        ImGui.SameLine(0, 8);
        ImGui.Checkbox("Auto-scroll", ref autoScroll);

        ImGui.SameLine(0, 8);
        if (ImGui.SmallButton("Clear"))
            Clear();

        ImGui.SameLine();
        if (ImGui.SmallButton("Settings"))
            openConfig();

        if (config.BackendMode == BackendMode.ManagedLocal && (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting))
        {
            ImGui.SameLine();
            using var stopColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f));
            if (ImGui.SmallButton("Stop AI"))
                localServer.Stop();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Stop local llama-server runtime and free VRAM.");
        }

        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();

        List<ChatFeedEntry> snapshot;
        lock (entriesLock)
            snapshot = [.. entries];

        var hasFilter = !string.IsNullOrWhiteSpace(filterText);

        using (var child = ImRaii.Child("##BabelLiveChatScroll", Vector2.Zero, false))
        {
            if (child.Success)
            {
                if (snapshot.Count == 0)
                {
                    ImGui.TextDisabled("Listening for player chat messages...");
                }
                else
                {
                    for (var i = 0; i < snapshot.Count; i++)
                    {
                        var entry = snapshot[i];
                        if (hasFilter
                            && !entry.OriginalText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                            && !entry.TranslatedText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                            && !entry.SenderName.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                            && !entry.ChannelTag.Contains(filterText, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        DrawRow(entry);
                    }
                }

                if (scrollToBottom)
                {
                    ImGui.SetScrollHereY(1.0f);
                    scrollToBottom = false;
                }
            }
        }
    }

    private void DrawRow(ChatFeedEntry entry)
    {
        using var _ = ImRaii.PushId((int)(entry.Id & 0x7FFFFFFF));

        var hasTranslation = !string.IsNullOrWhiteSpace(entry.TranslatedText);

        // Small fixed-width translate button on the left so timestamps stay aligned
        using (ImRaii.Disabled(entry.IsTranslating))
        {
            var btnLabel = entry.IsTranslating ? ".." : (hasTranslation ? "Re" : "T");
            using var color = hasTranslation
                ? ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.18f, 0.36f, 0.24f, 0.75f))
                : ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.22f, 0.25f, 0.34f, 0.80f));

            using var pad = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, 1));
            if (ImGui.Button($"{btnLabel}##tr", new Vector2(24, 0)))
                translateEntry(entry, echoManual);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(entry.IsTranslating ? "Translating..." : "Translate this message");

        ImGui.SameLine(0, 6);

        if (config.WindowShowTimestamps)
        {
            ImGui.TextDisabled($"[{entry.Timestamp:HH:mm}]");
            ImGui.SameLine(0, 4);
        }

        if (!string.IsNullOrWhiteSpace(entry.ChannelTag))
        {
            ImGui.TextColored(new Vector4(0.65f, 0.78f, 0.98f, 1f), $"[{entry.ChannelTag}]");
            ImGui.SameLine(0, 4);
        }

        ImGui.TextColored(new Vector4(0.92f, 0.92f, 0.95f, 1f), $"{entry.FormatSender(config.WindowShowWorld)}:");
        ImGui.SameLine(0, 5);

        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted(entry.OriginalText);
        ImGui.PopTextWrapPos();

        if (ImGui.BeginPopupContextItem($"live_ctx_{entry.Id}"))
        {
            if (ImGui.MenuItem("Translate"))
                translateEntry(entry, echoManual);
            if (ImGui.MenuItem("Copy original"))
                ImGui.SetClipboardText(entry.OriginalText);
            if (hasTranslation && ImGui.MenuItem("Copy translation"))
                ImGui.SetClipboardText(entry.TranslatedText);
            ImGui.EndPopup();
        }

        if (entry.IsTranslating)
        {
            ImGui.Indent(28f);
            ImGui.TextDisabled("Translating...");
            ImGui.Unindent(28f);
        }
        else if (!string.IsNullOrEmpty(entry.Error))
        {
            ImGui.Indent(28f);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), $"Error: {entry.Error}");
            ImGui.PopTextWrapPos();
            ImGui.Unindent(28f);
        }
        else if (hasTranslation)
        {
            ImGui.Indent(28f);
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.74f, 1f), entry.TranslatedText);
            ImGui.PopTextWrapPos();
            ImGui.Unindent(28f);
        }
    }
}
