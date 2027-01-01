using System.Numerics;
using System.Text;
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
    private readonly ChatSender chatSender;
    private readonly Action<ChatFeedEntry, bool> translateEntry;
    private readonly Action openConfig;
    private readonly Action<string, Action?> openGlossaryQuickAdd;
    private readonly object entriesLock = new();
    private readonly List<ChatFeedEntry> entries = [];

    private string filterText = string.Empty;
    private bool scrollToBottom;
    private DateTime copiedUntilUtc = DateTime.MinValue;

    // Bottom quick compose state
    private string composeInput = string.Empty;
    private string composeOutput = string.Empty;
    private string composeStatus = string.Empty;
    private bool composeStatusIsError;
    private bool isComposing;

    public LiveChatWindow(
        Configuration config,
        TranslationService translator,
        LocalServerManager localServer,
        ChatSender chatSender,
        Action<ChatFeedEntry, bool> translateEntry,
        Action openConfig,
        Action<string, Action?> openGlossaryQuickAdd)
        : base("Babel - Live Chat###BabelLiveChatWindow")
    {
        this.config = config;
        this.translator = translator;
        this.localServer = localServer;
        this.chatSender = chatSender;
        this.translateEntry = translateEntry;
        this.openConfig = openConfig;
        this.openGlossaryQuickAdd = openGlossaryQuickAdd;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(400, 200),
            MaximumSize = new Vector2(1600, 1200),
        };
        Size = new Vector2(560, 360);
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

        if (config.LiveChatAutoScroll)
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
        List<ChatFeedEntry> snapshot;
        lock (entriesLock)
            snapshot = [.. entries];

        var visible = FilterEntries(snapshot);

        DrawToolbar(visible);
        DrawLocalAiNoticeIfNeeded();
        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();

        var lineH = ImGui.GetTextLineHeightWithSpacing();
        var frameH = ImGui.GetFrameHeightWithSpacing();
        var composeHeight = 0f;
        if (config.LiveChatShowComposeBar)
        {
            composeHeight = frameH + 8f;
            if (!string.IsNullOrEmpty(composeOutput))
            {
                var approxLines = Math.Clamp((int)MathF.Ceiling(composeOutput.Length / 48f), 1, 4);
                composeHeight += lineH * approxLines + frameH + 10f;
            }
            else if (!string.IsNullOrEmpty(composeStatus))
            {
                composeHeight += lineH + 6f;
            }
        }

        using (var child = ImRaii.Child("##BabelLiveChatScroll", new Vector2(0, -composeHeight), false))
        {
            if (child.Success)
            {
                if (snapshot.Count == 0)
                {
                    ImGui.TextDisabled("Listening for player chat...");
                }
                else if (visible.Count == 0)
                {
                    ImGui.TextDisabled("No messages match your filter.");
                }
                else
                {
                    for (var i = 0; i < visible.Count; i++)
                        DrawRow(visible[i]);
                }

                if (scrollToBottom)
                {
                    ImGui.SetScrollHereY(1.0f);
                    scrollToBottom = false;
                }
            }
        }

        if (config.LiveChatShowComposeBar)
        {
            ImGui.Separator();
            DrawComposeBar();
        }
    }

    private List<ChatFeedEntry> FilterEntries(List<ChatFeedEntry> snapshot)
    {
        if (string.IsNullOrWhiteSpace(filterText))
            return snapshot;

        var result = new List<ChatFeedEntry>(snapshot.Count);
        foreach (var entry in snapshot)
        {
            if (entry.OriginalText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                || entry.TranslatedText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                || entry.GlossaryTranslatedText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                || entry.PlainTranslatedText.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                || entry.SenderName.Contains(filterText, StringComparison.OrdinalIgnoreCase)
                || entry.ChannelTag.Contains(filterText, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(entry);
            }
        }

        return result;
    }

    private void DrawToolbar(List<ChatFeedEntry> visible)
    {
        var autoOn = config.Enabled;
        if (ImGui.Checkbox("Auto", ref autoOn))
        {
            config.Enabled = autoOn;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Auto-translate incoming chat");

        ImGui.SameLine(0, 8);
        var replace = config.WindowReplaceOriginal;
        if (ImGui.Checkbox("Replace", ref replace))
        {
            config.WindowReplaceOriginal = replace;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Replace original with translation");

        ImGui.SameLine(0, 8);
        var echo = config.LiveChatEchoManual;
        if (ImGui.Checkbox("Echo", ref echo))
        {
            config.LiveChatEchoManual = echo;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also print to /echo");

        ImGui.SameLine(0, 8);
        var compose = config.LiveChatShowComposeBar;
        if (ImGui.Checkbox("Type", ref compose))
        {
            config.LiveChatShowComposeBar = compose;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show reply bar at bottom");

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
        ImGui.SetNextItemWidth(100);
        ImGui.InputTextWithHint("##ChatFilter", "Filter...", ref filterText, 128);

        ImGui.SameLine(0, 6);
        if (ImGui.Button("Clear"))
            Clear();

        if (config.DeveloperMode)
        {
            ImGui.SameLine(0, 4);
            var justCopied = DateTime.UtcNow < copiedUntilUtc;
            using (ImRaii.Disabled(visible.Count == 0))
            {
                if (ImGui.Button(justCopied ? "Copied##ChatCopyAll" : "Copy all##ChatCopyAll"))
                {
                    ImGui.SetClipboardText(FormatEntriesForCopy(visible));
                    copiedUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
                }
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Copy visible chat, raw and translated");
        }

        ImGui.SameLine(0, 4);
        if (ImGui.Button("Settings"))
            openConfig();

        if (config.BackendMode == BackendMode.ManagedLocal
            && (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting))
        {
            ImGui.SameLine(0, 4);
            using var stopColor = ImRaii.PushColor(ImGuiCol.Button, new Vector4(0.55f, 0.20f, 0.20f, 0.85f));
            if (ImGui.Button("Stop AI"))
                localServer.Stop();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Frees GPU memory");
        }
    }

    private void DrawLocalAiNoticeIfNeeded()
    {
        if (config.BackendMode != BackendMode.ManagedLocal)
            return;

        if (localServer.IsDownloading)
        {
            ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-1, 0), localServer.DownloadLabel);
            return;
        }

        if (!localServer.HasRuntime || !localServer.HasActiveModel())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(new Vector4(0.95f, 0.78f, 0.40f, 1f), "Local AI isn't downloaded yet.");
            ImGui.SameLine(0, 8);
            if (ImGui.Button("Set up now"))
                _ = localServer.SetupAndStartAsync(ModelPresets.GetLocalPreset(config.SelectedLocalPresetId));
            ImGui.SameLine(0, 6);
            if (ImGui.Button("Model settings"))
                openConfig();
            return;
        }

        if (localServer.State == LocalServerState.Stopped && !config.AutoStartLocalServer)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Local AI is stopped.");
            ImGui.SameLine(0, 8);
            if (ImGui.Button("Start AI"))
                _ = localServer.StartAsync();
        }
    }

    private void DrawComposeBar()
    {
        var target = config.ComposeTargetLanguage;
        ImGui.SetNextItemWidth(62f);
        if (ConfigWindow.DrawTargetLanguageCombo("##LiveComposeTarget", ref target, shortLabels: true))
        {
            config.ComposeTargetLanguage = target;
            config.Save();
        }

        ImGui.SameLine(0, 4);
        ImGui.SetNextItemWidth(-46f);
        var enterPressed = ImGui.InputTextWithHint(
            "##LiveComposeInput",
            $"Type to translate to {target}...",
            ref composeInput,
            512,
            ImGuiInputTextFlags.EnterReturnsTrue);

        ImGui.SameLine(0, 4);
        using (ImRaii.Disabled(isComposing || string.IsNullOrWhiteSpace(composeInput)))
        {
            if ((ImGui.Button(isComposing ? ".." : "Go", new Vector2(-1, 0)) || enterPressed)
                && !isComposing
                && !string.IsNullOrWhiteSpace(composeInput))
            {
                var inputCopy = composeInput;
                var targetCopy = config.ComposeTargetLanguage;
                isComposing = true;
                composeOutput = string.Empty;
                composeStatus = string.Empty;
                composeStatusIsError = false;

                _ = Task.Run(async () =>
                {
                    var res = await translator.TranslateAsync(inputCopy, $"Compose → {targetCopy}", overrideTargetLanguage: targetCopy, allowSameToken: false);
                    if (!string.IsNullOrEmpty(res.Error))
                    {
                        composeStatus = res.Error;
                        composeStatusIsError = true;
                    }
                    else
                    {
                        composeOutput = res.Text;
                        translator.RecordOutgoing(inputCopy.Trim(), res.Text, targetCopy);
                    }
                    isComposing = false;
                });
            }
        }

        if (!string.IsNullOrEmpty(composeOutput))
        {
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.74f, 1f), composeOutput);
            ImGui.PopTextWrapPos();

            if (ImGui.Button("Copy##lc"))
            {
                ImGui.SetClipboardText(composeOutput);
                composeStatus = "Copied.";
                composeStatusIsError = false;
            }

            ImGui.SameLine(0, 6);
            var cmd = config.ComposeChannelCommand;
            ImGui.SetNextItemWidth(96f);
            if (ConfigWindow.DrawSendChannelCombo("##LiveSendCh", ref cmd))
            {
                config.ComposeChannelCommand = cmd;
                config.Save();
            }

            ImGui.SameLine(0, 6);
            if (ImGui.Button("Send##lc"))
            {
                var lineCopy = composeOutput;
                var cmdCopy = config.ComposeChannelCommand;
                _ = Task.Run(async () =>
                {
                    var (ok, msg) = await chatSender.SendAsync(cmdCopy, lineCopy);
                    composeStatus = msg;
                    composeStatusIsError = !ok;
                });
            }

            ImGui.SameLine(0, 6);
            if (ImGui.Button("Clear##lc"))
            {
                composeInput = string.Empty;
                composeOutput = string.Empty;
                composeStatus = string.Empty;
            }

            if (!string.IsNullOrEmpty(composeStatus))
            {
                ImGui.SameLine(0, 10);
                ImGui.TextColored(composeStatusIsError ? new Vector4(0.95f, 0.45f, 0.45f, 1f) : new Vector4(0.65f, 0.65f, 0.70f, 1f), composeStatus);
            }
        }
        else if (!string.IsNullOrEmpty(composeStatus))
        {
            ImGui.TextColored(composeStatusIsError ? new Vector4(0.95f, 0.45f, 0.45f, 1f) : new Vector4(0.65f, 0.65f, 0.70f, 1f), composeStatus);
        }
    }

    private void DrawRow(ChatFeedEntry entry)
    {
        using var _ = ImRaii.PushId((int)(entry.Id & 0x7FFFFFFF));

        var glossaryEnabled = config.IncludeFfxivGlossary;
        var displayTranslation = entry.GetDisplayTranslation(glossaryEnabled);
        var hasTranslation = !string.IsNullOrWhiteSpace(displayTranslation);
        var showingGlossary = entry.IsShowingGlossaryTranslation(glossaryEnabled);
        var hasSavedGlossary = entry.HasGlossaryTranslation;
        var replaceInline = config.WindowReplaceOriginal && hasTranslation;

        using (ImRaii.Disabled(entry.IsTranslating))
        {
            var btnLabel = entry.IsTranslating ? ".." : (hasTranslation ? "Re" : "T");
            var btnColor = hasTranslation
                ? (showingGlossary
                    ? new Vector4(0.30f, 0.24f, 0.52f, 0.85f)
                    : new Vector4(0.18f, 0.36f, 0.24f, 0.75f))
                : new Vector4(0.22f, 0.25f, 0.34f, 0.80f);
            using var color = ImRaii.PushColor(ImGuiCol.Button, btnColor);

            using var pad = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(0, 1));
            if (ImGui.Button($"{btnLabel}##tr", new Vector2(24, 0)))
                translateEntry(entry, config.LiveChatEchoManual);
        }

        if (ImGui.IsItemHovered())
        {
            var tip = entry.IsTranslating
                ? "Translating..."
                : !glossaryEnabled && hasSavedGlossary && !hasTranslation
                    ? "Translate without glossary (has a saved glossary translation)"
                    : glossaryEnabled
                        ? "Translate this message (with glossary)"
                        : "Translate this message (without glossary)";
            ImGui.SetTooltip(tip);
        }

        ImGui.SameLine(0, 6);

        if (entry.IsMacroBatch)
        {
            ImGui.TextColored(new Vector4(0.95f, 0.78f, 0.40f, 1f), "[Macro]");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Combined {entry.MacroLineCount}-line macro");
            ImGui.SameLine(0, 4);
        }

        if (hasSavedGlossary)
        {
            var tagColor = showingGlossary
                ? new Vector4(0.71f, 0.61f, 1.0f, 1.0f)
                : new Vector4(0.71f, 0.61f, 1.0f, 0.58f);
            ImGui.TextColored(tagColor, "[G]");
            if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(showingGlossary
                    ? "Translated with glossary"
                    : "Saved glossary translation (turn on Glossary)");
            }
            ImGui.SameLine(0, 4);
        }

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
        if (replaceInline)
        {
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.74f, 1f), displayTranslation);
            if (config.WindowOriginalOnHoverOnly && ImGui.IsItemHovered())
                ImGui.SetTooltip(entry.OriginalText);
        }
        else
        {
            ImGui.TextUnformatted(entry.OriginalText);
        }
        ImGui.PopTextWrapPos();

        if (ImGui.BeginPopupContextItem($"live_ctx_{entry.Id}"))
        {
            if (ImGui.MenuItem("Translate"))
                translateEntry(entry, config.LiveChatEchoManual);
            if (ImGui.MenuItem("Copy original"))
                ImGui.SetClipboardText(entry.OriginalText);
            if (hasTranslation && ImGui.MenuItem("Copy translation"))
                ImGui.SetClipboardText(displayTranslation);
            if (config.DeveloperMode && ImGui.MenuItem("Copy entry"))
                ImGui.SetClipboardText(FormatSingleEntry(entry));
            ImGui.Separator();
            if (ImGui.MenuItem("Add term to Glossary..."))
                openGlossaryQuickAdd(entry.OriginalText, () => translateEntry(entry, config.LiveChatEchoManual));
            ImGui.EndPopup();
        }

        if (replaceInline)
            return;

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
            ImGui.TextColored(new Vector4(0.65f, 0.90f, 0.74f, 1f), displayTranslation);
            ImGui.PopTextWrapPos();
            ImGui.Unindent(28f);
        }
    }

    private string FormatEntriesForCopy(IReadOnlyList<ChatFeedEntry> list)
    {
        var sb = new StringBuilder();
        var glossaryOn = config.IncludeFfxivGlossary;
        sb.AppendLine($"Babel Live Chat ({list.Count} {(list.Count == 1 ? "message" : "messages")}, Glossary: {(glossaryOn ? "On" : "Off")}, Target: {config.TargetLanguage})");
        sb.AppendLine("---");

        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0)
                sb.AppendLine();
            AppendEntry(sb, list[i], glossaryOn);
        }

        return sb.ToString().TrimEnd();
    }

    private string FormatSingleEntry(ChatFeedEntry entry)
    {
        var sb = new StringBuilder();
        AppendEntry(sb, entry, config.IncludeFfxivGlossary);
        return sb.ToString().TrimEnd();
    }

    private static void AppendEntry(StringBuilder sb, ChatFeedEntry entry, bool glossaryEnabled)
    {
        sb.Append($"[{entry.Timestamp:HH:mm:ss}]");
        if (!string.IsNullOrWhiteSpace(entry.ChannelTag))
            sb.Append($" [{entry.ChannelTag}]");
        if (entry.IsMacroBatch)
            sb.Append($" [Macro ({entry.MacroLineCount} lines)]");
        if (entry.IsShowingGlossaryTranslation(glossaryEnabled))
            sb.Append(" [G]");
        sb.AppendLine($" {entry.FormatSender(includeWorld: true)}");
        sb.AppendLine($"Raw: {entry.OriginalText}");

        var displayTranslation = entry.GetDisplayTranslation(glossaryEnabled);
        if (!string.IsNullOrEmpty(entry.Error))
            sb.AppendLine($"Error: {entry.Error}");
        else if (!string.IsNullOrWhiteSpace(displayTranslation))
            sb.AppendLine($"Translated: {displayTranslation}");
        else
            sb.AppendLine("Translated: (not translated)");
    }
}
