using System.Numerics;
using Babel.Models;
using Babel.Services;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace Babel.Windows;

public sealed class ConfigWindow : Window
{
    private enum NavPage
    {
        Translate,
        Languages,
        Channels,
        Output,
        Model,
    }

    private static readonly (NavPage Page, string Label, bool SeparatorAfter)[] NavItems =
    [
        (NavPage.Translate, "Translate", true),
        (NavPage.Languages, "Languages", false),
        (NavPage.Channels, "Channels", false),
        (NavPage.Output, "Output", false),
        (NavPage.Model, "Model", false),
    ];

    private static readonly TranslationEntry PreviewEntry = new()
    {
        Timestamp = DateTime.Now,
        ChannelType = XivChatType.Party,
        ChannelTag = "Party",
        SenderName = "Y'shtola Rhul",
        SenderWorld = "Tonberry",
        OriginalText = "よろしくお願いします！基本散開で大丈夫ですか？",
        TranslatedText = "Hey! Standard spread okay?",
        LatencyMs = 140,
    };

    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Amber = new(0.95f, 0.78f, 0.40f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Blue = new(0.58f, 0.80f, 0.98f, 1f);
    private static readonly Vector4 Muted = new(0.62f, 0.62f, 0.68f, 1f);
    private static readonly Vector4 DangerBtn = new(0.55f, 0.20f, 0.20f, 0.85f);

    private readonly Configuration config;
    private readonly LocalServerManager localServer;
    private readonly GlossaryManager glossary;
    private readonly TranslationService translator;
    private readonly ChatMonitor chatMonitor;
    private readonly ChatSender chatSender;
    private readonly LogWindow logWindow;
    private readonly LiveChatWindow liveChatWindow;

    private NavPage activePage = NavPage.Translate;

    // Outgoing composer state
    private string composeInput = string.Empty;
    private string composeOutput = string.Empty;
    private string composeCheckOutput = string.Empty;
    private string composeStatus = string.Empty;
    private bool composeStatusIsError;
    private bool isComposing;
    private bool isChecking;
    private bool focusComposeInput;

    // Glossary import input
    private string glossaryImportPath = string.Empty;
    private string glossaryMessage = string.Empty;
    private bool glossaryMessageIsError;

    // Target language custom input toggle
    private bool customIncomingTarget;

    // Cleanup / uninstall state
    private bool confirmRemoveAll;
    private bool isRemovingAll;
    private string cleanupMessage = string.Empty;
    private bool cleanupMessageIsError;

    public ConfigWindow(
        Configuration config,
        LocalServerManager localServer,
        GlossaryManager glossary,
        TranslationService translator,
        ChatMonitor chatMonitor,
        ChatSender chatSender,
        LogWindow logWindow,
        LiveChatWindow liveChatWindow)
        : base($"Babel v{typeof(Plugin).Assembly.GetName().Version?.ToString(3) ?? "0.4.0"}###BabelConfigWindow")
    {
        this.config = config;
        this.localServer = localServer;
        this.glossary = glossary;
        this.translator = translator;
        this.chatMonitor = chatMonitor;
        this.chatSender = chatSender;
        this.logWindow = logWindow;
        this.liveChatWindow = liveChatWindow;

        customIncomingTarget = !TranslationOptions.TargetLanguages.Any(t =>
            string.Equals(t.Value, config.TargetLanguage, StringComparison.OrdinalIgnoreCase));

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(560, 420),
            MaximumSize = new Vector2(1280, 960),
        };
        Size = new Vector2(680, 560);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenCompose()
    {
        IsOpen = true;
        activePage = NavPage.Translate;
        focusComposeInput = true;
    }

    public override void Draw()
    {
        DrawTopBar();
        LogWindow.DrawProgressBarIfBusy(translator);
        ImGui.Separator();
        ImGui.Spacing();

        const float sidebarWidth = 132f;

        using (var sidebar = ImRaii.Child("##BabelSidebar", new Vector2(sidebarWidth, 0), true))
        {
            if (sidebar.Success)
                DrawSidebar();
        }

        ImGui.SameLine(0, 10f);

        using (var content = ImRaii.Child("##BabelContent", Vector2.Zero, false))
        {
            if (content.Success)
            {
                switch (activePage)
                {
                    case NavPage.Translate:
                        DrawTranslatePage();
                        break;
                    case NavPage.Languages:
                        DrawLanguagesPage();
                        break;
                    case NavPage.Channels:
                        DrawChannelsPage();
                        break;
                    case NavPage.Output:
                        DrawOutputPage();
                        break;
                    case NavPage.Model:
                        DrawModelPage();
                        break;
                }
            }
        }
    }

    private void DrawTopBar()
    {
        var enabled = config.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
        {
            config.Enabled = enabled;
            config.Save();
        }
        Tooltip("Auto-translate incoming messages on checked channels.");

        ImGui.SameLine(0, 14);
        var (statusColor, statusText) = GetBackendStatus();
        ImGui.TextColored(statusColor, $"● {statusText}");

        if (config.BackendMode == BackendMode.ManagedLocal
            && (localServer.State == LocalServerState.Running || localServer.State == LocalServerState.Starting))
        {
            ImGui.SameLine(0, 8);
            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
            {
                if (ImGui.SmallButton("Stop"))
                    localServer.Stop();
            }
            Tooltip("Stop the local AI and free GPU memory.");
        }

        const float btnW = 78f;
        const float gap = 6f;
        var totalW = btnW * 2 + gap;
        if (ImGui.GetContentRegionAvail().X > totalW + 8)
        {
            ImGui.SameLine(ImGui.GetWindowContentRegionMax().X - totalW);
            if (ImGui.Button("Live Chat", new Vector2(btnW, 0)))
                liveChatWindow.Toggle();
            ImGui.SameLine(0, gap);
            if (ImGui.Button("Log", new Vector2(btnW, 0)))
                logWindow.Toggle();
        }
    }

    private void DrawSidebar()
    {
        using var pad = ImRaii.PushStyle(ImGuiStyleVar.SelectableTextAlign, new Vector2(0.08f, 0.5f));
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, 4f));

        foreach (var (page, label, sepAfter) in NavItems)
        {
            var selected = activePage == page;
            if (ImGui.Selectable(label, selected, ImGuiSelectableFlags.None, new Vector2(0, 26f)))
                activePage = page;

            if (sepAfter)
            {
                ImGui.Spacing();
                ImGui.Separator();
                ImGui.Spacing();
            }
        }
    }

    private void DrawTranslatePage()
    {
        if (config.BackendMode == BackendMode.ManagedLocal && (!localServer.HasRuntime || !localServer.HasActiveModel()))
        {
            var preset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.14f, 0.11f, 0.22f, 0.85f)))
            using (var banner = ImRaii.Child("##SetupBanner", new Vector2(-1, localServer.IsDownloading ? 76f : 56f), true))
            {
                if (banner.Success)
                {
                    if (localServer.IsDownloading)
                    {
                        ImGui.TextColored(Amber, "Setting up local AI...");
                        ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-80, 0), localServer.DownloadLabel);
                        ImGui.SameLine();
                        if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                            localServer.CancelDownload();
                    }
                    else
                    {
                        ImGui.AlignTextToFramePadding();
                        ImGui.TextColored(Amber, $"Local AI needs a one-time download ({preset.VramLabel}, {preset.DownloadSizeLabel}).");
                        ImGui.SameLine(0, 10);
                        if (ImGui.Button("Set up now"))
                            _ = localServer.SetupAndStartAsync(preset);
                        ImGui.SameLine(0, 6);
                        if (ImGui.Button("Model settings"))
                            activePage = NavPage.Model;
                    }
                }
            }
            ImGui.Spacing();
        }

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Translate a reply");
        ImGui.Separator();
        ImGui.Spacing();

        // Compact target + tone row
        using (var table = BeginFormTable("##ComposeOptions", 78f))
        {
            if (table.Success)
            {
                FormRow("To", "Language to translate your message into.");
                var target = config.ComposeTargetLanguage;
                ImGui.SetNextItemWidth(-1);
                if (DrawTargetLanguageCombo("##ComposeTarget", ref target, shortLabels: false))
                {
                    config.ComposeTargetLanguage = target;
                    config.Save();
                }

                FormRow("Style", "Tone used for both incoming and outgoing chat.");
                DrawToneCombo("##ComposeTone");
            }
        }

        ImGui.Spacing();

        if (focusComposeInput)
        {
            ImGui.SetKeyboardFocusHere();
            focusComposeInput = false;
        }

        ImGui.SetNextItemWidth(-1);
        var enterPressed = ImGui.InputTextWithHint(
            "##ComposeInput",
            "Type a message and press Enter...",
            ref composeInput,
            512,
            ImGuiInputTextFlags.EnterReturnsTrue);

        if (enterPressed && !isComposing && !string.IsNullOrWhiteSpace(composeInput))
            StartComposeTranslate(composeInput, config.ComposeTargetLanguage);

        ImGui.Spacing();

        using (ImRaii.Disabled(isComposing || string.IsNullOrWhiteSpace(composeInput)))
        {
            if (ImGui.Button(isComposing ? "Translating..." : "Translate", new Vector2(105, 0)))
                StartComposeTranslate(composeInput, config.ComposeTargetLanguage);
        }

        ImGui.SameLine(0, 6);
        using (ImRaii.Disabled(string.IsNullOrEmpty(composeOutput) || isChecking))
        {
            if (ImGui.Button(isChecking ? "Checking..." : "Check", new Vector2(78, 0)))
                StartBackCheck();
        }
        Tooltip($"Translate the result back into {config.TargetLanguage} to check the meaning.");

        ImGui.SameLine(0, 6);
        if (ImGui.Button("Clear", new Vector2(62, 0)))
        {
            composeInput = string.Empty;
            composeOutput = string.Empty;
            composeCheckOutput = string.Empty;
            composeStatus = string.Empty;
        }

        ImGui.Spacing();

        // Output card
        using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.08f, 0.72f)))
        using (var box = ImRaii.Child("##ComposeOutBox", new Vector2(-1, 88f), true))
        {
            if (box.Success)
            {
                if (string.IsNullOrEmpty(composeOutput))
                {
                    ImGui.TextDisabled("Translation appears here.");
                }
                else
                {
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextColored(Green, composeOutput);
                    ImGui.PopTextWrapPos();

                    if (!string.IsNullOrEmpty(composeCheckOutput))
                    {
                        ImGui.Spacing();
                        ImGui.Separator();
                        ImGui.PushTextWrapPos(0f);
                        ImGui.TextDisabled($"Meaning check: {composeCheckOutput}");
                        ImGui.PopTextWrapPos();
                    }
                }
            }
        }

        // Action row: Copy / Copy cmd / Channel dropdown / Send
        using (ImRaii.Disabled(string.IsNullOrWhiteSpace(composeOutput)))
        {
            if (ImGui.Button("Copy", new Vector2(66, 0)))
            {
                ImGui.SetClipboardText(composeOutput);
                composeStatus = "Copied.";
                composeStatusIsError = false;
            }

            ImGui.SameLine(0, 6);
            var cmd = config.ComposeChannelCommand;
            if (ImGui.Button("Copy + cmd", new Vector2(96, 0)))
            {
                var line = ChatSender.FormatOutgoingLine(cmd, composeOutput);
                ImGui.SetClipboardText(line);
                composeStatus = "Copied with command.";
                composeStatusIsError = false;
            }
            Tooltip("Copy with the chat command prefix (for example /p ...).");

            ImGui.SameLine(0, 10);
            ImGui.SetNextItemWidth(120f);
            if (DrawSendChannelCombo("##ComposeChannel", ref cmd))
            {
                config.ComposeChannelCommand = cmd;
                config.Save();
            }

            ImGui.SameLine(0, 6);
            if (ImGui.Button("Send", new Vector2(66, 0)))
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
            Tooltip("Send to FFXIV chat using the selected channel.");
        }

        if (!string.IsNullOrEmpty(composeStatus))
        {
            ImGui.Spacing();
            ImGui.TextColored(composeStatusIsError ? Red : Muted, composeStatus);
        }

        ImGui.Spacing();

        var history = translator.OutgoingHistory;
        if (ImGui.CollapsingHeader($"Recent ({history.Count})##ComposeHistory", ImGuiTreeNodeFlags.DefaultOpen))
        {
            if (history.Count == 0)
            {
                ImGui.TextDisabled("Nothing yet.");
            }
            else
            {
                if (ImGui.SmallButton("Clear history"))
                    translator.ClearOutgoingHistory();

                ImGui.Spacing();
                foreach (var item in history)
                {
                    using var _ = ImRaii.PushId($"{item.Timestamp.Ticks}_{item.TargetLanguage}");
                    if (ImGui.SmallButton("Use"))
                    {
                        composeInput = item.SourceText;
                        composeOutput = item.TranslatedText;
                        config.ComposeTargetLanguage = item.TargetLanguage;
                        config.Save();
                        composeCheckOutput = string.Empty;
                        composeStatus = string.Empty;
                    }
                    ImGui.SameLine(0, 4);
                    if (ImGui.SmallButton("Copy"))
                    {
                        ImGui.SetClipboardText(item.TranslatedText);
                        composeStatus = "Copied.";
                        composeStatusIsError = false;
                    }
                    ImGui.SameLine(0, 8);
                    ImGui.TextDisabled($"[{item.TargetLanguage}]");
                    ImGui.SameLine(0, 6);
                    ImGui.PushTextWrapPos(0f);
                    ImGui.TextUnformatted($"{item.SourceText}  →  {item.TranslatedText}");
                    ImGui.PopTextWrapPos();
                }
            }
        }
    }

    private void DrawLanguagesPage()
    {
        if (ImGui.CollapsingHeader("Languages & Style", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);
            using (var table = BeginFormTable("##LangTable", 130f))
            {
                if (table.Success)
                {
                    FormRow("Translate to", "Language you want to read incoming chat in.");
                    if (!customIncomingTarget)
                    {
                        var target = config.TargetLanguage;
                        ImGui.SetNextItemWidth(-64f);
                        if (DrawTargetLanguageCombo("##IncomingTarget", ref target, shortLabels: false))
                        {
                            config.TargetLanguage = target;
                            config.Save();
                            translator.ClearCache();
                        }
                        ImGui.SameLine(0, 4);
                        if (ImGui.Button("Custom##Target", new Vector2(-1, 0)))
                            customIncomingTarget = true;
                    }
                    else
                    {
                        var target = config.TargetLanguage;
                        ImGui.SetNextItemWidth(-64f);
                        if (ImGui.InputText("##IncomingTargetCustom", ref target, 48))
                        {
                            config.TargetLanguage = target;
                            config.Save();
                        }
                        ImGui.SameLine(0, 4);
                        if (ImGui.Button("List##Target", new Vector2(-1, 0)))
                            customIncomingTarget = false;
                    }

                    FormRow("Translate from", "Languages that get translated automatically.");
                    DrawSourceLanguageSelector();

                    FormRow("Style", "Default is casual in-game chat. Used for incoming and outgoing text.");
                    DrawToneCombo("##GlobalTone");
                }
            }
            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Glossaries", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            var glossaryOn = config.IncludeFfxivGlossary;
            if (ImGui.Checkbox("Use FFXIV glossaries", ref glossaryOn))
            {
                config.IncludeFfxivGlossary = glossaryOn;
                config.Save();
                glossary.BumpRevision();
                translator.ClearCache();
            }
            Tooltip("Uses FFXIV raid, job, and slang terms when they appear in chat.");

            using (ImRaii.Disabled(!config.IncludeFfxivGlossary))
            {
                var loaded = glossary.Glossaries;
                if (loaded.Count == 0)
                {
                    ImGui.TextDisabled("No glossary files loaded.");
                }
                else
                {
                    using var tbl = ImRaii.Table("##GlossaryList", 3, ImGuiTableFlags.SizingStretchProp);
                    if (tbl.Success)
                    {
                        ImGui.TableSetupColumn("Glossary", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("Lang", ImGuiTableColumnFlags.WidthFixed, 54);
                        ImGui.TableSetupColumn("Terms", ImGuiTableColumnFlags.WidthFixed, 52);

                        foreach (var g in loaded)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            var enabled = !config.DisabledGlossaryIds.Contains(g.Id);
                            if (ImGui.Checkbox($"{g.Name}##gl_{g.Id}", ref enabled))
                            {
                                if (enabled) config.DisabledGlossaryIds.Remove(g.Id);
                                else config.DisabledGlossaryIds.Add(g.Id);
                                config.Save();
                                glossary.BumpRevision();
                                translator.ClearCache();
                            }
                            var tip = string.IsNullOrEmpty(g.Description) ? g.FilePath : $"{g.Description}\n{(g.IsBuiltIn ? "Built-in" : "Custom")}: {g.FilePath}";
                            Tooltip(tip);

                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextDisabled(g.Language.ToUpperInvariant());

                            ImGui.TableNextColumn();
                            ImGui.AlignTextToFramePadding();
                            ImGui.TextDisabled($"{g.Entries.Count}");
                        }
                    }
                }

                ImGui.Spacing();
                if (ImGui.SmallButton("Reload"))
                {
                    glossary.Reload();
                    translator.ClearCache();
                    glossaryMessage = glossary.LastStatus;
                    glossaryMessageIsError = false;
                }
                ImGui.SameLine(0, 6);
                if (ImGui.SmallButton("Open folder"))
                    glossary.OpenUserFolder();
                ImGui.SameLine(0, 6);
                if (ImGui.SmallButton("New custom template"))
                {
                    glossary.CreateSampleCustomGlossary();
                    glossaryMessage = "Template ready in custom glossaries folder.";
                    glossaryMessageIsError = false;
                }
                Tooltip("Creates custom-example.json in your Babel config folder and opens it.");

                ImGui.Spacing();
                ImGui.SetNextItemWidth(-76f);
                ImGui.InputTextWithHint("##ImportGlossary", "Path to .json glossary file...", ref glossaryImportPath, 512);
                ImGui.SameLine(0, 4);
                using (ImRaii.Disabled(string.IsNullOrWhiteSpace(glossaryImportPath)))
                {
                    if (ImGui.Button("Import", new Vector2(-1, 0)))
                    {
                        var ok = glossary.TryImportFile(glossaryImportPath.Trim().Trim('"'), out var msg);
                        glossaryMessage = msg;
                        glossaryMessageIsError = !ok;
                        if (ok)
                        {
                            translator.ClearCache();
                            glossaryImportPath = string.Empty;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(glossaryMessage))
                    ImGui.TextColored(glossaryMessageIsError ? Red : Muted, glossaryMessage);
            }

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Cache & Custom Prompt"))
        {
            ImGui.Indent(8f);

            var cacheOn = config.EnablePhraseCache;
            if (ImGui.Checkbox($"Cache repeated phrases ({translator.CacheCount})", ref cacheOn))
            {
                config.EnablePhraseCache = cacheOn;
                config.Save();
            }
            ImGui.SameLine(0, 10);
            if (ImGui.SmallButton("Clear cache"))
                translator.ClearCache();

            ImGui.Spacing();
            var customPrompt = config.CustomPrompt;
            ImGui.TextUnformatted("Custom prompt override");
            Tooltip("Optional. Leave empty to use Babel's built-in style and glossary prompt. Supports {target} and {tone}.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputTextMultiline("##CustomPrompt", ref customPrompt, 1024, new Vector2(-1, 76f)))
            {
                config.CustomPrompt = customPrompt;
                config.Save();
            }

            ImGui.Unindent(8f);
        }
    }

    private void DrawSourceLanguageSelector()
    {
        var summary = TranslationOptions.FormatSelectedSummary(config.EnabledSourceLanguages);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo("##SourceLangs", summary);
        if (!combo.Success)
            return;

        // Quick preset buttons
        if (ImGui.SmallButton("All"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.SourceLanguages.Select(l => l.Id)];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.SmallButton("Foreign"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.DefaultForeignLanguages];
            config.Save();
        }
        Tooltip("All languages except English.");
        ImGui.SameLine(0, 4);
        if (ImGui.SmallButton("CJK"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.CjkLanguages];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.SmallButton("EU"))
        {
            config.EnabledSourceLanguages = [.. TranslationOptions.EuropeanLanguages];
            config.Save();
        }
        ImGui.SameLine(0, 4);
        if (ImGui.SmallButton("None"))
        {
            config.EnabledSourceLanguages.Clear();
            config.Save();
        }

        ImGui.Separator();

        foreach (var group in new[] { "East Asian", "European", "SEA & Other" })
        {
            ImGui.TextDisabled(group);
            var items = TranslationOptions.SourceLanguages.Where(l => l.Group == group).ToList();
            using var tbl = ImRaii.Table($"##LangGrp_{group}", 2, ImGuiTableFlags.SizingStretchSame);
            if (tbl.Success)
            {
                foreach (var lang in items)
                {
                    ImGui.TableNextColumn();
                    var on = config.EnabledSourceLanguages.Contains(lang.Id);
                    if (ImGui.Checkbox($"{lang.Name}##sl_{lang.Id}", ref on))
                    {
                        if (on) config.EnabledSourceLanguages.Add(lang.Id);
                        else config.EnabledSourceLanguages.Remove(lang.Id);
                        config.Save();
                    }
                }
            }
            ImGui.Spacing();
        }
    }

    private void DrawToneCombo(string id)
    {
        var current = TranslationOptions.GetTone(config.Tone);
        ImGui.SetNextItemWidth(-1);
        using var combo = ImRaii.Combo(id, current.Label);
        if (!combo.Success)
            return;

        foreach (var opt in TranslationOptions.Tones)
        {
            var selected = opt.Tone == config.Tone;
            if (ImGui.Selectable(opt.Label, selected))
            {
                config.Tone = opt.Tone;
                config.Save();
                translator.ClearCache();
            }
            Tooltip(opt.Tooltip);
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
    }

    private void DrawChannelsPage()
    {
        var ignoreSelf = config.IgnoreOwnMessages;
        if (ImGui.Checkbox("Ignore my own messages", ref ignoreSelf))
        {
            config.IgnoreOwnMessages = ignoreSelf;
            config.Save();
        }
        Tooltip("Skip messages you send. You can still click T in Live Chat.");

        ImGui.SameLine(0, 14);
        if (ImGui.SmallButton("All channels"))
        {
            foreach (var c in ModelPresets.PlayerChannels)
                config.EnabledChannels.Add(c.Type);
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.SmallButton("None"))
        {
            config.EnabledChannels.Clear();
            config.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        DrawChannelGroup("General", 3, defaultOpen: true);
        DrawChannelGroup("Group", 3, defaultOpen: true);
        DrawChannelGroup("CWLS", 4, defaultOpen: false);
        DrawChannelGroup("Linkshells", 4, defaultOpen: false);
    }

    private void DrawChannelGroup(string groupName, int columns, bool defaultOpen)
    {
        var items = ModelPresets.PlayerChannels.Where(c => c.Group == groupName).ToList();
        var activeCount = items.Count(c => config.EnabledChannels.Contains(c.Type));
        var flags = defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;

        if (!ImGui.CollapsingHeader($"{groupName} ({activeCount}/{items.Count})##ChGrp_{groupName}", flags))
            return;

        ImGui.Indent(8f);
        if (ImGui.SmallButton($"All##{groupName}"))
        {
            foreach (var item in items)
                config.EnabledChannels.Add(item.Type);
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.SmallButton($"None##{groupName}"))
        {
            foreach (var item in items)
                config.EnabledChannels.Remove(item.Type);
            config.Save();
        }

        using (var table = ImRaii.Table($"##Ch_{groupName}", columns, ImGuiTableFlags.SizingStretchSame))
        {
            if (table.Success)
            {
                foreach (var item in items)
                {
                    ImGui.TableNextColumn();
                    var on = config.EnabledChannels.Contains(item.Type);
                    if (ImGui.Checkbox($"{item.Name}##{(int)item.Type}", ref on))
                    {
                        if (on) config.EnabledChannels.Add(item.Type);
                        else config.EnabledChannels.Remove(item.Type);
                        config.Save();
                    }
                }
            }
        }

        ImGui.Unindent(8f);
        ImGui.Spacing();
    }

    private void DrawOutputPage()
    {
        if (ImGui.CollapsingHeader("Popout Chat & Log Windows", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            using (var table = BeginFormTable("##WindowOpts", 130f))
            {
                if (table.Success)
                {
                    FormRow("Display", "Controls how messages appear in Live Chat and Log windows.");
                    var displayIdx = config.WindowReplaceOriginal ? 1 : (config.WindowShowOriginal ? 0 : 2);
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.Combo("##DisplayMode", ref displayIdx, "Original + translation\0Replace original with translation\0Translation only\0"))
                    {
                        switch (displayIdx)
                        {
                            case 0:
                                config.WindowReplaceOriginal = false;
                                config.WindowShowOriginal = true;
                                break;
                            case 1:
                                config.WindowReplaceOriginal = true;
                                break;
                            case 2:
                                config.WindowReplaceOriginal = false;
                                config.WindowShowOriginal = false;
                                break;
                        }
                        config.Save();
                    }

                    FormRow("Opacity", "Background opacity for Live Chat and Log windows.");
                    var alpha = config.WindowBgAlpha;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.SliderFloat("##WinAlpha", ref alpha, 0.15f, 1.0f, "%.2f"))
                    {
                        config.WindowBgAlpha = alpha;
                        config.Save();
                    }

                    FormRow("Max entries", "History kept in Live Chat and Log windows.");
                    var maxEntries = config.WindowMaxEntries;
                    ImGui.SetNextItemWidth(120f);
                    if (ImGui.InputInt("##MaxEntries", ref maxEntries, 50))
                    {
                        config.WindowMaxEntries = Math.Clamp(maxEntries, 50, 1000);
                        config.Save();
                    }
                }
            }

            using (var grid = ImRaii.Table("##WinChecks", 2, ImGuiTableFlags.SizingStretchSame))
            {
                if (grid.Success)
                {
                    GridRowCheck("Original on hover", config.WindowOriginalOnHoverOnly, v => config.WindowOriginalOnHoverOnly = v, "Show the original text in a tooltip when hovering a translated line.");
                    GridRowCheck("Open Log on launch", config.OutputToWindow, v =>
                    {
                        config.OutputToWindow = v;
                        if (v) logWindow.IsOpen = true;
                    });
                    GridRowCheck("Timestamps", config.WindowShowTimestamps, v => config.WindowShowTimestamps = v);
                    GridRowCheck("Show @World", config.WindowShowWorld, v => config.WindowShowWorld = v);
                    GridRowCheck("Compact spacing", config.WindowCompactMode, v => config.WindowCompactMode = v);
                    GridRowCheck("Auto-scroll", config.WindowAutoScroll, v => config.WindowAutoScroll = v);
                    GridRowCheck("Click-through (Log)", config.WindowClickThrough, v => config.WindowClickThrough = v, "Clicks pass through the Log window.");
                    GridRowCheck("Reply bar (Live Chat)", config.LiveChatShowComposeBar, v => config.LiveChatShowComposeBar = v, "Show the reply box at the bottom of Live Chat.");
                }
            }

            ImGui.Spacing();
            using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.08f, 0.08f, 0.10f, config.WindowBgAlpha)))
            using (var box = ImRaii.Child("##WindowPreview", new Vector2(-1, 68f), true))
            {
                if (box.Success)
                    LogWindow.DrawEntry(PreviewEntry, 9999, config, interactive: false);
            }

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Chat (/echo)", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.Indent(8f);

            var toEcho = config.OutputToEcho;
            if (ImGui.Checkbox("Print translations to /echo", ref toEcho))
            {
                config.OutputToEcho = toEcho;
                config.Save();
            }

            using (ImRaii.Disabled(!config.OutputToEcho))
            {
                using (var table = BeginFormTable("##EchoOpts", 130f))
                {
                    if (table.Success)
                    {
                        FormRow("Prefix");
                        var prefix = config.EchoPrefix;
                        ImGui.SetNextItemWidth(160f);
                        if (ImGui.InputText("##EchoPrefix", ref prefix, 32))
                        {
                            config.EchoPrefix = prefix;
                            config.Save();
                        }

                        FormRow("Color");
                        var colorOpt = ModelPresets.EchoColors.FirstOrDefault(c => c.UiForegroundId == config.EchoColorId) ?? ModelPresets.EchoColors[0];
                        ImGui.SetNextItemWidth(190f);
                        using (var combo = ImRaii.Combo("##EchoColor", colorOpt.Label))
                        {
                            if (combo.Success)
                            {
                                foreach (var opt in ModelPresets.EchoColors)
                                {
                                    if (ImGui.Selectable(opt.Label, opt.UiForegroundId == config.EchoColorId))
                                    {
                                        config.EchoColorId = opt.UiForegroundId;
                                        config.Save();
                                    }
                                }
                            }
                        }
                    }
                }

                var showTag = config.EchoShowChannelTag;
                if (ImGui.Checkbox("Channel tag", ref showTag)) { config.EchoShowChannelTag = showTag; config.Save(); }
                ImGui.SameLine(0, 14);
                var showWorld = config.EchoShowWorld;
                if (ImGui.Checkbox("Show @World", ref showWorld)) { config.EchoShowWorld = showWorld; config.Save(); }
                ImGui.SameLine(0, 14);
                var showOrig = config.EchoShowOriginal;
                if (ImGui.Checkbox("Append original", ref showOrig)) { config.EchoShowOriginal = showOrig; config.Save(); }

                using (var bg = ImRaii.PushColor(ImGuiCol.ChildBg, new Vector4(0.06f, 0.06f, 0.08f, 0.90f)))
                using (var box = ImRaii.Child("##EchoPreview", new Vector2(-1, 42f), true))
                {
                    if (box.Success)
                    {
                        var colorOpt = ModelPresets.EchoColors.FirstOrDefault(c => c.UiForegroundId == config.EchoColorId) ?? ModelPresets.EchoColors[0];
                        ImGui.TextColored(ImGui.ColorConvertU32ToFloat4(colorOpt.PreviewAbgr), BuildEchoPreviewText());
                    }
                }

                if (ImGui.SmallButton("Send test /echo"))
                    chatMonitor.PrintEcho(PreviewEntry);
            }

            ImGui.Unindent(8f);
        }
    }

    private void DrawModelPage()
    {
        using (var table = BeginFormTable("##BackendSelect", 100f))
        {
            if (table.Success)
            {
                FormRow("Translator", "Choose how Babel runs translations.");
                var mode = (int)config.BackendMode;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.Combo("##BackendMode", ref mode, "Built-in local AI (recommended)\0Other local app (Ollama / LM Studio)\0Cloud API key (OpenAI / Gemini / DeepSeek)\0"))
                {
                    config.BackendMode = (BackendMode)mode;
                    config.Save();
                    translator.ClearCache();
                }
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        switch (config.BackendMode)
        {
            case BackendMode.ManagedLocal:
                DrawManagedLocalSection();
                break;
            case BackendMode.ExternalLocal:
                DrawExternalLocalSection();
                break;
            case BackendMode.ApiKey:
                DrawApiSection();
                break;
        }

        ImGui.Spacing();
        DrawCleanupSection();
    }

    private void DrawCleanupSection()
    {
        var totalBytes = localServer.GetTotalDownloadedBytes();
        var sizeLabel = totalBytes >= 1073741824L
            ? $"{totalBytes / 1073741824.0:F2} GB"
            : $"{totalBytes / 1048576.0:F0} MB";

        if (!ImGui.CollapsingHeader($"Uninstall & Cleanup ({sizeLabel})##CleanupSection"))
            return;

        ImGui.Indent(8f);

        var hasFiles = localServer.HasAnyDownloadedFiles();
        if (!confirmRemoveAll)
        {
            using (ImRaii.Disabled(!hasFiles || isRemovingAll || localServer.IsDownloading))
            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
            {
                if (ImGui.Button(isRemovingAll ? "Removing..." : "Remove all downloaded files", new Vector2(215, 0)))
                    confirmRemoveAll = true;
            }
            Tooltip("Stops the local AI and deletes the engine (llama-server) and all downloaded models so you can uninstall Babel cleanly.");

            ImGui.SameLine(0, 8);
            if (ImGui.Button("Open data folder"))
                localServer.OpenDataFolder();
            Tooltip("Opens Babel's config and download folder in File Explorer.");
        }
        else
        {
            ImGui.TextColored(Amber, $"Delete the AI engine and all downloaded models ({sizeLabel})?");
            using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
            {
                if (ImGui.Button("Yes, delete everything", new Vector2(165, 0)))
                {
                    confirmRemoveAll = false;
                    isRemovingAll = true;
                    cleanupMessage = string.Empty;
                    cleanupMessageIsError = false;
                    _ = Task.Run(async () =>
                    {
                        var (ok, msg) = await localServer.DeleteAllDownloadedFilesAsync();
                        cleanupMessage = msg;
                        cleanupMessageIsError = !ok;
                        isRemovingAll = false;
                    });
                }
            }
            ImGui.SameLine(0, 6);
            if (ImGui.Button("Cancel", new Vector2(72, 0)))
                confirmRemoveAll = false;
        }

        if (!string.IsNullOrEmpty(cleanupMessage))
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(cleanupMessageIsError ? Red : Green, cleanupMessage);
            ImGui.PopTextWrapPos();
        }

        ImGui.Unindent(8f);
    }

    private void DrawManagedLocalSection()
    {
        var currentPreset = ModelPresets.GetLocalPreset(config.SelectedLocalPresetId);
        using (var table = BeginFormTable("##LocalPresetTbl", 100f))
        {
            if (table.Success)
            {
                FormRow("AI Model", currentPreset.Note);
                ImGui.SetNextItemWidth(-1);
                using var combo = ImRaii.Combo("##ModelPreset", $"{currentPreset.Label}  ({currentPreset.VramLabel})");
                if (combo.Success)
                {
                    foreach (var preset in ModelPresets.LocalModels)
                    {
                        var selected = preset.Id == config.SelectedLocalPresetId;
                        var installedTag = localServer.HasPresetModel(preset) ? " [Downloaded]" : string.Empty;
                        if (ImGui.Selectable($"{preset.Label}  -  {preset.VramLabel}{installedTag}", selected))
                        {
                            if (config.SelectedLocalPresetId != preset.Id)
                            {
                                config.SelectedLocalPresetId = preset.Id;
                                config.CustomGgufPath = string.Empty;
                                config.Save();
                                translator.ClearCache();

                                if (localServer.State == LocalServerState.Running)
                                {
                                    if (localServer.HasPresetModel(preset))
                                        _ = localServer.RestartAsync();
                                    else
                                        localServer.Stop();
                                }
                            }
                        }
                        Tooltip($"{preset.VramLabel}, {preset.DownloadSizeLabel} download. {preset.Note}");
                        if (selected)
                            ImGui.SetItemDefaultFocus();
                    }
                }
            }
        }

        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(Blue, $"{currentPreset.VramLabel}");
        ImGui.SameLine(0, 8);
        ImGui.TextDisabled($"({currentPreset.DownloadSizeLabel} download)  {currentPreset.Note}");
        ImGui.PopTextWrapPos();

        ImGui.Spacing();

        if (!localServer.HasRuntime || !localServer.HasActiveModel())
        {
            using (ImRaii.Disabled(localServer.IsDownloading))
            {
                if (ImGui.Button("Download & start (one-click)", new Vector2(210, 0)))
                    _ = localServer.SetupAndStartAsync(currentPreset);
            }
            Tooltip("Downloads everything Babel needs automatically. No other apps required.");
            ImGui.Spacing();
        }

        using (var table = ImRaii.Table("##LocalSetupTable", 3, ImGuiTableFlags.SizingStretchProp))
        {
            if (table.Success)
            {
                ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 100);
                ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 170);

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("AI engine");
                Tooltip("Small local engine managed by Babel. No external install needed.");
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(localServer.HasRuntime ? Green : Amber, localServer.RuntimeModeLabel);
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(localServer.IsDownloading))
                {
                    if (ImGui.Button(localServer.HasRuntime ? "Update engine" : "Download engine", new Vector2(-1, 0)))
                        _ = localServer.DownloadRuntimeAsync();
                }

                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted("Model file");
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(localServer.HasActiveModel() ? Green : Amber,
                    localServer.HasActiveModel() ? Path.GetFileName(localServer.GetActiveModelPath()) : $"Not downloaded ({currentPreset.DownloadSizeLabel})");
                ImGui.TableNextColumn();
                using (ImRaii.Disabled(localServer.IsDownloading))
                {
                    if (localServer.HasPresetModel(currentPreset))
                    {
                        if (ImGui.Button("Re-download", new Vector2(98, 0)))
                            _ = localServer.DownloadModelAsync(currentPreset);
                        ImGui.SameLine(0, 4);
                        using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                        {
                            if (ImGui.Button("Delete", new Vector2(-1, 0)))
                                localServer.DeleteModelFile(localServer.GetPresetModelPath(currentPreset));
                        }
                    }
                    else
                    {
                        if (ImGui.Button("Download model", new Vector2(-1, 0)))
                            _ = localServer.DownloadModelAsync(currentPreset);
                    }
                }
            }
        }

        if (localServer.IsDownloading)
        {
            ImGui.Spacing();
            ImGui.ProgressBar(localServer.DownloadProgress, new Vector2(-80, 0), localServer.DownloadLabel);
            ImGui.SameLine();
            if (ImGui.Button("Cancel", new Vector2(-1, 0)))
                localServer.CancelDownload();
        }
        else if (!string.IsNullOrEmpty(localServer.DownloadLabel) && localServer.DownloadLabel.Contains("failed", StringComparison.OrdinalIgnoreCase))
        {
            ImGui.Spacing();
            ImGui.PushTextWrapPos(0f);
            ImGui.TextColored(Red, localServer.DownloadLabel);
            ImGui.PopTextWrapPos();
        }

        ImGui.Spacing();

        var isRunning = localServer.State == LocalServerState.Running;
        var isStarting = localServer.State == LocalServerState.Starting;
        var activeModelPath = localServer.GetActiveModelPath();
        var modelMismatch = isRunning && !string.Equals(localServer.LoadedModelPath, activeModelPath, StringComparison.OrdinalIgnoreCase);

        using (ImRaii.Disabled(isStarting || localServer.IsDownloading || !localServer.HasRuntime || !localServer.HasActiveModel()))
        {
            if (isRunning)
            {
                if (ImGui.Button("Stop AI", new Vector2(106, 0)))
                    localServer.Stop();
                ImGui.SameLine(0, 6);
                if (ImGui.Button(modelMismatch ? "Load selected" : "Restart", new Vector2(114, 0)))
                {
                    translator.ClearCache();
                    _ = localServer.RestartAsync();
                }
            }
            else
            {
                if (ImGui.Button(isStarting ? "Starting..." : "Start AI", new Vector2(114, 0)))
                {
                    translator.ClearCache();
                    _ = localServer.StartAsync();
                }
            }
        }

        ImGui.SameLine(0, 12);
        var autoStart = config.AutoStartLocalServer;
        if (ImGui.Checkbox("Auto-start on first message", ref autoStart))
        {
            config.AutoStartLocalServer = autoStart;
            config.Save();
        }

        ImGui.Spacing();

        var downloadedModels = localServer.GetDownloadedModels();
        var totalGb = downloadedModels.Sum(m => m.SizeBytes) / 1073741824.0;
        if (ImGui.CollapsingHeader($"Downloaded Models ({downloadedModels.Count} · {totalGb:F2} GB)##DownloadedModels"))
        {
            ImGui.Indent(8f);
            if (downloadedModels.Count == 0)
            {
                ImGui.TextDisabled("No models downloaded yet.");
            }
            else
            {
                foreach (var m in downloadedModels)
                {
                    using var _ = ImRaii.PushId(m.FileName);
                    var sizeText = m.SizeBytes >= 1073741824L
                        ? $"{m.SizeBytes / 1073741824.0:F2} GB"
                        : $"{m.SizeBytes / 1048576.0:F0} MB";

                    using (ImRaii.Disabled(localServer.IsDownloading))
                    using (ImRaii.PushColor(ImGuiCol.Button, DangerBtn))
                    {
                        if (ImGui.SmallButton("Delete"))
                            localServer.DeleteModelFile(m.FullPath);
                    }

                    ImGui.SameLine(0, 8);
                    ImGui.TextUnformatted(m.FileName);
                    ImGui.SameLine(0, 8);
                    ImGui.TextDisabled($"({sizeText})");
                }
            }

            if (ImGui.SmallButton("Open folder"))
                localServer.OpenModelsFolder();

            ImGui.Unindent(8f);
            ImGui.Spacing();
        }

        if (ImGui.CollapsingHeader("Advanced"))
        {
            ImGui.Indent(8f);
            using (var table = BeginFormTable("##AdvLocal", 120f))
            {
                if (table.Success)
                {
                    FormRow("Port");
                    var port = config.LocalPort;
                    ImGui.SetNextItemWidth(120f);
                    if (ImGui.InputInt("##LocalPort", ref port))
                    {
                        config.LocalPort = Math.Clamp(port, 1024, 65535);
                        config.Save();
                    }

                    FormRow("GPU layers", "99 uses your GPU (fastest). Set to 0 to run on CPU only.");
                    var ngl = config.GpuLayers;
                    ImGui.SetNextItemWidth(120f);
                    if (ImGui.InputInt("##GpuLayers", ref ngl))
                    {
                        config.GpuLayers = Math.Clamp(ngl, 0, 99);
                        config.Save();
                    }

                    FormRow("Context size", "Lower values (1024) use less VRAM.");
                    var ctx = config.ContextSize;
                    ImGui.SetNextItemWidth(120f);
                    if (ImGui.InputInt("##CtxSize", ref ctx, 256))
                    {
                        config.ContextSize = Math.Clamp(ctx, 512, 4096);
                        config.Save();
                    }

                    FormRow("Custom model", "Optional .gguf file path. Overrides the model picked above.");
                    var customPath = config.CustomGgufPath;
                    ImGui.SetNextItemWidth(-1);
                    if (ImGui.InputTextWithHint("##CustomGguf", "Leave empty to use selected model", ref customPath, 512))
                    {
                        config.CustomGgufPath = customPath;
                        config.Save();
                    }
                }
            }
            ImGui.Unindent(8f);
        }
    }

    private void DrawExternalLocalSection()
    {
        if (ImGui.SmallButton("Ollama preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:11434/v1";
            config.ExternalModel = "qwen2.5:1.5b";
            config.Save();
        }
        ImGui.SameLine(0, 6);
        if (ImGui.SmallButton("LM Studio preset"))
        {
            config.ExternalBaseUrl = "http://127.0.0.1:1234/v1";
            config.ExternalModel = "local-model";
            config.Save();
        }

        ImGui.Spacing();
        using var table = BeginFormTable("##ExtTbl", 100f);
        if (!table.Success)
            return;

        FormRow("Base URL");
        var url = config.ExternalBaseUrl;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##ExtUrl", ref url, 256))
        {
            config.ExternalBaseUrl = url;
            config.Save();
        }

        FormRow("Model");
        var model = config.ExternalModel;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##ExtModel", ref model, 128))
        {
            config.ExternalModel = model;
            config.Save();
        }
    }

    private void DrawApiSection()
    {
        var current = ModelPresets.ApiProviders.FirstOrDefault(p => p.Id == config.ApiProviderId) ?? ModelPresets.ApiProviders[0];
        using var table = BeginFormTable("##ApiTbl", 100f);
        if (!table.Success)
            return;

        FormRow("Provider");
        ImGui.SetNextItemWidth(-1);
        using (var combo = ImRaii.Combo("##ApiProvider", current.Label))
        {
            if (combo.Success)
            {
                foreach (var p in ModelPresets.ApiProviders)
                {
                    if (ImGui.Selectable(p.Label, p.Id == config.ApiProviderId))
                    {
                        config.ApiProviderId = p.Id;
                        if (p.Id != "custom")
                        {
                            config.ApiBaseUrl = p.BaseUrl;
                            config.ApiModel = p.DefaultModel;
                        }
                        config.Save();
                    }
                }
            }
        }

        FormRow("Base URL");
        var apiUrl = config.ApiBaseUrl;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##ApiUrl", ref apiUrl, 256))
        {
            config.ApiBaseUrl = apiUrl;
            config.Save();
        }

        FormRow("Model");
        var apiModel = config.ApiModel;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputText("##ApiModel", ref apiModel, 128))
        {
            config.ApiModel = apiModel;
            config.Save();
        }

        FormRow("API key");
        var apiKey = config.ApiKey;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##ApiKey", current.KeyHint, ref apiKey, 256, ImGuiInputTextFlags.Password))
        {
            config.ApiKey = apiKey;
            config.Save();
        }
    }

    private void StartComposeTranslate(string input, string targetLang)
    {
        isComposing = true;
        composeOutput = string.Empty;
        composeCheckOutput = string.Empty;
        composeStatus = string.Empty;
        composeStatusIsError = false;

        _ = Task.Run(async () =>
        {
            var res = await translator.TranslateAsync(input, $"Compose → {targetLang}", overrideTargetLanguage: targetLang, allowSameToken: false);
            if (!string.IsNullOrEmpty(res.Error))
            {
                composeStatus = res.Error;
                composeStatusIsError = true;
            }
            else
            {
                composeOutput = res.Text;
                composeStatus = res.FromCache ? "Cached" : $"{res.LatencyMs} ms";
                composeStatusIsError = false;
                translator.RecordOutgoing(input.Trim(), res.Text, targetLang);
            }
            isComposing = false;
        });
    }

    private void StartBackCheck()
    {
        var textToCheck = composeOutput;
        var backLang = string.IsNullOrWhiteSpace(config.TargetLanguage) ? "English" : config.TargetLanguage;
        isChecking = true;
        composeCheckOutput = string.Empty;

        _ = Task.Run(async () =>
        {
            var res = await translator.TranslateAsync(textToCheck, $"Check → {backLang}", overrideTargetLanguage: backLang, allowSameToken: false);
            composeCheckOutput = !string.IsNullOrEmpty(res.Error) ? $"({res.Error})" : res.Text;
            isChecking = false;
        });
    }

    private (Vector4 Color, string Text) GetBackendStatus()
    {
        if (config.BackendMode == BackendMode.ManagedLocal)
        {
            if (localServer.IsDownloading)
                return (Amber, "Downloading...");

            if (!localServer.HasRuntime || !localServer.HasActiveModel())
                return (Amber, "Needs setup");

            return localServer.State switch
            {
                LocalServerState.Running => (Green, localServer.StatusMessage),
                LocalServerState.Starting => (Amber, "Starting..."),
                LocalServerState.Error => (Red, localServer.StatusMessage),
                _ => (Muted, localServer.StatusMessage),
            };
        }

        if (config.BackendMode == BackendMode.ExternalLocal)
            return (Blue, $"External: {config.ExternalModel}");

        return !string.IsNullOrWhiteSpace(config.ApiKey)
            ? (Green, $"API: {config.ApiModel}")
            : (Amber, "Add an API key");
    }

    private string BuildEchoPreviewText()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(config.EchoPrefix))
            parts.Add(config.EchoPrefix.Trim());
        if (config.EchoShowChannelTag)
            parts.Add($"[{PreviewEntry.ChannelTag}]");
        parts.Add($"{PreviewEntry.FormatSender(config.EchoShowWorld)}: {PreviewEntry.TranslatedText}");
        if (config.EchoShowOriginal)
            parts.Add($"({PreviewEntry.OriginalText})");
        return string.Join(" ", parts);
    }

    private void GridRowCheck(string label, bool value, Action<bool> setter, string? tooltip = null)
    {
        ImGui.TableNextColumn();
        var v = value;
        if (ImGui.Checkbox(label, ref v))
        {
            setter(v);
            config.Save();
        }
        if (tooltip != null)
            Tooltip(tooltip);
    }

    public static bool DrawTargetLanguageCombo(string id, ref string currentValue, bool shortLabels)
    {
        var current = currentValue;
        var match = TranslationOptions.TargetLanguages.FirstOrDefault(t =>
            string.Equals(t.Value, current, StringComparison.OrdinalIgnoreCase));
        var preview = match != null
            ? (shortLabels ? match.ShortTag : match.Label)
            : current;

        using var combo = ImRaii.Combo(id, preview);
        if (!combo.Success)
            return false;

        var changed = false;
        foreach (var opt in TranslationOptions.TargetLanguages)
        {
            var selected = string.Equals(opt.Value, current, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable(opt.Label, selected))
            {
                currentValue = opt.Value;
                current = opt.Value;
                changed = true;
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
        return changed;
    }

    public static bool DrawSendChannelCombo(string id, ref string currentCommand)
    {
        var current = currentCommand;
        var match = TranslationOptions.SendChannels.FirstOrDefault(c =>
            string.Equals(c.Command, current, StringComparison.OrdinalIgnoreCase)) ?? TranslationOptions.SendChannels[0];

        using var combo = ImRaii.Combo(id, match.Label);
        if (!combo.Success)
            return false;

        var changed = false;
        foreach (var opt in TranslationOptions.SendChannels)
        {
            var selected = string.Equals(opt.Command, current, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable(opt.Label, selected))
            {
                currentCommand = opt.Command;
                current = opt.Command;
                changed = true;
            }
            if (selected)
                ImGui.SetItemDefaultFocus();
        }
        return changed;
    }

    private readonly struct FormTable : IDisposable
    {
        public bool Success { get; }

        public FormTable(string id, float labelWidth)
        {
            Success = ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchProp);
            if (Success)
            {
                ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, labelWidth);
                ImGui.TableSetupColumn("Control", ImGuiTableColumnFlags.WidthStretch);
            }
        }

        public void Dispose()
        {
            if (Success)
                ImGui.EndTable();
        }
    }

    private static FormTable BeginFormTable(string id, float labelWidth)
        => new(id, labelWidth);

    private static void FormRow(string label, string? tooltip = null)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);
        if (tooltip != null)
            Tooltip(tooltip);
        ImGui.TableNextColumn();
    }

    private static void Tooltip(string text)
    {
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(text);
    }
}
