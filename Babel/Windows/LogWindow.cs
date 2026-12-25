using System.Numerics;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class LogWindow : Window
{
    private readonly Configuration config;
    private readonly TranslationService translator;
    private readonly LocalServerManager localServer;
    private readonly Action openConfig;
    private readonly Action openLiveChat;
    private readonly object entriesLock = new();
    private readonly List<TranslationEntry> entries = [];
    private bool scrollToBottom;

    public LogWindow(Configuration config, TranslationService translator, LocalServerManager localServer, Action openConfig, Action openLiveChat)
        : base("Babel###BabelLogWindow")
    {
        this.config = config;
        this.translator = translator;
        this.localServer = localServer;
        this.openConfig = openConfig;
        this.openLiveChat = openLiveChat;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(280, 140),
            MaximumSize = new Vector2(1600, 1200),
        };
        Size = new Vector2(460, 260);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void AddEntry(TranslationEntry entry)
    {
        lock (entriesLock)
        {
            entries.Add(entry);
            var max = Math.Clamp(config.WindowMaxEntries, 20, 1000);
            if (entries.Count > max)
                entries.RemoveRange(0, entries.Count - max);
        }

        if (config.WindowAutoScroll)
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
        if (config.WindowClickThrough)
            Flags |= ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoTitleBar;

        BgAlpha = Math.Clamp(config.WindowBgAlpha, 0.1f, 1.0f);
    }

    public override void Draw()
    {
        if (!config.WindowClickThrough)
        {
            var enabled = config.Enabled;
            if (ImGui.Checkbox("Active", ref enabled))
            {
                config.Enabled = enabled;
                config.Save();
            }

            ImGui.SameLine();
            if (ImGui.SmallButton("Clear"))
                Clear();

            ImGui.SameLine();
            if (ImGui.SmallButton("Live Chat"))
                openLiveChat();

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

            DrawProgressBarIfBusy(translator);
            ImGui.Separator();
        }
        else
        {
            DrawProgressBarIfBusy(translator);
        }

        List<TranslationEntry> snapshot;
        lock (entriesLock)
            snapshot = [.. entries];

        using (var child = ImRaii.Child("##BabelLogScroll", Vector2.Zero, false))
        {
            if (child.Success)
            {
                if (snapshot.Count == 0)
                {
                    ImGui.TextDisabled("Waiting for translated messages...");
                }
                else
                {
                    for (var i = 0; i < snapshot.Count; i++)
                    {
                        DrawEntry(snapshot[i], i, config);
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

    public static void DrawProgressBarIfBusy(TranslationService translator)
    {
        var (count, label, elapsed) = translator.GetCurrentJobInfo();
        if (count <= 0)
            return;

        // Clean muted status line
        var status = count > 1
            ? $"Translating ({count} queued · {elapsed:0.0}s)  {label}"
            : $"Translating ({elapsed:0.0}s)  {label}";
        ImGui.TextDisabled(status);

        // Thin 3px indeterminate sliding bar using the user's active Dalamud theme accent
        var drawList = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        const float height = 3f;

        var trackColor = ImGui.GetColorU32(new Vector4(1f, 1f, 1f, 0.08f));
        var accentVec = ImGui.GetStyle().Colors[(int)ImGuiCol.TitleBgActive];
        // Brighten slightly so it reads cleanly against dark backgrounds
        var barColor = ImGui.GetColorU32(new Vector4(
            Math.Min(1f, accentVec.X + 0.25f),
            Math.Min(1f, accentVec.Y + 0.25f),
            Math.Min(1f, accentVec.Z + 0.25f),
            0.95f));

        drawList.AddRectFilled(pos, new Vector2(pos.X + width, pos.Y + height), trackColor, 1.5f);

        // Smooth left-to-right gliding segment
        var t = (float)(ImGui.GetTime() * 0.85 % 1.0);
        var segW = MathF.Max(36f, width * 0.28f);
        var startX = pos.X - segW + (width + segW) * t;
        var clampedStart = MathF.Max(pos.X, startX);
        var clampedEnd = MathF.Min(pos.X + width, startX + segW);

        if (clampedEnd > clampedStart)
            drawList.AddRectFilled(new Vector2(clampedStart, pos.Y), new Vector2(clampedEnd, pos.Y + height), barColor, 1.5f);

        ImGui.Dummy(new Vector2(width, height + 2f));
    }

    public static void DrawEntry(TranslationEntry entry, int id, Configuration cfg, bool interactive = true)
    {
        using var _ = ImRaii.PushId(id);

        var showOriginalLine = cfg.WindowShowOriginal && !cfg.WindowOriginalOnHoverOnly && !string.IsNullOrWhiteSpace(entry.OriginalText);

        if (cfg.WindowShowTimestamps)
        {
            ImGui.TextDisabled($"[{entry.Timestamp:HH:mm}]");
            ImGui.SameLine(0, 4);
        }

        if (!string.IsNullOrWhiteSpace(entry.ChannelTag))
        {
            ImGui.TextColored(new Vector4(0.65f, 0.78f, 0.98f, 1f), $"[{entry.ChannelTag}]");
            ImGui.SameLine(0, 4);
        }

        ImGui.TextColored(new Vector4(0.92f, 0.92f, 0.95f, 1f), $"{entry.FormatSender(cfg.WindowShowWorld)}:");
        ImGui.SameLine(0, 5);

        ImGui.PushTextWrapPos(0f);
        if (showOriginalLine)
        {
            // Line 1 (wraps cleanly to window width): original message
            ImGui.TextDisabled(entry.OriginalText);
            ImGui.PopTextWrapPos();

            // Line 2 (wraps cleanly to window width): translated message
            if (!cfg.WindowCompactMode)
                ImGui.Indent(8f);

            ImGui.PushTextWrapPos(0f);
            if (!string.IsNullOrEmpty(entry.Error))
                ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), $"Error: {entry.Error}");
            else
                ImGui.TextUnformatted(entry.TranslatedText);
            ImGui.PopTextWrapPos();

            if (!cfg.WindowCompactMode)
            {
                ImGui.Unindent(8f);
                ImGui.Spacing();
            }
        }
        else
        {
            // Single-block mode (original hidden or hover-only): translated message inline
            if (!string.IsNullOrEmpty(entry.Error))
            {
                ImGui.TextColored(new Vector4(0.95f, 0.45f, 0.45f, 1f), $"Error: {entry.Error}");
            }
            else
            {
                ImGui.TextUnformatted(entry.TranslatedText);
                if (interactive && cfg.WindowOriginalOnHoverOnly && ImGui.IsItemHovered() && !string.IsNullOrWhiteSpace(entry.OriginalText))
                    ImGui.SetTooltip(entry.OriginalText);
            }
            ImGui.PopTextWrapPos();

            if (!cfg.WindowCompactMode)
                ImGui.Spacing();
        }

        if (interactive && ImGui.BeginPopupContextItem($"entry_ctx_{id}"))
        {
            if (ImGui.MenuItem("Copy translation"))
                ImGui.SetClipboardText(entry.TranslatedText);
            if (ImGui.MenuItem("Copy original"))
                ImGui.SetClipboardText(entry.OriginalText);
            ImGui.EndPopup();
        }
    }
}
